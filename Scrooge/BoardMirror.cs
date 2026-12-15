using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Pure composer for the triage board mirror: presents the last-seen board and banked sale
/// tape alongside each listing's <see cref="LaneDecision"/> call.
///
/// <para><b>Badges reflect the recorded decision directly.</b> Using
/// <see cref="LaneDecision.CraziesSkipped"/> and <see cref="LaneCensus.Dreamers"/> /
/// <see cref="LaneCensus.Sellers"/>, crashers form the foreign prefix and dreamers form
/// the foreign suffix in buyer order without re-running pricing thresholds. When the foreign
/// count or geometry does not match the decision, rows render as Unjudged.</para>
///
/// <para>Pure and Dalamud-free; linked into <c>Scrooge.Tests</c>.</para>
/// </summary>
internal static class BoardMirror
{
  /// <summary>How many rows each table shows - the game's own page depth.</summary>
  internal const int RowCap = 20;

  /// <summary>The walk's call on one listing row, worn as a badge.</summary>
  internal enum MirrorCall
  {
    /// <summary>Our own retainer's row - the walk never judges it (Decide excludes own rows from the queue).</summary>
    Own,
    /// <summary>Stepped over: a lone crazy, or part of an outnumbered pack (A11).</summary>
    Crasher,
    /// <summary>The real queue - the line a buyer actually walks.</summary>
    Competitor,
    /// <summary>Above the 3x flag line - asking past 3x recent sales. Still in line; the walk may undercut ahead of one.</summary>
    Dreamer,
    /// <summary>Not in the judged line: an NQ row while the HQ lane is being priced (A12).</summary>
    OffLane,
    /// <summary>No walk on record for this board, or the board moved since it ran - no honest badge exists.</summary>
    Unjudged,
  }

  /// <summary>One board row, in buyer order, with the walk's call.</summary>
  internal readonly record struct MirrorRow(
    long UnitPrice, int Quantity, bool IsHq, bool IsOwn, string Retainer, MirrorCall Call);

  /// <summary>One settled sale off the banked tape, newest first.</summary>
  internal readonly record struct MirrorSaleRow(
    long UnitPrice, int Quantity, bool IsHq, string Buyer, string WhenText);

  /// <summary>
  /// The composed mirror: both tables capped at <see cref="RowCap"/>, each under a
  /// header that carries its own age - the same honesty grammar every other
  /// surface speaks (a read is only as good as its clock).
  /// </summary>
  internal readonly record struct MirrorModel(
    IReadOnlyList<MirrorRow> Rows, string BoardHeader,
    IReadOnlyList<MirrorSaleRow> Sales, string TapeHeader);

  /// <summary>
  /// Composes the mirror. <paramref name="decision"/> is the walk's verdict over
  /// THIS banked board (the BoardCache preview seam - one composition, now three
  /// callers); null means no walk could run and every row reads Unjudged.
  /// <paramref name="hqOnly"/> overrides whether NQ rows sit off-lane (defaults to
  /// <paramref name="itemIsHq"/> when omitted; live parity passes <c>HqPricing &amp;&amp; isHq</c>).
  /// </summary>
  internal static MirrorModel Compose(
    IReadOnlyList<MarketEvents.BoardListing> snapshot, long scanAt,
    IReadOnlyList<SaleHistorySchema.BankedSale> sales, bool itemIsHq,
    LaneDecision? decision, long nowUnix, bool? hqOnly = null)
  {
    // The buyer's order, exactly as Decide sorts its queue: price ascending, ties
    // broken toward the better quality (at equal money every buyer takes the
    // better item first). Own rows keep their seat in the same line - the game
    // shows them there, and so do we.
    var rows = snapshot
      .OrderBy(static l => l, LanePricing.BuyerOrder(itemIsHq))
      .ToList();

    // The judged line (A12): combined when hqOnly is false, HQ-only when true
    // (defaults to itemIsHq when omitted). Rows outside it are OffLane by
    // definition, whatever the walk said.
    var filterHq = hqOnly ?? itemIsHq;
    var inLane = rows.Select(l => LaneListing.InLane(l.IsHq, filterHq)).ToList();
    var foreignPrices = rows.Where((l, i) => inLane[i] && !l.IsOwn)
      .Select(l => l.UnitPrice).ToList();
    var foreignInLane = foreignPrices.Count;

    // Verify both foreign seller count and recorded geometry before badging rows;
    // a count collision on a changed board must fall back to Unjudged rather than mislabel rows.
    var judged = false;
    var skipped = 0;
    var dreamers = 0;
    if (decision is { } d && d.Census.Sellers == foreignInLane && GeometryMatches(d, foreignPrices))
    {
      judged = true;
      skipped = d.CraziesSkipped;
      dreamers = d.Census.Dreamers;
    }

    var calls = new List<MirrorRow>(rows.Count);
    var foreignSeen = 0;
    for (var i = 0; i < rows.Count; i++)
    {
      var l = rows[i];
      MirrorCall call;
      if (!inLane[i]) call = MirrorCall.OffLane;
      else if (l.IsOwn) call = MirrorCall.Own;
      else if (!judged) call = MirrorCall.Unjudged;
      else
      {
        // Crashers are the foreign prefix, dreamers the foreign suffix - the
        // walk's own geometry (both walks stop at the first row they keep, and
        // the flag line is a price line the sort has already grouped).
        call = foreignSeen < skipped ? MirrorCall.Crasher
          : foreignSeen >= foreignInLane - dreamers ? MirrorCall.Dreamer
          : MirrorCall.Competitor;
        foreignSeen++;
      }
      calls.Add(new MirrorRow(l.UnitPrice, l.Quantity, l.IsHq, l.IsOwn, l.Retainer, call));
    }

    var boardHeader = rows.Count == 0
      ? "No board rows banked - the last scan saw an empty board, or this board has never been read."
      : rows.Count > RowCap
        ? $"Board as of {Durations.Ago(Math.Max(0, nowUnix - scanAt))} - {rows.Count} rows, showing the first {RowCap}"
        : $"Board as of {Durations.Ago(Math.Max(0, nowUnix - scanAt))} - {rows.Count} row{(rows.Count == 1 ? "" : "s")}";

    // The tape rides newest-first off the ring, both qualities - the flag column
    // says which line each sale settled in.
    var tape = sales
      .OrderByDescending(s => s.SaleTime)
      .Take(RowCap)
      .Select(s => new MirrorSaleRow(s.UnitPrice, s.Quantity, s.IsHq, s.BuyerName,
        Durations.Ago(Math.Max(0, nowUnix - s.SaleTime))))
      .ToList();

    var tapeHeader = tape.Count == 0
      ? "No sales banked - the tape has never spoken for this item."
      : sales.Count > tape.Count
        ? $"Sale tape - newest {tape.Count} of {sales.Count} banked"
        : $"Sale tape - {tape.Count} sale{(tape.Count == 1 ? "" : "s")} banked";

    return new MirrorModel(calls.Take(RowCap).ToList(), boardHeader, tape, tapeHeader);
  }

