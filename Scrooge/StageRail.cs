using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>Where one stage stands, as the rail draws it.</summary>
internal enum RailState
{
  /// <summary>Finished this round.</summary>
  Done,
  /// <summary>The stage the deck is offering right now.</summary>
  Current,
  /// <summary>It died. The round is frozen here until the player resumes.</summary>
  Halted,
  /// <summary>Has work, waiting its turn.</summary>
  Pending,
  /// <summary>Nothing to do - skipped silently, not buried (work can still appear).</summary>
  Empty,
}

/// <summary>
/// Provenance of a rail row's ETA so callers distinguish banked estimates, live-run
/// countdowns, and player-gated stages.
/// </summary>
internal enum EtaBasis
{
  /// <summary>
  /// The banked estimate: this stage's own measured per-item pace times its load. A
  /// null ETA under this basis means UNMEASURED - the stage has never run, and says so.
  /// The default, because it is what every stage answers unless something better exists.
  /// </summary>
  Measured,

  /// <summary>
  /// The run in flight's OWN remaining countdown, handed in by the caller. Strictly
  /// better evidence than the banked estimate: it is calibrated against the items this
  /// very run has already finished, and it does not care what the stage is still holding.
  /// </summary>
  LiveRun,

  /// <summary>
  /// There is no duration here to measure - the stage is waiting on the human. Not a
  /// missing measurement; an absent one, permanently. See <see cref="StageRail.Hinge"/>.
  /// </summary>
  WaitsOnYou,
}

/// <summary>
/// One rail row: a stage, where it stands, how much it holds, how long it should take,
/// and on whose word (<see cref="EtaBasis"/>). Defaults to <see cref="EtaBasis.Measured"/>
/// (pace times load, null when unmeasured).
/// </summary>
internal readonly record struct RailRow(
  RoundStage Stage, RailState State, int Count, long? EtaMs,
  EtaBasis Basis = EtaBasis.Measured);

/// <summary>
/// Stage checklist and ETA summary model for the Run Log and round stepper.
///
/// <para>Each stage quotes its persisted per-item pace (<c>AvgMsPerItemByStage</c>)
/// multiplied by load, or null when unmeasured (never borrows another stage's rate).
/// Three ETA rules apply:</para>
/// <list type="bullet">
///   <item><b>An active running stage quotes its live run countdown</b> (<c>RunLifecycle.Eta</c>)
///     rather than <c>pace x holding</c>, which drops to zero as a walking stage
///     progresses.</item>
///   <item><b>An armed pinch quotes its listed asks</b> (<c>pinchListedAsks</c>), since
///     pinch stages no pre-built bag pile and re-reads standing listings.</item>
///   <item><b>The human review hinge reports <see cref="EtaBasis.WaitsOnYou"/></b> while
///     active - see <see cref="Hinge"/>.</item>
/// </list>
///
/// Pure and Dalamud-free (linked into Scrooge.Tests): callers supply counts, live run
/// countdowns, and banked paces.
/// </summary>
internal static class StageRail
{
  /// <summary>
  /// The human review stage (<see cref="RoundStage.Triage"/>). Waiting on player
  /// confirmation has no plugin-measured per-item pace (triage standing actions bank
  /// into <see cref="RoundStage.BellRun"/>), so an active hinge reports
  /// <see cref="EtaBasis.WaitsOnYou"/> rather than claiming an unmeasured timer.
  /// </summary>
  internal const RoundStage Hinge = RoundStage.Triage;

  /// <summary>
  /// Builds the stage rail. <paramref name="msPerItem"/> returns 0 for unmeasured
  /// stages (producing a null ETA rather than zero).
  ///
  /// <para><paramref name="liveRunEtaMs"/> supplies the active stage's live run
  /// countdown in ms (or null before the first item lands, falling back to the banked
  /// pace estimate).</para>
  ///
  /// <para><paramref name="pinchListedAsks"/> supplies the listed-ask load when pinch
  /// holds zero staged rows; an explicit positive count takes precedence.</para>
  /// </summary>
  internal static List<RailRow> Build(
    Func<RoundStage, int> countOf,
    Func<RoundStage, bool> hasWork,
    Func<RoundStage, bool> isDone,
    RoundStage? current,
    RoundStage? halted,
    Func<RoundStage, float> msPerItem,
    long? liveRunEtaMs = null,
    int pinchListedAsks = 0,
    RoundMode mode = RoundMode.FullRound,
    Func<RoundStage, int>? doneCountOf = null)
  {
    var order = RoundPlan.OrderFor(mode);
    var rows = new List<RailRow>(order.Length);
    foreach (var stage in order)
    {
      var state = halted == stage ? RailState.Halted
        : isDone(stage) ? RailState.Done
        : current == stage ? RailState.Current
        : hasWork(stage) ? RailState.Pending
        : RailState.Empty;

      var count = state == RailState.Done ? (doneCountOf?.Invoke(stage) ?? 0) : countOf(stage);
      var (eta, basis) = EtaOf(stage, state, count, msPerItem, liveRunEtaMs, pinchListedAsks);
      rows.Add(new RailRow(stage, state, count, eta, basis));
    }
    return rows;
  }

