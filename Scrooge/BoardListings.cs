using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Pure roll-up and contest helpers for standing listings, computed from captured table
/// data only (never live game reads). Linked into <c>Scrooge.Tests</c>.
/// </summary>

/// <summary>
/// One own standing listing, projected off the listings table for the Listed
/// pile. A minimal captured-data record (NOT ListingRecord, which lives in the
/// Dalamud-side model) so the grouping/totals stay unit-testable.
/// </summary>
internal readonly record struct ListedLine(
  string Retainer,
  uint ItemId,
  string ItemName,
  bool IsHq,
  long UnitPrice,
  int Quantity,
  long FirstSeen);

/// <summary>Per-retainer roll-up for a collapsible Listed group: count + gil at ask.</summary>
internal readonly record struct RetainerListedTotals(string Retainer, int Count, long GilAtAsk);

internal static class BoardListings
{
  // ========================================================================
  // Item 1 - per-retainer grouping + totals (gil at ask)
  // ========================================================================

  /// <summary>
  /// Groups own standing listings into per-retainer roll-ups, richest group
  /// first. Gil-at-ask is the unit price times the stack - what the board is
  /// asking if every listing cleared at its current price.
  /// </summary>
  internal static List<RetainerListedTotals> GroupByRetainer(IEnumerable<ListedLine> listings)
    => listings
      .GroupBy(l => l.Retainer)
      .Select(g => new RetainerListedTotals(
        g.Key,
        g.Count(),
        g.Sum(l => l.UnitPrice * Math.Max(1, l.Quantity))))
      .OrderByDescending(r => r.GilAtAsk)
      .ThenBy(r => r.Retainer, StringComparer.Ordinal)
      .ToList();

  // ========================================================================
  // Melt beats the ask
  // ========================================================================

  /// <summary>The machine reason for the melt-beats-ask contest, on the flag row and its receipts.</summary>
  internal const string MeltBeatsAskReason = "melt_beats_ask";

  /// <summary>
  /// True when a standing listing's measured desynth yield strictly exceeds its asking
  /// price. Only <see cref="MeltGrade.Measured"/> evidence qualifies (never band priors or
  /// skill-up value), with no minimum gil margin. Informational only; the player decides.
  /// </summary>
  internal static bool MeltBeatsAsk(long standingAsk, long? meltScore, MeltGrade grade)
    => standingAsk > 0
       && grade == MeltGrade.Measured
       && meltScore is long melt && melt > standingAsk;

  /// <summary>
  /// Whether to actually RAISE it. A dismissal is an answer ("I know, and it
  /// stands"), so the same question must not be asked again the next time the
  /// ledger refreshes - which would be seconds later. It re-arms when the ASK
  /// moves, because that is a different question about a different price.
  /// <paramref name="dismissedAtAsk"/> is the ask on the newest dismissed flag
  /// of this class for this lane, or null when the player has never answered.
  /// </summary>
  internal static bool ShouldRaiseMeltContest(long standingAsk, long? meltScore, MeltGrade grade,
    long? dismissedAtAsk)
    => MeltBeatsAsk(standingAsk, meltScore, grade) && dismissedAtAsk != standingAsk;

  /// <summary>
  /// The flag's copy: both numbers, plainly, and the two doors. It states the
  /// inversion and invites a click - it never claims the melt is the right call,
  /// because the ask may be standing on purpose and the advisor does not know
  /// that. First law: we advise.
  /// </summary>
  internal static string MeltBeatsAskDetail(long standingAsk, long meltValue)
    => $"Desynth beats the ask: standing at {standingAsk:N0}, your own desynths of this one "
     + $"return ~{meltValue:N0} an attempt. Pull and desynth, or leave it standing - your call.";

  /// <summary>
  /// One standing lane's live numbers, as the scorer has them at refresh time -
  /// the operands the contest's question is asked of.
  /// </summary>
  internal readonly record struct MeltContestLane(long Ask, long? MeltScore, MeltGrade Grade);

