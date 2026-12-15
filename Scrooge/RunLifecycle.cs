using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// The value a run accrues, for the progress readout and completion summary:
/// gil for pinch and Hawk listings, seals for a GC turn-in run.
/// </summary>
internal enum RunValueUnit { None, Gil, Seals }

/// <summary>
/// Where a run is in its life. <see cref="Running"/> is the only live state; the
/// three terminal outcomes are kept distinct so cleanup and the summary can name
/// what actually happened (finished its work / player cancelled / watchdog tripped).
/// </summary>
internal enum RunState { Idle, Running, Complete, Cancelled, Stalled }

/// <summary>An immutable snapshot of a run for the completion summary line.</summary>
internal readonly record struct RunSummary(
  RunState Outcome, int Done, int Total, long Value, RunValueUnit Unit, TimeSpan Duration);

/// <summary>
/// Pure run-host lifecycle core (no game reads, no storage, no statics; linked into
/// Scrooge.Tests). Owns state transitions, progress/value accounting, self-calibrating
/// ETA, and stall detection so game orchestrators stay thin adapters.
///
/// Fails closed on every rule: transitions out of terminal states are refused, stall
/// detection only transitions <see cref="RunState.Running"/> to <see cref="RunState.Stalled"/>,
/// and all three terminal outcomes (<see cref="RunState.Complete"/>,
/// <see cref="RunState.Cancelled"/>, <see cref="RunState.Stalled"/>) give adapters a single
/// terminal contract for teardown. Restarting calls <see cref="Start"/> with fresh state;
/// adapters guard re-entry via <see cref="IsRunning"/>.
/// </summary>
internal sealed class RunLifecycle
{
  private readonly TimeSpan _stallBound;
  private DateTime _startedAt;
  private DateTime _lastProgressAt;
  private DateTime _lastItemAt; // last doneDelta>0 beat - the ETA's countdown anchor
  private DateTime _endedAt;
  private double _seededMsPerItem; // 0 = self-calibrate only (no pre-run estimate)

  /// <summary>Current lifecycle state. Starts <see cref="RunState.Idle"/>.</summary>
  internal RunState State { get; private set; } = RunState.Idle;

  /// <summary>Items finished so far (success or per-item skip - a processed unit).</summary>
  internal int Done { get; private set; }

  /// <summary>Total units the run expects to process, as declared at start confirm.</summary>
  internal int Total { get; private set; }

  /// <summary>Value accrued so far, in <see cref="Unit"/> (gil or seals).</summary>
  internal long Value { get; private set; }

  /// <summary>What <see cref="Value"/> is denominated in.</summary>
  internal RunValueUnit Unit { get; private set; }

  /// <summary>What the run says it will do, for the start-confirm line.</summary>
  internal string Description { get; private set; } = "";

  /// <summary>
  /// The stall bound is how long a live run may go without recording progress
  /// before the watchdog surfaces it. Default 30s (a generous multiple of the
  /// executors' 10s per-task TaskManager timeout), overridable per adapter.
  /// </summary>
  internal RunLifecycle(TimeSpan? stallBound = null)
    => _stallBound = stallBound ?? TimeSpan.FromSeconds(30);

  internal bool IsRunning => State == RunState.Running;

  internal bool IsTerminal
    => State is RunState.Complete or RunState.Cancelled or RunState.Stalled;

  /// <summary>Units still expected. Never negative (over-count clamps to 0).</summary>
  internal int Remaining => Math.Max(0, Total - Done);

  /// <summary>
  /// Begin (or restart) a run. Resets all accounting. <paramref name="total"/> is
  /// clamped non-negative; <paramref name="seededMsPerItem"/> is an optional pre-run
  /// per-item estimate (pinch's persisted AvgMsPerItem style) used for the ETA only
  /// until the first item is observed, after which the ETA self-calibrates on the
  /// run's own pace.
  /// </summary>
  internal void Start(int total, RunValueUnit unit, DateTime now,
    string description = "", double seededMsPerItem = 0)
  {
    _startedAt = now;
    _lastProgressAt = now;
    _lastItemAt = now;
    _endedAt = now;
    _seededMsPerItem = seededMsPerItem > 0 ? seededMsPerItem : 0;
    Total = Math.Max(0, total);
    Unit = unit;
    Done = 0;
    Value = 0;
    Description = description;
    State = RunState.Running;
  }

  /// <summary>
  /// Set (or revise) the expected total. Idle starts a fresh run with that total -
  /// the shape RunData's object-initializer and SetTotalItems callers need - and a
  /// live run adjusts Total in place WITHOUT resetting elapsed/progress (pinch calls
  /// SetTotalItems with a refined count after the pre-scan). Terminal states refuse
  /// (fail closed), same as every other mutation.
  /// </summary>
  internal bool SetTotal(int total, RunValueUnit unit, DateTime now, double seededMsPerItem = 0)
  {
    if (IsTerminal) return false;
    if (State == RunState.Idle)
    {
      Start(total, unit, now, seededMsPerItem: seededMsPerItem);
      return true;
    }
    Total = Math.Max(0, total);
    if (seededMsPerItem > 0 && _seededMsPerItem <= 0) _seededMsPerItem = seededMsPerItem;
    return true;
  }

