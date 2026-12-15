using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using Scrooge.Windows;
using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Single host coordinating all retainer-bell executors (Pinch, Hawk, Recon, and the
/// vendor rider) over one shared <see cref="TaskManager"/>, one
/// <see cref="ItemPricingPipeline"/>, one jitter function, and shared Talk-dialog listeners.
///
/// <para>Delegates entry points to each executor and owns <see cref="AbortEverything"/> so
/// draw-path exception recovery tears down all bell runs together while <see cref="AutoPinchOverlayWindow"/>
/// hosts the overlay UI.</para>
/// </summary>
internal sealed class PinchHost : IDisposable
{
  private readonly TaskManager _taskManager;
  private readonly Random _random = new();

  private readonly ItemPricingPipeline _pricing;
  private readonly VendorRiderExecutor _rider;
  private readonly PinchRunExecutor _pinch;
  private readonly HawkRunOrchestrator _hawkOrchestrator;

  /// <summary>
  /// Recon executor sharing the host task manager, pricing pipeline, jitter, and Talk
  /// listeners so busy gating stays unified across all bell stages.
  /// </summary>
  private readonly ReconRunOrchestrator _reconOrchestrator;

  /// <summary>The pricing pipeline, for the standing orchestrator's chained reprices.</summary>
  internal ItemPricingPipeline Pricing => _pricing;

  /// <summary>The pinch executor, for the overlay's two buttons.</summary>
  internal PinchRunExecutor Pinch => _pinch;

  internal PinchHost()
  {
    _taskManager = new TaskManager
    {
      TimeLimitMS = 10000,   // per-task timeout (individual steps, not the whole run)
      AbortOnTimeout = true
    };
    _pricing = new ItemPricingPipeline(_taskManager, ApplyJitter);
    _rider = new VendorRiderExecutor(_taskManager);
    _pinch = new PinchRunExecutor(_taskManager, _pricing, _rider, ApplyJitter);
    // BoardReadLadder handles its own market-board wait jitter internally.
    _hawkOrchestrator = new HawkRunOrchestrator(
      _taskManager, _pricing);
    _reconOrchestrator = new ReconRunOrchestrator(
      _taskManager, _pricing, ApplyJitter);

  }

  public void Dispose()
  {
    _pinch.Dispose();
    // Dispose all active bell orchestrators and pipeline hooks so live listeners
    // and run lifecycles never outlive plugin unload.
    _hawkOrchestrator.Dispose();
    _reconOrchestrator.Dispose();
    _pricing.Dispose();
  }

  /// <summary>
  /// Tears down every active bell run for draw-path exception recovery.
  ///
  /// <para>Captures <c>Plugin.CurrentRun</c> before individual orchestrator aborts clear it,
  /// then aborts Hawk and Recon and reports a Pinch death only when the live run is a
  /// non-standing Pinch run (standing runs are torn down by <c>StandingOrchestrator</c>).</para>
  /// </summary>
  internal void AbortEverything(string reason)
  {
    _taskManager.Abort();
    var live = Plugin.CurrentRun;
    RunCoordinator.Cancel(live);
    _hawkOrchestrator.Abort();
    _reconOrchestrator.Abort(reason);
    if (live is { Mode: RunMode.Pinch, IsStandingRun: false })
      RunFlow.ReportDied(RunKind.Pinch, reason, live);
    _pinch.RemoveTalkAddonListeners();
    _rider.Cleanup();
  }

  /// <summary>Whether the pinch task chain is mid-flight (round deck's busy gate).</summary>
  internal bool PinchBusy => _pinch.Busy;

  /// <summary>Whether a Hawk run is mid-flight (round deck's busy gate).</summary>
  internal bool HawkRunning => _hawkOrchestrator.IsRunning;

  /// <summary>Whether a recon run is mid-flight (round deck's busy gate).</summary>
  internal bool ReconRunning => _reconOrchestrator.IsRunning;

  /// <summary>The live recon run, for the standard progress readout.</summary>
  internal RunLifecycle ReconRun => _reconOrchestrator.Run;

  /// <inheritdoc cref="PinchRunExecutor.CancelPinchRun"/>
  internal void CancelPinchRun(string reason) => _pinch.CancelPinchRun(reason);

  /// <summary>
  /// Cancels a live Recon run including its queued tasks on the shared task manager.
  /// Used by external callers (such as Round abandon), unlike <see cref="AbortReconRun"/>
  /// which is called from inside an active pipeline task.
  /// </summary>
  internal void CancelReconRun(string reason)
  {
    _taskManager.Abort();
    _reconOrchestrator.Abort(reason);
  }

  /// <summary>Cancels a live Hawk run including its queued tasks on the shared task manager.</summary>
  internal void CancelHawkRun()
  {
    _taskManager.Abort();
    _hawkOrchestrator.Abort();
  }

  /// <summary>
  /// Round-deck entry to "pinch all retainers". Self-guarding: a no-op unless
  /// the RetainerList addon is open and ready and no task chain is busy - the
  /// same preconditions the overlay button enforces by only existing there.
  /// </summary>
  internal void StartPinchAllRetainers() => _pinch.PinchAllRetainers();

  internal void NavigateAndStartHawkRun(List<ListableItem> items)
    => _hawkOrchestrator.NavigateAndStartHawkRun(items);

  /// <summary>
  /// Round-deck entry to the Recon stage. Composes the work set at dispatch from a fresh
  /// bag scan and decision-cache read because cache freshness is time-dependent.
  ///
  /// <para>When <paramref name="bypassFreshness"/> is true, inspects all listable items
  /// regardless of cache freshness using the same Recon lifecycle and completion path.</para>
  /// </summary>
  internal void StartReconRun(bool bypassFreshness = false)
    => _reconOrchestrator.NavigateAndStartReconRun(
      ReconRunOrchestrator.ComposeWorkSet(bypassFreshness));

  /// <summary>Recon's stall watchdog, asked once per framework tick.</summary>
  internal void ReconTick() => _reconOrchestrator.Tick();

  /// <summary>
  /// Aborts a live Recon run from inside the pricing pipeline's exception handler when
  /// a panel force-cancel makes continuing unsafe.
  /// </summary>
  internal void AbortReconRun(string reason) => _reconOrchestrator.Abort(reason);

  /// <summary>
  /// REACHES FOR THE BELL - one humanized click on the Summoning Bell the player is
  /// standing at, so the round's bell stages no longer stop one act short of the work
  /// they were pressed for (see <see cref="BellReach"/> for whose decision this is;
  /// this method only carries it out). Rides the shared task manager so the beat
  /// before the click is the same jittered pause every other click in the plugin
  /// gets - a reach that snapped instantly would be the one act in the whole plugin
  /// that did not look like a person.
  ///
  /// <para>Returns false when the wheel is taken or no bell is in range; the caller
  /// treats that as "no reach happened" and does not burn its cooldown on it.</para>
  /// </summary>
  internal bool ReachForBell()
  {
    if (_taskManager.IsBusy) return false;
    if (GameSafe.NearestReachableSummoningBell() is null) return false;

    _taskManager.DelayNext(ApplyJitter(BellReach.ReachDelayMs));
    _taskManager.Enqueue(() =>
    {
      // Re-read at click time rather than closing over the object: a task manager
      // beat is several frames, and an object handle from before a zone change is a
      // pointer into a world that no longer exists.
      if (GameSafe.NearestReachableSummoningBell() is { } bell)
        LiveActor.InteractWith(bell.Object);
    }, "ReachForBell");
    return true;
  }

  /// <summary>
  /// Clears the cached price lookup table. Called when price floor settings
  /// change so that affected items are re-queried from the market board.
  /// </summary>
  internal void ClearCachedPrices() => _pricing.ClearCachedPrices();

  /// <summary>
  /// The per-action humanizer every click at this bell shares. Off by default
  /// (<c>Configuration.EnableJitter</c>); the 1000ms floor keeps a hostile jitter
  /// setting from producing an inhumanly fast click.
  /// </summary>
  private int ApplyJitter(int baseMS)
  {
    // Check if jitter is enabled
    if (!Plugin.Configuration.EnableJitter)
      return baseMS;

    var jitterMS = Plugin.Configuration.JitterMS;

    // Guard against weird
    if (jitterMS <= 0)
      return baseMS;

    // Calculate offset
    var offset = (int)(((_random.NextDouble() * 2.0) - 1.0) * jitterMS);

    return Math.Max(1000, baseMS + offset);
  }
}