  /// <summary>
  /// Verifies the decision's crasher floor/ceiling and anchor price against the snapshot's
  /// foreign in-lane prices in buyer order. Decisions without row identity pass on count alone.
  /// </summary>
  private static bool GeometryMatches(LaneDecision d, IReadOnlyList<long> foreign)
  {
    var skipped = d.CraziesSkipped;
    if (skipped > foreign.Count) return false;
    if (skipped > 0)
    {
      if (d.CrasherFloor is not long floor || d.CrasherCeiling is not long ceiling) return false;
      if (foreign[0] != floor || foreign[skipped - 1] != ceiling) return false;
    }
    if (d.AnchorIsListing && d.Anchor is long anchor)
    {
      if (skipped >= foreign.Count || foreign[skipped] != anchor) return false;
    }
    return true;
  }

  /// <summary>
  /// Plain-English one-line pricing summary for the Board Mirror footer,
  /// built directly from the structured decision fields.
  /// </summary>
  internal static string SummaryLine(LaneDecision decision)
  {
    var action = decision.Outcome switch
    {
      LaneOutcome.EmptyBoard when decision.Anchor is long a
        => $"No competing listings - priced at top of recent sales ({a:N0}g).",
      LaneOutcome.EmptyBoard
        => "No competing listings on the board.",
      LaneOutcome.PremiumFromNq when decision.Anchor is long a
        => $"No HQ listings or HQ sales - priced from NQ sales with HQ markup ({a:N0}g).",
      LaneOutcome.HeldThinHistory
        => "No competing listings and too few recent sales to price automatically.",
      LaneOutcome.CrazySkipped => FormatCrasherSkip(decision),
      LaneOutcome.Undercut when decision.Anchor is long a
        => $"Undercut cheapest competitor ({a:N0}g).",
      _ => "Board evaluated.",
    };

    var census = decision.Census;
    string sales;
    if (census.BandLow is double lo && census.BandHigh is double hi && census.SaleCount > 0)
    {
      var low = (long)Math.Round(lo);
      var high = (long)Math.Round(hi);
      var range = low == high ? $"{low:N0}g" : $"{low:N0}-{high:N0}g";
      var pace = census.PerDay is double v ? $", ~{v:0.##}/day" : "";
      sales = $"Recent sales: {range} ({census.SaleCount} sale{(census.SaleCount == 1 ? "" : "s")}{pace}).";
    }
    else if (census.SaleCount == 0)
    {
      sales = "No recent sales on record.";
    }
    else
    {
      sales = $"Only {census.SaleCount} recent sale{(census.SaleCount == 1 ? "" : "s")} on record.";
    }

    return $"{action} {sales}";
  }

  private static string FormatCrasherSkip(LaneDecision decision)
  {
    var n = Math.Max(1, decision.CraziesSkipped);
    var span = decision.CrasherFloor is long lo
      ? (decision.CrasherCeiling is long hi && hi != lo ? $" ({lo:N0}-{hi:N0}g)" : $" ({lo:N0}g)")
      : "";
    var lowBalls = $"{n} low ball{(n == 1 ? "" : "s")}{span}";
    if (decision.Anchor is long a)
    {
      return decision.AnchorIsListing
        ? $"Skipped {lowBalls}; undercut {a:N0}g."
        : $"Skipped {lowBalls}; priced at top of recent sales ({a:N0}g).";
    }
    return $"Skipped {lowBalls}.";
  }

  /// <summary>The badge's one word, spelled once.</summary>
  internal static string CallWord(MirrorCall call) => call switch
  {
    MirrorCall.Own => "yours",
    MirrorCall.Crasher => "crasher",
    MirrorCall.Competitor => "competitor",
    MirrorCall.Dreamer => "dreamer",
    MirrorCall.OffLane => "off-lane",
    _ => "",
  };
}
