using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// One banked recon decision for an (item, quality) pair.
///
/// <para><see cref="DecidedPrice"/> is nullable because HELD is an explicit result ("board
/// inspected, evidence too thin to price") rather than a missing row, preventing the bell
/// stage from re-reading items recon just held. <see cref="ReceiptId"/> links the recon
/// receipt so cached posts can true up <c>decided_price</c> upon listing.</para>
/// </summary>
internal readonly record struct DecisionCacheRow(
  uint ItemId,
  bool IsHq,
  long? DecidedPrice,
  string Outcome,
  string Evidence,
  long? ReceiptId,
  long RunId,
  long BankedAt);

/// <summary>
/// V39: the decision cache - the banked output of recon's spine pass, one row per
/// (item, quality).
///
/// <para>Recon reads a real board, runs the whole pricing spine on it, writes its
/// decision receipt exactly as a pinch or a hawk item would, and then CANCELS the
/// panel instead of pricing. Everything that pass learned about the market banks
/// itself through the machinery that already exists (market memory at
/// <c>ApplyBoardScan</c>, the tape at <c>OnHistoryReceived</c>, the receipt at
/// <c>InsertDecisionReceipt</c>). The one thing that had no home was the DECISION -
/// "what would we have listed this at, and why" - which is this table, and the only
/// new banking machinery the whole recon build needed.</para>
///
/// <para>UPSERT ON THE KEY, deliberately: a later recon SUPERSEDES an earlier one.
/// There is no history here and there should not be - the receipts are the history,
/// with their own coordinates and their own grading pass. This table answers one
/// question ("what does the act half do with this item tonight") and a second row
/// for the same item could only ever make that question ambiguous.</para>
///
/// <para>Dalamud-free, linked into Scrooge.Tests (the <see cref="PullIntentSchema"/>
/// mold).</para>
/// </summary>
internal static class DecisionCacheSchema
{
  internal static void ApplyV39(SqliteConnection connection)
  {
    using var cmd = new SqliteCommand(@"
      CREATE TABLE IF NOT EXISTS decision_cache (
        item_id       INTEGER NOT NULL,
        is_hq         INTEGER NOT NULL DEFAULT 0,
        decided_price INTEGER,                  -- NULL = the spine HELD; nothing to post from
        outcome       TEXT    NOT NULL,         -- LaneOutcome name, verbatim
        evidence      TEXT    NOT NULL,         -- the narration line the receipt carries, verbatim
        receipt_id    INTEGER,                  -- decision_receipts.id from the same pass
        run_id        INTEGER NOT NULL DEFAULT 0,
        banked_at     INTEGER NOT NULL,         -- the freshness clock for BOTH doors
        PRIMARY KEY (item_id, is_hq)
      );", connection);
    cmd.ExecuteNonQuery();

    // The staleness sweep reads banked_at across the whole table every refresh
    // (the rail's "N stale" count), which is the only access path that is not a
    // primary-key hit.
    using var idx = new SqliteCommand(
      "CREATE INDEX IF NOT EXISTS idx_decision_cache_banked ON decision_cache(banked_at);",
      connection);
    idx.ExecuteNonQuery();
  }

  /// <summary>
  /// Prunes rows older than <paramref name="cutoff"/> during startup housekeeping.
  /// Retention is measured in months rather than <c>ReconFreshHours</c> so startup
  /// pruning stays decoupled from recon freshness gating. Returns rows deleted.
  /// </summary>
  internal static int PruneStale(SqliteConnection connection, long cutoff)
  {
    using var cmd = new SqliteCommand(
      "DELETE FROM decision_cache WHERE banked_at < @cutoff", connection);
    cmd.Parameters.AddWithValue("@cutoff", cutoff);
    return cmd.ExecuteNonQuery();
  }
}

/// <summary>
/// Shared freshness predicate for both recon scanning and cached-post reuse: an item fresh
/// enough to skip recon is fresh enough to post from cache, keeping both doors consistent.
///
/// <para><c>ReconFreshHours</c> clamps to at least 1 hour so zero or negative config typos
/// fail safe toward re-reading boards rather than treating every row as permanently fresh.
/// Pure and Dalamud-free.</para>
/// </summary>
internal static class ReconFreshness
{
  /// <summary>The oldest banked_at that still counts as fresh, at this instant.</summary>
  internal static long Cutoff(long nowUnix, int freshHours)
    => nowUnix - Math.Max(1, freshHours) * 3600L;

  /// <summary>A banked row is fresh when it exists and is no older than the cutoff.</summary>
  internal static bool IsFresh(long bankedAt, long nowUnix, int freshHours)
    => bankedAt > 0 && bankedAt >= Cutoff(nowUnix, freshHours);