  /// <summary>
  /// Returns open <c>melt_beats_ask</c> flag ids to close. Because pricing self-heal does
  /// not run on standing contests, this pass closes any flag whose listing left the board
  /// or whose ask/melt relationship no longer satisfies <see cref="MeltBeatsAsk"/>.
  /// Dismissal memory stays intact on closed/dismissed rows and re-arms on ask changes.
  /// </summary>
  internal static List<long> MeltContestsToClose(
    IEnumerable<(long Id, (uint ItemId, bool IsHq, string Retainer) Lane)> openFlags,
    IReadOnlyDictionary<(uint ItemId, bool IsHq, string Retainer), MeltContestLane> standing)
  {
    var toClose = new List<long>();
    foreach (var (id, lane) in openFlags)
    {
      if (!standing.TryGetValue(lane, out var live))
      {
        toClose.Add(id); // the listing this was about is gone
        continue;
      }
      if (!MeltBeatsAsk(live.Ask, live.MeltScore, live.Grade))
        toClose.Add(id);
    }
    return toClose;
  }

  // ========================================================================
  // The doubt branch a HELD flag acted through
  // ========================================================================

  /// <summary>
  /// Maps a persisted flag's machine reason (<c>triage_flags.reason</c>) to its
  /// <see cref="DoubtBranch"/>, keeping legacy reason strings readable across schema
  /// versions. Returns <see cref="DoubtBranch.None"/> for non-doubt guard reasons.
  /// </summary>
  internal static DoubtBranch DoubtOfFlagReason(string reason) => reason switch
  {
    // No queue and no tape - the spine's own genuine-silence branch.
    "lane_held" => DoubtBranch.NoTape,
    // Legacy reason string mapped to the dead-heat doubt branch.
    "race_declined" => DoubtBranch.DeadHeat,
    _ => DoubtBranch.None,
  };

  // ========================================================================
  // Inline contradiction summary
  // ========================================================================

  /// <summary>
  /// Formats the market evidence behind a Contradicted verdict inline
  /// ("...but the DC pays ~X on N sales / moves ~Y/day"), or empty when absent.
  /// <paramref name="payer"/> identifies the source ("the DC pays" for community history,
  /// "settled sales pay" for local lanes).
  /// </summary>
  internal static string ContradictionNote(long? median, int sales, double? velocityPerDay,
    string payer = "the DC pays")
  {
    var parts = new List<string>(2);
    if (median is long m && m > 0 && sales > 0)
      parts.Add($"{payer} ~{m:N0} on {sales} sale{(sales == 1 ? "" : "s")}");
    if (velocityPerDay is double v && v > 0)
      parts.Add($"moves ~{v:0.##}/day");
    return parts.Count > 0 ? $"...but {string.Join(" / ", parts)}." : "";
  }

  // ========================================================================
  // The next-round note - what happens NEXT to a listing that has been sitting
  // ========================================================================

  /// <summary>
  /// The forward-tense line for a standing ask: the price the next round will
  /// write, and how far that moves the current ask. The preview is the SAME
  /// number the On Market tab's List cell renders - this only dresses it, and
  /// invents nothing.
  ///
  /// <para>Three honest silences. A null preview (no lane, item never visited,
  /// or the spine refusing to price) reads EMPTY - a placeholder dash on every
  /// unpriced row would be a wall of nothing pretending to be data. A preview
  /// equal to the ask reads "holds", because "(-0%)" dresses a no-op as a cut.
  /// And a move smaller than a tenth of a percent says "&lt;0.1%" rather than
  /// rounding itself into a hold it is not.</para>
  /// </summary>
  internal static string NextRoundNote(long currentAsk, long? preview)
  {
    if (preview is not long next || next <= 0) return "";
    if (currentAsk <= 0) return $"{next:N0}";
    if (next == currentAsk) return "holds";

    var pct = (next - currentAsk) * 100.0 / currentAsk;
    var magnitude = Math.Abs(pct);
    var pctText = magnitude >= 1 ? $"{magnitude:0}%"
                : magnitude >= 0.1 ? $"{magnitude:0.#}%"
                : "<0.1%";
    return $"{next:N0} ({(pct > 0 ? "+" : "-")}{pctText})";
  }
}
