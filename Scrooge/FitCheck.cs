using System;

namespace Scrooge;

/// <summary>The four things the fit check can say at the round's press.</summary>
internal enum FitVerdict
{
  /// <summary>The padded pinch estimate clears the venture return - fire normally.</summary>
  Fits,
  /// <summary>The pinch would still be running when the haul lands - advise waiting, but never refuse.</summary>
  DoesntFit,
  /// <summary>The board read is younger than the re-pinch floor - the round skips the pinch.</summary>
  BoardFresh,
  /// <summary>One of the two clocks can't be read - say so and DON'T block (advise-only degradation).</summary>
  NoData,
}

/// <summary>
/// Pre-launch fit check comparing estimated Round machine time against the soonest
/// venture return. Advisory only - never blocks execution, requiring at most a deliberate
/// "Start anyway" click when a Round would outrun returning ventures.
/// <list type="bullet">
///   <item>Round estimate: total machine time across enabled stages from
///     <see cref="StageRail.PlanMachineMs"/> (using per-stage banked pace over the
///     book-kept roster; turn-in is summed cleanly as an approximation).</item>
///   <item>Return countdown: seconds until the soonest venture completes
///     (<see cref="GameReads.SoonestVentureReturnSeconds"/>).</item>
/// </list>
/// Pure and Dalamud-free; linked into <c>Scrooge.Tests</c>.
/// </summary>
internal sealed record FitCheck(FitVerdict Verdict, string Message)
{
  /// <summary>
  /// "Comfortably" from the spec: a small safety pad on the estimate so a pinch
  /// that only JUST fits is treated as not fitting. A named constant, not a
  /// config knob - it is the meaning of "comfortably", not a tunable cadence
  /// number. (est * 1.25: a 20m pinch wants 25m of runway.)
  /// </summary>
  internal const double SafetyMargin = 1.25;

  /// <summary>Board fresh - the deck's pinch stage has no work (opens past the pinch).</summary>
  internal bool SkipPinch => Verdict == FitVerdict.BoardFresh;

  /// <summary>Doesn't fit - the deck relabels the fire button to a deliberate "Start anyway".</summary>
  internal bool RequiresConfirm => Verdict == FitVerdict.DoesntFit;

  /// <summary>
  /// The verdict at press. <paramref name="estMs"/> is the pinch ETA in
  /// milliseconds (null when no timing is on record); <paramref name="returnSeconds"/>
  /// is seconds until the soonest venture returns (null when no venture clock is
  /// readable - not at a bell, retainers all idle, no ventures out);
  /// <paramref name="boardAgeSeconds"/> is the age of the last full board read
  /// (null when the board was never scanned - which is NOT fresh);
  /// <paramref name="repinchFloor"/> is the config re-pinch floor (seeded 4h).
  /// </summary>
  internal static FitCheck AtPress(long? estMs, long? returnSeconds,
    long? boardAgeSeconds, TimeSpan repinchFloor)
  {
    // 1. Board fresh wins first: a current board means the pinch is skipped, so
    // there is no long pinch to collide with the return - the clocks are moot.
    if (boardAgeSeconds is long age && age >= 0 && age < repinchFloor.TotalSeconds)
    {
      // Speak in player-facing terms rather than internal stage names.
      var floor = $"{repinchFloor.TotalHours:0.#}h";
      return new FitCheck(FitVerdict.BoardFresh,
        $"Board read is fresh (under {floor}) - skips re-check");
    }

    // 2. A blind clock never gates - name which one it can't see and fire anyway.
    if (estMs is not long est || returnSeconds is not long ret)
    {
      var blind = (estMs, returnSeconds) switch
      {
        (null, null) => "can't see either clock (no pinch timing yet, no venture clock)",
        (null, _) => "can't estimate the round yet (no pinch timing on record)",
        _ => "can't see the retainer clock (no ventures out, or not at a bell)",
      };
      return new FitCheck(FitVerdict.NoData, $"{blind} - firing without a fit check");
    }

    // 3. Two measured clocks. The padded estimate (ms) must clear the return (ms).
    //
    // Compare padded estimate (est * SafetyMargin) against return countdown and surface
    // "+ safety" in the copy so the displayed numbers match the comparison.
    var estText = ShortDur(est / 1000);
    var retText = ShortDur(ret);
    if (est * SafetyMargin <= ret * 1000L)
      return new FitCheck(FitVerdict.Fits,
        $"round est. ~{estText} + safety vs ~{retText} return - fits");
    return new FitCheck(FitVerdict.DoesntFit,
      $"~{estText} + safety vs ~{retText} return - wait for the haul and fold it into one run.");
  }

  /// <summary>
  /// Formats a duration in seconds via <see cref="Durations.Span"/> for fit-check copy,
  /// rail ETAs, and override button labels.
  /// </summary>
  internal static string ShortDur(long seconds) => Durations.Span(seconds);
}
