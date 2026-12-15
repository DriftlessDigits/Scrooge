using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Declarative expected-state precondition model and transition-ladder evaluator.
///
/// This file is the pure half: it reads no game state directly (that lives in
/// <see cref="SpineSensors"/>, Dalamud-side), instead evaluating a
/// <see cref="FacetReading"/> per expectation and selecting a ladder rung. Kept
/// Dalamud-free so it links into Scrooge.Tests.
/// </summary>
internal static class Spine
{
  /// <summary>
  /// Transition ladder, in order of preference. When an expectation is unmet,
  /// the advisor selects the highest rung the expectation declares:
  /// <list type="number">
  ///   <item><see cref="SelfNavigate"/> - the advisor closes the gap itself
  ///     (e.g. navigating from the retainer roster into a sell view).</item>
  ///   <item><see cref="PortOnClick"/> - offer a player-clicked teleport via
  ///     <see cref="PortPlan"/> on the deck and stage rail without auto-casting.</item>
  ///   <item><see cref="WalkThere"/> - name the destination and let the player
  ///     walk; cleared when the place sensor turns true on arrival.</item>
  ///   <item><see cref="Refuse"/> - no transition is possible; state which
  ///     expectation failed and what clears it.</item>
  /// </list>
  /// <see cref="Fire"/> is the "all expectations met" outcome - not a rung.
  /// </summary>
  internal enum Rung
  {
    Fire = 0,
    SelfNavigate = 1,
    PortOnClick = 2,
    WalkThere = 3,
    Refuse = 4,
  }

  /// <summary>
  /// Whether an unmet expectation can clear transiently in a few seconds (for example,
  /// while a prior stage finishes closing UI addons) or represents a persistent blocker.
  /// Declared alongside each expectation so grace logic applies uniformly.
  /// </summary>
  internal enum Persistence
  {
    /// <summary>
    /// Brief transitions that can flip within seconds (an addon mid-swap, a draining
    /// occupancy flag, or transient action busy state). Default class.
    /// </summary>
    Transient,
    /// <summary>
    /// Persistent blockers where waiting changes nothing (wrong city, missing GC
    /// membership, no retainers, item absent from bags); refuse immediately.
    /// </summary>
    Stable,
  }

  /// <summary>The three facets of game state an executor can expect.</summary>
  internal enum Facet
  {
    /// <summary>Un-occupied / no conflicting modal UI open.</summary>
    Occupancy,
    /// <summary>Which addon/agent must be open and ready (sell view, salvage, Expert Delivery).</summary>
    View,
    /// <summary>Where the player must be standing (a bell, the GC counter).</summary>
    Place,
  }

  // Ladder severity == the enum's own value: a less-actionable rung (higher
  // value) wins when several expectations are unmet at once, because the
  // hardest blocker must clear first - you cannot self-navigate while the game
  // has you occupied. Ties break by declaration order, so an executor lists its
  // checks in the order it wants them reported. (See SpineEvaluator.Evaluate.)
}

/// <summary>
/// One precondition an executor DECLARES before it fires: which facet, the
/// state it expects (phrased for a refusal message), and the best rung of the
/// ladder available if that expectation is unmet. Pure data - the reading of
/// whether it currently holds lives in <see cref="FacetReading"/>.
/// </summary>
internal sealed record SpineExpectation(
  Spine.Facet Facet,
  string Expected,
  Spine.Rung IfUnmet,
  Spine.Persistence Class = Spine.Persistence.Transient);

/// <summary>
/// The sensor's answer for one expectation: whether it currently holds, and a
/// short description of the state that IS (used verbatim in the refusal - "but
/// the retainer bell is open"). Built Dalamud-side; consumed here as plain data.
/// </summary>
internal sealed record FacetReading(bool Met, string Current);

/// <summary>
/// The declarative precondition set for a single executor's fire: the action's
/// name (for messages) and its expectations in report order.
/// </summary>
internal sealed record ExpectedState(string Action, IReadOnlyList<SpineExpectation> Expectations)
{
  internal ExpectedState(string action, params SpineExpectation[] expectations)
    : this(action, (IReadOnlyList<SpineExpectation>)expectations) { }
}

/// <summary>
/// The outcome of a pre-fire evaluation: the ladder rung and the message that
/// names the gap (expected vs current). <see cref="CanFire"/> is the one thing
/// most callers check.
/// </summary>
internal sealed record SpineEvaluation(
  Spine.Rung Rung,
  string Message,
  SpineExpectation? Gap,
  bool AllGapsTransient = true)
{
  /// <summary>All expectations met - the executor may proceed.</summary>
  internal bool CanFire => Rung == Spine.Rung.Fire;
}

