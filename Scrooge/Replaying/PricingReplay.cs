#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Microsoft.Data.Sqlite;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// THE PRICING CHECK: every pricing pass a recorded Round made, re-decided by the current code
/// through the real decision door on the replay doors and compared with what the Round did with
/// its panel. The replay walks the stream in order: board records go to the pipeline's real
/// board feed (which rolls the recorded dice and banks each sale history into the book, as
/// live), the Round's mid-Round settings saves replace the settings, and at each pass record the
/// board read's last step runs (completing an incomplete board from the recorded search list,
/// <see cref="ItemPricingPipeline.ReplayBoardLadder"/>), then the pass's snapshot is rebuilt
/// from its record and decided. Decide only: nothing is applied, written to the panel, or
/// booked (stepped execution lives in <see cref="RoundReplay"/>). Runs inside a plugin
/// initialized with the replay switch set (invoked by the Bench via reflection); real capsules
/// are never checked inside Scrooge's unit tests. Debug-only.
/// </summary>
internal static class PricingReplay
{
  /// <summary>What the check found: each pass, what diverged, and the stop if the replay stopped.</summary>
  internal sealed record Report(
    CapsuleLabel Label,
    IReadOnlyList<PassCheck> Passes,
    int SettingsApplied,
    IReadOnlyList<string> Divergences,
    IReadOnlyList<CapsuleRecord> UnaskedRolls,
    int RoundReceipts,
    IReadOnlyList<BookReceipt> UnclaimedReceipts,
    string? Stopped)
  {
    internal int Matched => Passes.Count(p => p.Matched);

    /// <summary>
    /// The check held: the replay never stopped, every pass matched, every receipt the Round wrote
    /// was claimed, nothing was asked differently, and every roll the Round made was asked again.
    /// Anything else is a difference, and a difference fails the check (it is printed either way).
    /// </summary>
    internal bool Held => Stopped is null && Matched == Passes.Count && UnclaimedReceipts.Count == 0
      && Divergences.Count == 0 && UnaskedRolls.Count == 0;

    /// <summary>The report as text: the tally first, then every pass that did not match with its reason, then what diverged.</summary>
    internal IReadOnlyList<string> Lines()
    {
      var lines = new List<string>
      {
        $"Round {Label.RunId} (recorded by {Label.Build}): {Passes.Count} pricing passes decided again, {Matched} match the Round, {Passes.Count - Matched} do not. {(Held ? "HELD" : "NOT HELD")}.",
        $"Settings saves replayed: {SettingsApplied}. Rolls the Round made that no replayed code asked for: {UnaskedRolls.Count}.",
        $"Decision receipts the Round wrote (book-after.db): {RoundReceipts}; claimed by a replayed pass: {RoundReceipts - UnclaimedReceipts.Count}; claimed by none: {UnclaimedReceipts.Count}.",
      };
      if (Stopped is not null) lines.Add($"STOPPED: {Stopped}");
      foreach (var p in Passes.Where(p => !p.Matched))
        lines.Add($"  pass at record {p.Seq}, {p.Item}: {string.Join("; ", new[] { p.Reason, p.ReceiptReason }.Where(r => r is not null))} ({p.Detail})");
      foreach (var r in UnclaimedReceipts)
        lines.Add($"  receipt {r.Id} (item {r.ItemId}{(r.IsHq ? " HQ" : "")}, {r.RetainerName}, {r.Outcome} at {r.DecidedPrice?.ToString("N0") ?? "no price"}): no replayed pass would write it");
      foreach (var d in Divergences) lines.Add($"  diverged: {d}");
      foreach (var r in UnaskedRolls) lines.Add($"  unasked roll: record {r.Seq} ({r.Kind} {r.Payload.GetRawText()})");
      return lines;
    }
  }

  /// <summary>
  /// Bench reflection entry point: runs the pricing check across the capsule named by
  /// <see cref="ReplaySwitch"/>. Throws when the plugin was not initialized in replay mode.
  /// </summary>
  internal static Report Run()
  {
    var session = Plugin.Replay
      ?? throw new InvalidOperationException($"no replay: set AppContext data '{ReplaySwitch.Key}' to a capsule folder before the plugin's types load");
    var pipeline = Plugin.PinchHost.Pricing;
    var passes = new List<PassReceipt>();
    var settings = 0;
    RoundReplayHost.SaySaleHistoryOnce(session);
    while (session.Step())
    {
      var record = session.Current!;
      try
      {
        if (record.Door == BoardFeed.Door)
          pipeline.ReplayBoard(record);
        else if (record.Door == SaleHistoryRecorder.Door && record.Kind == SaleHistoryRecorder.SaleHistoryKind)
          RoundReplayHost.HandOver(ReplaySaleHistory.Read(record)); // the own-sales fallback reads the last sale it moves
        else if (record.Door == Capsule.CapsuleDoor && record.Kind == Capsule.SettingsKind)
        {
          Plugin.ReplaySettings(RoundReplayHost.ReadSettings(record));
          settings++;
        }
        else if (record.Door == PricingRecorder.Door && record.Kind == PricingRecorder.PassKind)
          passes.Add(Decide(session, pipeline, record));
      }
      catch (ReplayGapException)
      {
        break;
      }
      if (session.Stopped is not null) break;
    }
    var rows = RoundReceipts(session);
    var checks = PassCheck.AgainstReceipts(passes, rows, out var unclaimed);
    return new Report(session.Label, checks, settings, session.Divergences,
      session.Unasked(RecordingDice.Door), rows.Count, unclaimed, session.Stopped?.Message);
  }

