using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Pure core for the Ledger's On Market projection: what we have asked for, on which
/// retainer, at what price, when we asked it, and why it took its queue slot, built
/// solely from banked <c>decision_receipts</c> data with no live board reads.
///
/// <para><b>What an open receipt means.</b> A decision receipt closes on a sale confirm
/// (<c>'cleared'</c>), an observed pull/evict (<c>'never_cleared'</c>), or a full
/// sell-list read finding the lane absent (<c>'gone_unobserved'</c> via
/// <c>GilStorage.CloseReceiptsGoneUnobserved</c>). An open receipt therefore means the
/// lane stood at the last full read, and <see cref="Caveat"/> states that boundary
/// explicitly.</para>
///
/// <para><b>Supersession.</b> Repricing a listing writes a new open receipt for the
/// same <c>(ItemId, IsHq, Retainer)</c> lane without closing the prior row, so only the
/// newest open receipt per lane represents the current ask.</para>
///
/// <para>Pure and Dalamud-free (linked into <c>Scrooge.Tests</c>).</para>
/// </summary>

/// <summary>
/// One banked decision receipt, projected for this tab with the caller-resolved item name.
/// </summary>
internal readonly record struct ReceiptLine(
  long Id,
  long CreatedAt,
  uint ItemId,
  bool IsHq,
  string ItemName,
  string Retainer,
  int Quantity,
  long? DecidedPrice,
  int? QueuePosition,
  string OutcomeState,
  // Optional banked interim grading stamp carried on the receipt projection.
  string? InterimGrade,
  // Anchor cluster headcount and gil spans of the stepped-over prefix and target cluster
  // (zero/null when unrecorded).
  int ClusterSize = 0,
  long? CrasherFloor = null,
  long? CrasherCeiling = null,
  long? ClusterFloor = null,
  long? ClusterCeiling = null,
  // Total competitor queue depth behind the stepped-over prefix (null when no prefix was stepped).
  int? CrowdBehind = null);

/// <summary>One drawn row: the banked facts, ready to draw.</summary>
internal readonly record struct OnMarketRow(
  uint ItemId,
  bool IsHq,
  string ItemName,
  string Retainer,
  int Quantity,
  // Banked decided_price (absolute unit ask), or null if not recorded.
  long? Price,
  // Receipt creation unix timestamp (decision time, not board listing time).
  long ListedAt,
  // Relative age label against the current frame clock.
  string ListedLabel,
  // Queue insertion index at decision time, or null when held/unrecorded.
  int? QueuePosition,
  // Full price-span breakdown for tooltips ("Skipped N low balls (...) - Undercut ..."),
  // or null when no spans were banked.
  string? QueueStory,
  // Short plain-language summary ("behind N low balls" / "under N sellers") for table cells;
  // null whenever QueueStory has no banked spans.
  string? QueueTag,
  // Optional banked interim grading stamp carried for projection callers.
  string? InterimGrade,
  // Four-score exit strip in board order (List, Melt, GC, Vend). Null array when scores
  // are omitted; null element when that individual exit has no evidence.
  long?[]? Scores = null,
  // Provenance grade for the Melt score slot (exact item, ilvl band, or skill-up prior).
  MeltGrade MeltGrade = MeltGrade.None);

internal static class OnMarket
{
  /// <summary>An open receipt is one nothing has closed - see the type doc for the limits.</summary>
  internal const string OpenState = "open";

  // ========================================================================
  // Standing set - the newest open receipt per listing lane
  // ========================================================================