  /// <summary>
  /// Computes one row's ETA and provenance: finished/empty stages owe nothing, an active
  /// hinge waits on the player, a live run countdown outranks banked estimates, and other
  /// stages use measured pace times load.
  /// </summary>
  private static (long? Ms, EtaBasis Basis) EtaOf(
    RoundStage stage, RailState state, int count,
    Func<RoundStage, float> msPerItem, long? liveRunEtaMs, int pinchListedAsks)
  {
    // A finished or empty stage has no time left to spend, whatever it counts.
    if (state is RailState.Done or RailState.Empty) return (null, EtaBasis.Measured);

    // Review waits on the player ONLY when Review is the current stage.
    if (stage == Hinge)
      return (null, state == RailState.Current ? EtaBasis.WaitsOnYou : EtaBasis.Measured);

    // The run in flight speaks for its own stage. Strictly better evidence than pace x
    // holding, and on a self-extinguishing stage it is the ONLY evidence.
    if (state == RailState.Current && liveRunEtaMs is long live) return (live, EtaBasis.LiveRun);

    return (Eta(LoadOf(stage, count, pinchListedAsks), msPerItem(stage)), EtaBasis.Measured);
  }

  /// <summary>
  /// THE SECOND OPERAND, once: what a stage's pace should be multiplied by. Normally
  /// its holding, except for the armed pinch, whose holding is structurally zero - it
  /// re-reads the board rather than staging rows - so it prices the listed asks it
  /// will visit instead. A caller that does give the pinch a real load keeps it: a
  /// count of things staged outranks a forecast of things to visit.
  ///
  /// <para>Both estimators need this substitution - the rail's per-row ETA and
  /// <see cref="PlanMachineMs"/>'s round total - and the fit check compares the
  /// second against the rail's own footer. Two spellings of the pinch's operand is
  /// how those two numbers would come to disagree.</para>
  /// </summary>
  private static int LoadOf(RoundStage stage, int count, int pinchListedAsks)
    => stage == RoundStage.Pinch && count <= 0 ? pinchListedAsks : count;

  /// <summary>
  /// A stage's remaining time: its own measured pace times what it holds. Null
  /// when either operand is missing - no rate yet, or nothing to do.
  /// </summary>
  internal static long? Eta(int count, float msPerItem)
    => count > 0 && msPerItem > 0f ? (long)(msPerItem * count) : null;

  /// <summary>
  /// Total remaining machine time across armed stages, or null if any armed stage lacks
  /// a measured pace or the review <see cref="Hinge"/> is currently active.
  ///
  /// <para><b>Live run countdowns participate.</b> The running stage's live countdown
  /// adds directly into the total so the round header stays populated mid-run.</para>
  ///
  /// <para><b>An open hinge nulls the total deliberately.</b> Header duration covers an
  /// automated work window; while an unbounded human review pause sits ahead of the Act
  /// half, the header suppresses the total until the player rules.</para>
  /// </summary>
  internal static long? RemainingMs(IReadOnlyList<RailRow> rows)
  {
    var (total, costed, hingeOpen) = SumRows(rows);
    if (hingeOpen) return null; // armed, and no duration exists
    return costed ? total : null;
  }

  /// <summary>
  /// Shared walk across armed rail rows used by both <see cref="RemainingMs"/> and
  /// <see cref="ReturnClockLine"/>. Reports summed machine time, whether any stage
  /// was costed, and whether the hinge is open (each caller decides how to present
  /// an open hinge). Returns <c>Costed = false</c> if any non-hinge armed stage lacks
  /// a measured ETA.
  /// </summary>
  private static (long Total, bool Costed, bool HingeOpen) SumRows(IReadOnlyList<RailRow> rows)
  {
    long total = 0;
    var costed = false;
    var hingeOpen = false;
    foreach (var row in rows)
    {
      if (row.State is RailState.Done or RailState.Empty) continue;
      if (row.Stage == Hinge)
      {
        if (row.Basis == EtaBasis.WaitsOnYou) hingeOpen = true;
        continue;
      }
      if (row.EtaMs is not long ms) return (0, false, hingeOpen);
      total += ms;
      costed = true;
    }
    return (total, costed, hingeOpen);
  }

  /// <summary>An ETA said the way the rest of the round says durations.</summary>
  internal static string EtaText(long? etaMs)
    => etaMs is long ms ? $"~{Durations.Span(ms / 1000)}" : "no timing yet";