  /// <summary>
  /// Ensure the run is live: Idle starts a zero-total run (the desynth path records
  /// beats without ever declaring a total). Running is a no-op true; terminal refuses.
  /// </summary>
  internal bool EnsureRunning(RunValueUnit unit, DateTime now)
  {
    if (State == RunState.Running) return true;
    if (IsTerminal) return false;
    Start(0, unit, now);
    return true;
  }

  /// <summary>
  /// Record one beat of progress: <paramref name="doneDelta"/> more items finished
  /// and <paramref name="valueDelta"/> more value earned (either may be 0 - a value
  /// beat with no item, or a skip that advances done without value). Resets the stall
  /// watchdog. Returns false and does nothing if the run is not live (a queued
  /// follow-up firing after a terminal transition no-ops here, same as the shipped
  /// IsRunning guards).
  /// </summary>
  internal bool RecordProgress(int doneDelta, long valueDelta, DateTime now)
  {
    if (State != RunState.Running) return false;
    if (doneDelta > 0)
    {
      Done += doneDelta;
      _lastItemAt = now; // countdown anchor: only ITEM beats recalibrate the ETA
    }
    Value += valueDelta;
    _lastProgressAt = now;
    return true;
  }

  /// <summary>The run finished its work. No-op (false) unless live.</summary>
  internal bool Complete(DateTime now) => Finish(RunState.Complete, now);

  /// <summary>The player cancelled, or the plugin is disposing. No-op (false) unless live.</summary>
  internal bool Cancel(DateTime now) => Finish(RunState.Cancelled, now);

  private bool Finish(RunState outcome, DateTime now)
  {
    if (State != RunState.Running) return false; // fail closed: no exit from terminal
    State = outcome;
    _endedAt = now;
    return true;
  }

  /// <summary>
  /// Force the run into the <see cref="RunState.Stalled"/> terminal from an adapter's
  /// OWN precise stall signal - e.g. the GC idle-task-manager wedge, where a LegacyTaskManager
  /// timeout has silently cleared the queue and IsRunning-with-an-idle-manager can only
  /// mean an abort - independent of the time bound. No-op (false) unless live.
  /// </summary>
  internal bool Stall(DateTime now)
  {
    if (State != RunState.Running) return false;
    State = RunState.Stalled;
    _endedAt = now;
    return true;
  }

  /// <summary>
  /// The time-based stall watchdog. If the run is live and no progress has landed
  /// within the stall bound, stall it and return true (the adapter then runs its
  /// fail-closed teardown). Returns false while progress is still fresh, and on any
  /// terminal state - it never resurrects or re-fires.
  /// </summary>
  internal bool CheckStall(DateTime now)
  {
    if (State != RunState.Running) return false;
    if (now - _lastProgressAt < _stallBound) return false;
    return Stall(now);
  }

  /// <summary>Elapsed run time, frozen at the terminal moment once the run ends.</summary>
  internal TimeSpan Elapsed(DateTime now) => (IsTerminal ? _endedAt : now) - _startedAt;

  /// <summary>
  /// Self-calibrating countdown ETA for remaining items, or null when no basis exists
  /// yet (nothing left, or zero items done without a seeded estimate).
  ///
  /// <para>Pace freezes at item-completion boundaries (<c>elapsed-at-last-item / done</c>)
  /// rather than dividing live elapsed time per frame, preventing slow items from
  /// inflating remaining time across future items; between completions, the countdown
  /// ticks down smoothly on wall clock (floored at zero).</para>
  /// </summary>
  internal TimeSpan? Eta(DateTime now)
  {
    if (State != RunState.Running) return null;
    var remaining = Remaining;
    if (remaining <= 0) return null;

    double msPerItem;
    if (Done > 0)
      msPerItem = (_lastItemAt - _startedAt).TotalMilliseconds / Done; // pace frozen at the last completion
    else if (_seededMsPerItem > 0)
      msPerItem = _seededMsPerItem; // pre-run estimate, until the first item lands
    else
      return null; // no basis yet - "gathering data"

    var spentOnCurrent = (now - _lastItemAt).TotalMilliseconds;
    var etaMs = Math.Max(0, (msPerItem * remaining) - spentOnCurrent);
    return TimeSpan.FromMilliseconds(etaMs);
  }

  /// <summary>A snapshot for the completion summary (outcome, counts, value, duration).</summary>
  internal RunSummary Summary(DateTime now)
    => new(State, Done, Total, Value, Unit, Elapsed(now));

  // ===========================================================================
  // Hawk completion boundary - inventory-scope stale-flag closure gate
  // ===========================================================================

  /// <summary>
  /// Returns observed item IDs only when a Hawk run enumerated the full inventory
  /// container, allowing inventory-scope <c>lane_held</c> flags to close as gone.
  /// Partial exits (such as <see cref="BellEnding.FleetFull"/>), cancellations,
  /// stalls, or incomplete scans return null so flags fail toward staying open.
  /// </summary>
  internal static IReadOnlySet<uint>? HawkRoundInputs(
    bool fullyObserved, IReadOnlySet<uint> observedItemIds)
    => fullyObserved ? observedItemIds : null;
}