  /// <summary>
  /// The receipts that speak for a standing ask: open, and newest in their lane
  /// (item, quality, retainer). Ties on created_at break on id - the later insert
  /// is the later decision. Newest first, then retainer, then name, so the default
  /// order reads as a worklist and is stable across frames.
  /// </summary>
  internal static List<ReceiptLine> Standing(IEnumerable<ReceiptLine> receipts)
    => receipts
      .Where(r => string.Equals(r.OutcomeState, OpenState, StringComparison.Ordinal))
      .GroupBy(r => (r.ItemId, r.IsHq, r.Retainer))
      .Select(g => g.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).First())
      .OrderByDescending(r => r.CreatedAt)
      .ThenBy(r => r.Retainer, StringComparer.Ordinal)
      .ThenBy(r => r.ItemName, StringComparer.OrdinalIgnoreCase)
      .ToList();

  // ========================================================================
  // Relative time - one grammar, no invented precision
  // ========================================================================

  /// <summary>
  /// "just now" / "12m ago" / "2h ago" / "3d ago" - see <see cref="Durations.Ago"/>,
  /// which owns the grammar. Kept under this name because every table in the Ledger
  /// stamps its rows through here.
  /// </summary>
  internal static string Relative(long secondsAgo) => Durations.Ago(secondsAgo);

  /// <summary>Relative age of a stamp against the frame's clock (never negative).</summary>
  internal static string RelativeAt(long at, long now) => Relative(Math.Max(0, now - at));

  /// <summary>
  /// Whole-day age formatting delegated to <see cref="Durations.DayAge"/>.
  /// Kept here alongside <see cref="Relative"/> so voice callers share one facade.
  /// </summary>
  internal static string DayAge(int days) => Durations.DayAge(days);

  // ========================================================================
  // The queue position's story
  // ========================================================================

  /// <summary>
  /// Concise factual summary of the queue position in the numbers the decision banked
  /// (e.g. <c>Skipped 1 low ball (185) · Undercut 2 sellers (5,000)</c>). Returns
  /// <c>null</c> when the receipt banked no spans.
  /// </summary>
  internal static string? QueueStory(ReceiptLine r)
  {
    var parts = new List<string>(2);
    if (r.QueuePosition is int q and > 0 && r.CrasherFloor is long cf)
    {
      var span = Span(cf, r.CrasherCeiling ?? cf);
      parts.Add(q == 1
        ? $"Skipped 1 low ball ({span})"
        : $"Skipped {q} low balls ({span})");
    }
    if (r.ClusterFloor is long lf)
    {
      var span = Span(lf, r.ClusterCeiling ?? lf);
      parts.Add(r.ClusterSize > 1
        ? $"Undercut {r.ClusterSize} sellers ({span})"
        : $"Undercut cheapest seller ({span})");
    }
    return parts.Count == 0 ? null : string.Join(" · ", parts);
  }

  /// <summary>
  /// Short plain-language summary of why the ask sits at its queue position
  /// (<c>"behind N low balls"</c> or <c>"under N sellers"</c>), keeping full span
  /// details in <see cref="QueueStory"/> for tooltips. Uses plain wording rather than
  /// internal cluster tags, prefers the stepped-over prefix when present to explain
  /// non-zero queue positions, and returns <c>null</c> when no spans were banked.
  /// </summary>
  internal static string? QueueTag(ReceiptLine r)
  {
    if (r.QueuePosition is int q and > 0 && r.CrasherFloor is not null)
      return q == 1 ? "behind a lone low ball" : $"behind {q} low balls";
    if (r.ClusterFloor is not null)
      return r.ClusterSize > 1 ? $"under {r.ClusterSize} sellers" : "under one seller";
    return null;
  }

  /// <summary>"795-999", or just "795" when the span is one price.</summary>
  private static string Span(long floor, long ceiling)
    => floor == ceiling ? $"{floor:N0}" : $"{floor:N0}-{ceiling:N0}";

  // ========================================================================
  // Row build
  // ========================================================================

  /// <summary>
  /// Builds the drawn rows: every standing receipt carrying its banked facts,
  /// including the queue story its decision earned. Banked data only - nothing
  /// here can cause a read, and nothing fresher than the receipt speaks.
  /// </summary>
  internal static List<OnMarketRow> Build(
    IEnumerable<ReceiptLine> receipts,
    long now,
    IReadOnlyDictionary<(uint ItemId, bool IsHq, string Retainer), long?[]>? laneScores = null,
    IReadOnlyDictionary<(uint ItemId, bool IsHq), MeltGrade>? meltGrades = null)
  {
    var rows = new List<OnMarketRow>();
    foreach (var r in Standing(receipts))
    {
      long?[]? scores = null;
      laneScores?.TryGetValue((r.ItemId, r.IsHq, r.Retainer), out scores);
      var grade = MeltGrade.None;
      meltGrades?.TryGetValue((r.ItemId, r.IsHq), out grade);

      rows.Add(new OnMarketRow(
        r.ItemId, r.IsHq, r.ItemName, r.Retainer, Math.Max(1, r.Quantity),
        r.DecidedPrice, r.CreatedAt, RelativeAt(r.CreatedAt, now),
        r.QueuePosition, QueueStory(r), QueueTag(r), r.InterimGrade, scores, grade));
    }
    return rows;
  }

  // ========================================================================
  // Honest headline
  // ========================================================================

  /// <summary>
  /// The tab's headline: the count and the gil we are asking for across it. "at
  /// ask" is deliberate - it is what the board would pay if every row cleared at
  /// its written price, not money we have.
  /// </summary>
  internal static (int Count, long GilAtAsk) Headline(IEnumerable<OnMarketRow> rows)
  {
    var count = 0;
    long gil = 0;
    foreach (var r in rows)
    {
      count++;
      if (r.Price is long p && p > 0) gil += p * Math.Max(1, r.Quantity);
    }
    return (count, gil);
  }

  /// <summary>
  /// The limit, said out loud on the surface rather than buried in a comment. The
  /// tab is a record of asks, not a claim about the board: everything here was
  /// decided by us, and nothing here has been re-checked.
  /// </summary>
  internal static string Caveat()
    => "These are asks we wrote and nothing has closed - a sale confirm or an observed pull "
     + "is what retires a row. A listing that sold or expired while you were away still reads "
     + "here until the next pinch looks. Nothing on this tab fetches anything.";
}