  /// <summary>
  /// The decision receipts the Round wrote: every row of <c>book-after.db</c> written from the
  /// Round's start on, in write order. A capsule without <c>book-after.db</c> has none to hold
  /// the passes against and stops the check.
  /// </summary>
  private static IReadOnlyList<BookReceipt> RoundReceipts(ReplaySession session)
  {
    var path = Path.Combine(session.Folder, Capsule.BookAfterFile);
    if (!File.Exists(path))
      throw new InvalidOperationException($"the capsule has no {Capsule.BookAfterFile}, so the Round's receipts cannot be read");
    return ReceiptsIn(path, session.Label.BeganUtcMs / 1000);
  }

  /// <summary>
  /// The decision receipts a book holds from <paramref name="fromUnix"/> on, in write order, read
  /// through a read-only connection of its own (a book the plugin holds open reads too: SQLite's
  /// readers see what its writer committed). The stepped replay reads the book it replayed into.
  /// </summary>
  internal static IReadOnlyList<BookReceipt> ReceiptsIn(string path, long fromUnix)
  {
    using var book = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
    book.Open();
    using var read = book.CreateCommand();
    read.CommandText = "SELECT id, created_at, item_id, is_hq, retainer_name, outcome, decided_price FROM decision_receipts WHERE created_at >= $from ORDER BY id";
    read.Parameters.AddWithValue("$from", fromUnix);
    var rows = new List<BookReceipt>();
    using var r = read.ExecuteReader();
    while (r.Read())
      rows.Add(new BookReceipt(r.GetInt64(0), r.GetInt64(1), (uint)r.GetInt64(2), r.GetInt64(3) != 0, r.GetString(4),
        r.GetString(5), r.IsDBNull(6) ? null : r.GetInt64(6)));
    return rows;
  }

  /// <summary>Decides one recorded pass again and compares it with the Round's acts up to the next pass.</summary>
  private static PassReceipt Decide(ReplaySession session, ItemPricingPipeline pipeline, CapsuleRecord record)
  {
    var pass = RecordedPass.Read(record);
    PricingVerdict? verdict = null;
    Exception? threw = null;
    try
    {
      if (pass.Item is { } item) pipeline.ReplayBoardLadder(item);
      verdict = Plugin.PricingRecorder.Decide(pipeline.ReplaySnapshot(pass));
    }
    catch (ReplayGapException)
    {
      throw;
    }
    catch (Exception ex)
    {
      threw = ex;
    }
    var check = PassCheck.Of(pass, verdict, threw, ActsAfter(session, session.At))
      with { Detail = $"replayed board: {pipeline.ReplayBoardState()}; outcome {verdict?.Outcome.ToString() ?? "none"}" };
    return new PassReceipt(check, record.UtcMs, verdict?.Receipt, verdict?.AdoptedReceiptId,
      Standing(pass, verdict), pass.Item?.RetainerName ?? "");
  }

  /// <summary>
  /// What the pass ending trues the pass's receipt up to (<see cref="PricingPassEnding"/>): the ask
  /// that stands after the decision, <see cref="ListingAccounting.ListedUnitValue"/> over what landed
  /// on the item, and nothing for recon or a refused cached post (0: the ending trues nothing up).
  /// The insert banks the anchor; this is what the book after holds.
  /// </summary>
  private static long Standing(RecordedPass pass, PricingVerdict? verdict)
  {
    if (verdict is null || pass.Item is not { } item) return 0;
    var landed = verdict.Final ?? verdict.Priced;
    return ListingAccounting.ListedUnitValue(
      landed?.Result ?? item.Result, landed?.FinalPrice ?? item.FinalPrice, item.CurrentListingPrice,
      postedNothing: pass.Mode == RunMode.Recon || verdict.CachedRefused);
  }

  /// <summary>The Round's recorded Actor records after the record at <paramref name="index"/>, up to the next pricing pass.</summary>
  private static IReadOnlyList<CapsuleRecord> ActsAfter(ReplaySession session, int index)
  {
    var acts = new List<CapsuleRecord>();
    for (var i = index + 1; i < session.Records.Count; i++)
    {
      var r = session.Records[i];
      if (r.Door == PricingRecorder.Door && r.Kind == PricingRecorder.PassKind) break;
      if (r.Door == RecordingActor.Door) acts.Add(r);
    }
    return acts;
  }
}
#endif