  /// <summary>
  /// The recon question, asked of one item: null banked_at means NO ROW - nobody
  /// ever looked - which needs recon exactly as much as an ancient row does. The
  /// two cases are deliberately one answer here; they are only different stories
  /// in the narration.
  /// </summary>
  internal static bool NeedsRecon(long? bankedAt, long nowUnix, int freshHours)
    => bankedAt is not long banked || !IsFresh(banked, nowUnix, freshHours);

  /// <summary>
  /// RECON'S WORK SET: the listable scan, deduped by (item, quality), filtered to
  /// the rows whose banked decision is missing or stale.
  ///
  /// <para><b>The dedupe is not an optimisation, it is the unit of work.</b> Recon
  /// reads a BOARD, and a board belongs to an (item, quality) pair - not to a bag
  /// slot. Two stacks of the same ingot in two slots are one market question, and
  /// walking both would pay a second four-second server round trip to receive the
  /// same board, then bank the second answer over the first. Worse, the pricing
  /// pipeline's per-run price cache would short-circuit the second visit, so it
  /// would produce no lane, no receipt and nothing to bank - a visibly slower run
  /// that learned strictly less. First slot wins; the rest of the stack rides its
  /// answer, which is what "one row per (item_id, is_hq)" already promised.</para>
  ///
  /// <para>Order is preserved from the caller's scan (which sorts by name), so the
  /// run log reads alphabetically like every other bag walk.</para>
  /// </summary>
  internal static List<T> WorkSet<T>(
    IEnumerable<T> listable,
    Func<T, (uint ItemId, bool IsHq)> keyOf,
    IReadOnlyDictionary<(uint ItemId, bool IsHq), long> bankedAt,
    long nowUnix,
    int freshHours)
  {
    var seen = new HashSet<(uint, bool)>();
    var work = new List<T>();
    foreach (var row in listable)
    {
      var key = keyOf(row);
      if (!seen.Add(key)) continue;
      var banked = bankedAt.TryGetValue(key, out var ts) ? ts : (long?)null;
      if (NeedsRecon(banked, nowUnix, freshHours))
        work.Add(row);
    }
    return work;
  }

  /// <summary>
  /// Re-Look work set: same scan and variant deduplication as <see cref="WorkSet"/>,
  /// bypassing the freshness filter explicitly rather than passing a 0-hour sentinel into
  /// <see cref="Cutoff"/> (which clamps at 1h). Deduplication still holds because boards
  /// belong to (item, quality) pairs rather than individual bag slots.
  /// </summary>
  internal static List<T> AllVariants<T>(
    IEnumerable<T> listable, Func<T, (uint ItemId, bool IsHq)> keyOf)
  {
    var seen = new HashSet<(uint, bool)>();
    var work = new List<T>();
    foreach (var row in listable)
      if (seen.Add(keyOf(row)))
        work.Add(row);
    return work;
  }

  /// <summary>
  /// How many distinct (item, quality) pairs a Re-Look would walk - the whole
  /// listable set, deduped. The deck says this number while a Re-Look is armed, from
  /// the same walk the run will make, for the same reason
  /// <see cref="StaleCount"/> shares its predicate with <see cref="WorkSet"/>.
  /// </summary>
  internal static int VariantCount<T>(
    IEnumerable<T> listable, Func<T, (uint ItemId, bool IsHq)> keyOf)
  {
    var seen = new HashSet<(uint, bool)>();
    var count = 0;
    foreach (var row in listable)
      if (seen.Add(keyOf(row))) count++;
    return count;
  }

  /// <summary>
  /// Counts distinct stale (item, quality) pairs using the exact predicate of
  /// <see cref="WorkSet"/> so the rail count always matches what recon will walk.
  /// </summary>
  internal static int StaleCount<T>(
    IEnumerable<T> listable,
    Func<T, (uint ItemId, bool IsHq)> keyOf,
    IReadOnlyDictionary<(uint ItemId, bool IsHq), long> bankedAt,
    long nowUnix,
    int freshHours)
  {
    // The same walk as WorkSet, without building the list - this one is asked
    // every frame the deck draws, and the rows it would collect are thrown away.
    var seen = new HashSet<(uint, bool)>();
    var stale = 0;
    foreach (var row in listable)
    {
      var key = keyOf(row);
      if (!seen.Add(key)) continue;
      var banked = bankedAt.TryGetValue(key, out var ts) ? ts : (long?)null;
      if (NeedsRecon(banked, nowUnix, freshHours)) stale++;
    }
    return stale;
  }
}
