using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using System;

namespace Scrooge;

/// <summary>
/// Watches a framework-thread task queue for silent drops (<c>TimeLimitMS</c> clearing the queue
/// without notifying the executor). Because an active run always enqueues its next step before
/// finishing the current one, <c>isLive() &amp;&amp; !isBusy()</c> detects a wedged queue so the
/// executor can clear its busy state and report failure instead of stalling a round.
/// </summary>
internal sealed class QueueWedgeWatchdog
{
  private readonly Func<bool> _isLive;
  private readonly Func<bool> _isBusy;
  private readonly Action _onWedged;

  /// <summary>
  /// Guards against duplicate framework subscriptions and makes <see cref="Disarm"/>
  /// idempotent, including re-entrant calls from inside <see cref="_onWedged"/>.
  /// </summary>
  private bool _armed;

  /// <param name="isLive">Is the run this watchdog guards still in progress?</param>
  /// <param name="isBusy">Is the task queue behind that run still working?</param>
  /// <param name="onWedged">
  /// The site's own teardown, verbatim - it names the death in its own words, because
  /// a stalled melt, a stalled coffer rider and a stalled pinch owe the player
  /// different sentences. Called at most once per arming, with the watchdog already
  /// disarmed.
  /// </param>
  internal QueueWedgeWatchdog(Func<bool> isLive, Func<bool> isBusy, Action onWedged)
  {
    _isLive = isLive;
    _isBusy = isBusy;
    _onWedged = onWedged;
  }

  /// <summary>Subscribes for the run just enqueued. Arming an armed watchdog is a no-op.</summary>
  internal void Arm()
  {
    if (_armed) return;
    _armed = true;
    Svc.Framework.Update += Tick;
  }

  /// <summary>
  /// Unsubscribes. Idempotent, and safe from inside the teardown: the tick disarms
  /// BEFORE it fires <c>onWedged</c>, so a teardown that also disarms (the shared
  /// exit paths of the coffer rider and the GC turn-in both do) lands on a no-op.
  /// </summary>
  internal void Disarm()
  {
    if (!_armed) return;
    _armed = false;
    Svc.Framework.Update -= Tick;
  }

  private void Tick(IFramework _)
  {
    // The run ended through one of its own doors - nothing left to watch. Retiring
    // here is what lets a site arm at run start and never think about the happy path.
    if (!_isLive())
    {
      Disarm();
      return;
    }
    if (_isBusy()) return;

    // Disarm first: the teardown below can re-enter this class (every one of them
    // disarms somewhere), and a wedge must fire exactly once.
    Disarm();
    _onWedged();
  }
}