internal static class SpineEvaluator
{
  /// <summary>
  /// Compares an executor's declared <see cref="ExpectedState"/> against a
  /// current-state <paramref name="readings"/> list (one per expectation, in
  /// declaration order) and returns the ladder outcome.
  ///
  /// All met -> <see cref="Spine.Rung.Fire"/>. Otherwise the unmet expectation
  /// with the least-actionable rung wins (ties break by declaration order), and
  /// the message names the gap: "Can't {action} - expected {X}, but {current}."
  /// </summary>
  internal static SpineEvaluation Evaluate(ExpectedState expected, IReadOnlyList<FacetReading> readings)
  {
    if (readings.Count != expected.Expectations.Count)
      throw new ArgumentException(
        $"Spine reading count ({readings.Count}) does not match expectation count " +
        $"({expected.Expectations.Count}) for '{expected.Action}'.");

    int worstIndex = -1;
    int worstSeverity = -1;
    // Check all unmet expectations: one Stable blocker makes the gap un-waitable
    // immediately even if companion expectations are Transient.
    var allTransient = true;

    for (var i = 0; i < readings.Count; i++)
    {
      if (readings[i].Met) continue;
      if (expected.Expectations[i].Class == Spine.Persistence.Stable) allTransient = false;
      var sev = (int)expected.Expectations[i].IfUnmet;
      if (sev > worstSeverity)
      {
        worstSeverity = sev;
        worstIndex = i;
      }
    }

    if (worstIndex < 0)
      return new SpineEvaluation(Spine.Rung.Fire, $"{expected.Action}: all preconditions met.", null);

    var gap = expected.Expectations[worstIndex];
    var current = readings[worstIndex].Current;
    var message = $"Can't {expected.Action} - expected {gap.Expected}, but {current}.";
    return new SpineEvaluation(gap.IfUnmet, message, gap, allTransient);
  }
}

/// <summary>What a grace window says about an absence it has been watching.</summary>
internal enum GraceVerdict
{
  /// <summary>The expectation holds right now - nothing to wait on.</summary>
  Met,
  /// <summary>Absent, but not for long enough to be believed. Keep watching.</summary>
  Waiting,
  /// <summary>Absent continuously past the grace window. This one is real.</summary>
  Expired,
}

/// <summary>
/// Repeated-check grace timer for transient precondition absences. Addon and
/// occupancy sensors cannot distinguish a brief UI transition (such as a retainer
/// summon or closing the previous stage's UI) from a real blocker on a single read;
/// requiring an absence to hold continuously across a grace window separates them
/// cleanly.
///
/// <para>Pure and clock-injected (linked into Scrooge.Tests).</para>
/// </summary>
internal sealed class TransientGrace
{
  private readonly int _graceMs;
  private long? _firstAbsentAt;

  internal TransientGrace(int graceMs) => _graceMs = graceMs;

  /// <summary>When the current unbroken run of absences began. Null when nothing is absent.</summary>
  internal long? FirstAbsentAt => _firstAbsentAt;

  /// <summary>
  /// One reading, one verdict. A MET reading clears the window outright - that is
  /// what makes a flicker (absent -> present -> absent) start the clock over rather
  /// than accumulate toward a halt, which is exactly the shape a UI swap produces.
  /// </summary>
  internal GraceVerdict Observe(bool met, long nowMs)
  {
    if (met)
    {
      _firstAbsentAt = null;
      return GraceVerdict.Met;
    }

    _firstAbsentAt ??= nowMs;
    return nowMs - _firstAbsentAt.Value >= _graceMs
      ? GraceVerdict.Expired
      : GraceVerdict.Waiting;
  }

  /// <summary>Forget the current absence - the window is reused, not rebuilt.</summary>
  internal void Reset() => _firstAbsentAt = null;
}

/// <summary>
/// WHEN A REFUSAL IS WORTH WAITING OUT - the pure gate over
/// <see cref="TransientGrace"/>. Two questions, in this order: is anybody LOOKING at
/// this refusal right now, and could a few seconds change it?
/// </summary>
internal static class GracePlan
{
  /// <summary>
  /// The grace over a PLACE facet that goes absent while a run is being started, in
  /// milliseconds.
  ///
  /// <para>2.5 seconds: comfortably exceeds a retainer summon UI transition (Talk /
  /// SelectString / sell view, typically well under 1s) while remaining well below
  /// the time it takes a player to walk away from and back to a bell.</para>
  /// </summary>
  internal const int PlaceGraceMs = 2500;

  /// <summary>
  /// The grace a stage the FLOW fired gets before its refusal is believed, in
  /// milliseconds.
  ///
  /// <para>5 seconds: accommodates full teardown of a preceding stage (closing windows,
  /// clearing occupancy, resetting action readiness) when the flow advances on completion
  /// before UI cleanup finishes, while staying fast enough to report real blockers
  /// promptly. Stable-class gaps bypass the grace window entirely.</para>
  /// </summary>
  internal const int AutoFireGraceMs = 5000;

  /// <summary>
  /// Should this refusal be WAITED OUT rather than said out loud?
  ///
  /// <para>Only when nobody just pressed a button (<paramref name="playerPressed"/>),
  /// and every unmet expectation is transient-class. A human who pressed a button a
  /// frame ago is owed an answer NOW, right or wrong; a round advancing between its
  /// own stages is owed patience, because it is the round's own teardown that made the
  /// reading false.</para>
  /// </summary>
  internal static bool ShouldWaitOut(SpineEvaluation eval, bool playerPressed)
    => !eval.CanFire && !playerPressed && eval.AllGapsTransient;

  /// <summary>
  /// Whether a surfaced refusal should be reported to the round flow.
  ///
  /// <para>Auto-fired stage refusals reach here only after transient grace expires,
  /// so reporting them halts the round on genuine blockers without flapping on UI
  /// transitions. Player-pressed refusals report directly in chat and do not halt
  /// the round (also guarded by <c>FlowPlan.Reaction</c>).</para>
  /// </summary>
  internal static bool ShouldReport(bool playerPressed) => !playerPressed;
}