  /// <summary>
  /// Total estimated machine time across all armed stages (excluding the review
  /// <see cref="Hinge"/>) for comparing whether the entire round fits before retainers
  /// return. Sums per-stage pace times load (using <paramref name="pinchListedAsks"/>
  /// when pinch holds zero), returning null if any armed stage lacks a measured pace.
  /// </summary>
  internal static long? PlanMachineMs(
    Func<RoundStage, int> countOf, Func<RoundStage, float> msPerItem, int pinchListedAsks = 0,
    RoundMode mode = RoundMode.FullRound)
  {
    long total = 0;
    var costed = false;
    foreach (var stage in RoundPlan.OrderFor(mode))
    {
      if (stage == Hinge) continue;
      var count = LoadOf(stage, countOf(stage), pinchListedAsks);
      if (count <= 0) continue;
      if (Eta(count, msPerItem(stage)) is not long ms) return null;
      total += ms;
      costed = true;
    }
    return costed ? total : null;
  }

  /// <summary>
  /// Formats the retainer-return deadline alongside remaining machine work time.
  ///
  /// <para>Sums machine time past an open hinge (adding "after you rule") so the
  /// player can compare automated work remaining against the retainer deadline while
  /// deciding in Review. Omits the round estimate if any armed stage is unmeasured.</para>
  /// </summary>
  internal static string ReturnClockLine(long returnSecs, IReadOnlyList<RailRow> rows)
  {
    if (returnSecs <= 0) return "retainers are back - the haul is waiting";

    var (machine, costed, hingeOpen) = SumRows(rows);

    var lead = $"retainers return in ~{Durations.Span(returnSecs)}";
    if (!costed) return lead;
    var est = $"~{Durations.Span(machine / 1000)}";
    return hingeOpen
      ? $"{lead}, and the round has an estimated {est} in it after you rule"
      : $"{lead}, and the round has an estimated {est} in it";
  }

  /// <summary>
  /// Retainer-return-only readout for the stepper meta strip, without duplicating the
  /// round estimate already shown on the left or inside the active stage card.
  /// </summary>
  internal static string ReturnOnlyClockLine(long returnSecs)
    => returnSecs <= 0
      ? "Retainers are back - the haul is waiting"
      : $"Retainers return in ~{Durations.Span(returnSecs)}";

  /// <summary>
  /// The rail's ETA suffix slot: per-stage pinch/bag-scan/machine timers stay off the
  /// rail (Timing lives in the overall remaining ETA and retainer-return note); only an
  /// active Review step announces " - waits on you".
  /// </summary>
  internal static string EtaSuffix(in RailRow row)
    => row.Basis == EtaBasis.WaitsOnYou ? " - waits on you" : "";

  /// <summary>
  /// Suffix shown on empty stages; <paramref name="stage"/> stays in the signature
  /// for per-stage wording flexibility.
  /// </summary>
  internal static string EmptyNote(RailState state, RoundStage stage)
    => state != RailState.Empty ? "" : "  (nothing to do)";

  /// <summary>
  /// THE RAIL'S HEADER LINE. The round's total remaining work, or just "Round" when
  /// something in it has no clock (an open hinge waits on a human, and a round with a
  /// human in it has no total).
  /// </summary>
  internal static string HeaderText(long? remainingMs)
    => remainingMs is long ms ? $"Round - {EtaText(ms)} of work left" : "Round";

  /// <summary>
  /// Plain-text mode label paired with overall remaining time (e.g.
  /// <c>Full Round · ~2m left</c>) for the wizard's stepper meta strip.
  /// </summary>
  internal static string ModeHeaderText(RoundMode mode, long? remainingMs)
  {
    var label = mode == RoundMode.RepriceListings ? "Reprice Listings" : "Full Round";
    return remainingMs is long ms ? $"{label} · ~{Durations.Span(ms / 1000)} left" : label;
  }

  /// <summary>
  /// Formats one rail row (glyph, stage name, count, ETA slot, empty note), shared
  /// between Run Log rendering and Copy All so copied text matches the window.
  /// </summary>
  internal static string RowText(in RailRow row)
  {
    var count = row.Count > 0 ? $" ({row.Count})" : "";
    return $" {Glyph(row.State)} {RoundPlan.StageName(row.Stage)}{count}"
      + $"{EtaSuffix(row)}{EmptyNote(row.State, row.Stage)}";
  }

  /// <summary>The rail glyph for a stage's state - the deck's own vocabulary.</summary>
  internal static string Glyph(RailState state) => state switch
  {
    RailState.Halted => "!",
    RailState.Done => "x",
    RailState.Current => ">",
    _ => ".",
  };
}
