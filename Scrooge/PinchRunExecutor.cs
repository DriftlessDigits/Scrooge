using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// THE PINCH RUN: the board pass that walks every enabled retainer's sell list and
/// re-asks the market what each listing should cost. Two doors into the same chain -
/// the whole bell roster (<see cref="PinchAllRetainers"/>) and one open sell list
/// (<see cref="PinchAllRetainerItems"/>) - and one per-item ladder underneath both.
///
/// <para>An executor of the same shape as every other one in this plugin: its own
/// spine gate, its own queue-wedge watchdog, its own listener registrations, and one
/// cancel door that tears all of it down. It borrows the host's task manager, which
/// is what makes "another run is already working" true across the pinch, the bell and
/// recon without a second busy flag - and it borrows the vendor rider, which drains
/// its rows inside this run's retainer visits rather than as an errand of its own.</para>
/// </summary>
internal sealed class PinchRunExecutor : IDisposable
{
  /// <summary>
  /// The pinch's declared expected state (spine): the bell roster (RetainerList)
  /// must be open. Unmet is a WalkThere gap - the round deck is what names the
  /// walk. The bell-roster pinch keeps its historical SILENT no-op when it is
  /// not at the roster (this routes the same check through the one evaluator and
  /// gives the executor a declared contract; it does not add a chat line).
  /// </summary>
  internal static readonly ExpectedState PinchExpected = new("pinch",
    new SpineExpectation(Spine.Facet.Place, "to be at a retainer bell", Spine.Rung.WalkThere));

  private static List<FacetReading> ReadPinchState() => new()
  {
    SpineSensors.AddonReady("RetainerList", "you're not at a retainer bell"),
  };

  private readonly TaskManager _taskManager;
  private readonly ItemPricingPipeline _pricing;
  private readonly VendorRiderExecutor _rider;
  private readonly Func<int, int> _applyJitter;

  /// <summary>
  /// Stall watchdog for plain Pinch runs. <see cref="TaskManager"/> clears its queue on
  /// <c>TimeLimitMS</c> without notifying callers, and plain Pinch has no separate running
  /// flag beyond <c>Plugin.CurrentRun</c>; finding an active non-standing Pinch run while
  /// <c>_taskManager.IsBusy</c> is false indicates the queue timed out and invokes
  /// <see cref="OnPinchWedged"/>. Standing runs are monitored by their own orchestrator.
  /// </summary>
  private readonly QueueWedgeWatchdog _wedge;

  internal PinchRunExecutor(TaskManager taskManager, ItemPricingPipeline pricing,
    VendorRiderExecutor rider, Func<int, int> applyJitter)
  {
    _taskManager = taskManager;
    _pricing = pricing;
    _rider = rider;
    _applyJitter = applyJitter;
    _wedge = new QueueWedgeWatchdog(
      isLive: () => Plugin.CurrentRun is { Mode: RunMode.Pinch, IsStandingRun: false },
      isBusy: () => _taskManager.IsBusy,
      onWedged: OnPinchWedged);

    // Scope PostSetup listener specifically to RetainerSell so unrelated addon loads
    // never trigger hotkey pricing attempts.
    LiveActor.WatchSellPanel(RetainerSellPostSetup);
  }

  public void Dispose()
  {
    _wedge.Disarm();
    LiveActor.StopWatchingSellPanel(RetainerSellPostSetup);
  }

  /// <summary>Whether the pinch task chain is mid-flight (round deck's busy gate).</summary>
  internal bool Busy => _taskManager.IsBusy;

  /// <summary>
  /// Handles Pinch refusal for both immediate gate failure and grace-window expiry.
  /// Reports to chat and <see cref="RunFlow"/> inside an active Round so the Round halts
  /// cleanly; outside a Round (<see cref="GracePlan.ShouldReport"/> is false), remains a
  /// silent no-op on manual overlay presses.
  /// </summary>
  private static void RefusePinch(SpineEvaluation eval, bool playerPressed)
  {
    if (!GracePlan.ShouldReport(playerPressed)) return;
    Svc.Chat.PrintError($"[Scrooge] {eval.Message}");
    // No run behind this one - the pinch never started. RunFacts.None is the truth,
    // not a gap: nothing was processed.
    RunFlow.ReportDied(RunKind.Pinch, eval.Message, run: null);
  }

  /// <summary>
  /// Entry point for "pinch all retainers": iterates every enabled retainer,
  /// opens their sell list, and queues price adjustments for all their items.
  /// Registers Talk dialog listeners to auto-dismiss retainer greeting dialogs.
  /// </summary>
  internal unsafe void PinchAllRetainers()
  {
    if (_taskManager.IsBusy)
      return;

    // Spine gate: the pinch expects the bell roster. Routed through the one
    // evaluator so the contract is declared and honest; the body's addon fetch
    // below is now just the pointer read (the same condition the spine checked).
    // Read ONCE, up top: the same fact decides whether the refusal waits and whether
    // it reports (see GracePlan).
    var playerPressed = !Plugin.Accountant.RoundActive;

    var eval = SpineEvaluator.Evaluate(PinchExpected, ReadPinchState());
    if (!eval.CanFire)
    {
      // Inside a Round, wait through AutoFireGraceMs for AutoRetainer/UI summon settle;
      // manual overlay clicks outside a Round fail silently.
      if (GracePlan.ShouldWaitOut(eval, playerPressed)
          && SpineGrace.Hold("the retainer roster", GracePlan.AutoFireGraceMs,
               met: () => SpineEvaluator.Evaluate(PinchExpected, ReadPinchState()).CanFire,
               onReturned: PinchAllRetainers,
               onExpired: () => RefusePinch(eval, playerPressed)))
        return;

      RefusePinch(eval, playerPressed);
      return;
    }

    if (LiveGame.TryGetReadyWindow("RetainerList", out var addon))
    {
      // Auto-dismiss the "Talk" dialog that appears when opening each retainer
      LiveActor.SkipChatter(LiveActor.PinchHostQueue, () => _taskManager.IsBusy);

      // we cache the number of retainers because AddonMaster will be disposed once the RetainerList addon is closed.
      var retainers = LiveGame.RetainerListEntries(addon);
      var num = retainers.Length;

      // Check if all are disabled (sentinel present)
      bool allDisabled = Plugin.Configuration.AreAllRetainersDisabled();

      // All retainers disabled: notify chat, and inside a Round report failure to RunFlow
      // so the in-flight stage never hangs waiting for a completion.
      if (allDisabled)
      {
        Communicator.PrintAllRetainersDisabled();
        if (GracePlan.ShouldReport(playerPressed))
          RunFlow.ReportDied(RunKind.Pinch, "every retainer is disabled in the pinch settings", run: null);
        return;
      }

      _pricing.ClearState();
      RunCoordinator.Begin(new RunData { Mode = RunMode.Pinch });
      GilTracker.StartRun();

      // Snapshot unanimous Pull & Vendor rider rows grouped by retainer so each
      // retainer visit drains its own vendor items inline.
      _rider.Snapshot();

      // Pre-calculate total items from RetainerList addon AtkValues
      // Layout: base offset 3, 10 values per retainer, offset 6 = "Selling X items" text
      // See: RetainerList Addon - AtkValue Map.md
      int preRunTotal = 0;
      // Count free sell slots across the whole fleet (including disabled retainers)
      // because Hawk listing can use any retainer with open slots.
      int fleetFree = 0;
      for (int i = 0; i < num; i++)
      {
        var retainerName = retainers[i].Name;
        var selling = LiveGame.GetRetainerListingCount(addon, i);
        fleetFree += 20 - selling;
        if (!Plugin.Configuration.IsRetainerEnabled(retainerName))
          continue;

        preRunTotal += selling;
      }
      Plugin.RunLog.SetTotalItems(preRunTotal);
      FleetCapacity.Observe(fleetFree, Plugin.Clock.UnixSeconds());

      for (int i = 0; i < num; i++)
      {
        var retainerName = retainers[i].Name;

        // Skip retainers that are excluded in configuration
        if (!Plugin.Configuration.IsRetainerEnabled(retainerName))
        {
          Svc.Log.Debug($"Skipping retainer '{retainerName}' (excluded by user configuration)");
          continue;
        }
        EnqueueSingleRetainer(i, retainerName);
      }

      _taskManager.Enqueue(RemoveTalkAddonListeners);
      _taskManager.Enqueue(() => { _rider.Cleanup(); return true; }, "RiderCleanup");
      _taskManager.Enqueue(() => {
        var pinched = Plugin.CurrentRun;
        RunCoordinator.Complete(pinched);
        Plugin.CurrentRun = null;
        GilTracker.FinalizeRun();
        // Taskbar flash is owned by the completion handler (flashes standalone runs, quiet on chained Rounds).
        // End-to-end sell-list reads resync Ledger headers, listings, and standing state.
        RunFlow.ReportDone(RunKind.Pinch, pinched);
        return true;
      }, "EndRunLog");

      _wedge.Arm();
    }
  }

  /// <summary>
  /// Queues the full sequence for one retainer: click retainer → open sell list →
  /// process all items → close sell list → close retainer.
  /// </summary>
  /// <param name="index">Retainer index in the RetainerList addon (0-based).</param>
  /// <param name="retainerName">The retainer's name - the key its vendor riders were grouped under.</param>
  private void EnqueueSingleRetainer(int index, string retainerName)
  {
    _taskManager.Enqueue(() => GameNavigation.ClickRetainer(index), $"ClickRetainer{index}");
    _taskManager.DelayNext(Pacing.Click());
    _taskManager.Enqueue(LiveActor.ClickSellItems, $"ClickSellItems{index}");
    _taskManager.DelayNext(Pacing.Panel());

    // Gil tracking: set retainer context and snapshot all listings from the sell list
    _taskManager.Enqueue(() => {
      var name = Plugin.Game.ActiveRetainerName();
      if (name == null)
      {
        Svc.Log.Warning("[GilTrack] Couldn't read active retainer — skipping listing snapshot");
        return true;
      }
      GilTracker.SetRetainer(name);
      GilTracker.SnapshotListings();
      return true;
    }, $"SnapshotListings{index}");

    _taskManager.Enqueue(() => EnqueueAllRetainerItems(InsertSingleItem, true), $"EnqueueAllRetainerItems{index}");
    _taskManager.DelayNext(Pacing.Panel());

    // Dispatch this retainer's Pull & Vendor rider items while the sell list is open,
    // inserting its tasks immediately ahead of closing the sell list.
    _taskManager.Enqueue(() => { _rider.Dispatch(retainerName); return true; }, $"RiderDispatch{index}");

    _taskManager.Enqueue(LiveActor.CloseRetainerSellList, $"CloseRetainerSellList{index}");
    _taskManager.DelayNext(Pacing.Click());

    // Gil tracking: view sale history to capture sales via hook
    _taskManager.Enqueue(LiveActor.ClickSaleHistory, $"ClickSaleHistory{index}");
    _taskManager.DelayNext(Pacing.Settle(1500)); // wait for server response + hook to fire
    _taskManager.Enqueue(LiveActor.CloseSaleHistory, $"CloseSaleHistory{index}");
    _taskManager.DelayNext(Pacing.Click());

    _taskManager.Enqueue(LiveActor.CloseRetainer, $"CloseRetainer{index}");
    _taskManager.DelayNext(Pacing.Click());
  }

  /// <summary>
  /// Entry point for "pinch the retainer whose sell list is already open" - the
  /// overlay button on RetainerSellList, and the post-pinch hotkey's sibling.
  /// </summary>
  internal void PinchAllRetainerItems()
  {
    if (_taskManager.IsBusy)
      return;

    Plugin.Accountant.EnsureRoundRestored();
    if (Plugin.CurrentRun != null || Plugin.Accountant.RoundLive)
    {
      Svc.Chat.PrintError("[Scrooge] A Round or run is already active - finish or cancel it first.");
      return;
    }

    // Read before mutating any run state - fail closed if the retainer
    // can't be resolved (avoids a half-started run).
    var retainerName = Plugin.Game.ActiveRetainerName();
    if (retainerName == null)
    {
      Svc.Chat.PrintError("[Scrooge] Couldn't read the active retainer — try reopening the sell list.");
      return;
    }

    _pricing.ClearState();
    RunCoordinator.Begin(new RunData { Mode = RunMode.Pinch });

    // Get total items from the sell list
    if (LiveGame.RetainerSellListLength() is int totalItems)
      Plugin.RunLog.SetTotalItems(totalItems);

    // Set retainer name for log grouping (ClickRetainer doesn't fire for single-retainer runs)
    Plugin.RunLog.SetCurrentRetainer(retainerName);

    // Gil tracking: start run, set retainer, snapshot
    GilTracker.StartRun(retainerName);
    GilTracker.SetRetainer(retainerName);
    _taskManager.Enqueue(() => { GilTracker.SnapshotListings(); return true; }, "SnapshotListings");

    EnqueueAllRetainerItems(EnqueueSingleItem, false);

    // Gil tracking: close sell list → view sale history → reopen sell list
    _taskManager.Enqueue(LiveActor.CloseRetainerSellList, "GilTrack_CloseSellList");
    _taskManager.DelayNext(Pacing.Click());
    _taskManager.Enqueue(LiveActor.ClickSaleHistory, "GilTrack_ClickSaleHistory");
    _taskManager.DelayNext(Pacing.Settle(1500));
    _taskManager.Enqueue(LiveActor.CloseSaleHistory, "GilTrack_CloseSaleHistory");
    _taskManager.DelayNext(Pacing.Click());
    _taskManager.Enqueue(LiveActor.ClickSellItems, "GilTrack_ReopenSellList");
    _taskManager.DelayNext(Pacing.Click());

    _taskManager.Enqueue(() => {
      var pinched = Plugin.CurrentRun;
      RunCoordinator.Complete(pinched);
      Plugin.CurrentRun = null;
      GilTracker.FinalizeRun();
      // Taskbar flash is owned by the completion handler.
      RunFlow.ReportDone(RunKind.Pinch, pinched);
      return true;
    }, "EndRunLog");

    _wedge.Arm();
  }

  /// <summary>The pinch's teardown when its queue dies under it - see <see cref="_wedge"/>.</summary>
  private void OnPinchWedged()
  {
    Svc.Chat.PrintError(
      "[Scrooge] Pinch stopped early - a step timed out and its queue died. Run closed; items already pinched kept their new prices.");
    RemoveTalkAddonListeners();
    _rider.Cleanup();
    var died = Plugin.CurrentRun;
    RunCoordinator.Cancel(died);
    Plugin.CurrentRun = null;
    RunFlow.ReportDied(RunKind.Pinch, "a step timed out and the task queue died", died);
  }

  /// <summary>
  /// Cancels an active Pinch run: aborts the shared task queue, removes listeners and
  /// rider state, clears <c>Plugin.CurrentRun</c>, and reports cancellation with the facts
  /// accumulated so far. Shared by overlay cancel and Round abandon.
  /// </summary>
  internal void CancelPinchRun(string reason)
  {
    _taskManager.Abort();
    RemoveTalkAddonListeners();
    _rider.Cleanup();
    var cancelled = Plugin.CurrentRun;
    RunCoordinator.Cancel(cancelled);
    Plugin.CurrentRun = null;
    RunFlow.ReportDied(RunKind.Pinch, reason, cancelled);
  }

  /// <summary>Iterates all items in the current retainer's sell list and queues them for processing.</summary>
  /// <param name="enqueueFunc">Function to queue each item (EnqueueSingleItem or InsertSingleItem).</param>
  /// <param name="reverseOrder">If true, process items bottom-to-top (needed for Insert-based queuing).</param>
  private bool? EnqueueAllRetainerItems(Action<int> enqueueFunc, bool reverseOrder)
  {
    if (LiveGame.RetainerSellListLength() is int num)
    {
      if (reverseOrder)
      {
        for (int i = num - 1; i >= 0; i--)
        {
          enqueueFunc(i);
        }
      }
      else
      {
        for (int i = 0; i < num; i++)
        {
          enqueueFunc(i);
        }
      }
      return true;
    }
    else
      return false;
  }

  /// <summary>Queues the price adjustment steps for a single item (forward order).</summary>
  /// <param name="index">Item index in the RetainerSellList addon (0-based).</param>
  private void EnqueueSingleItem(int index)
  {
    _taskManager.Enqueue(() => { if (Plugin.CurrentRun != null) Plugin.CurrentRun.CurrentItem = new PricingItem { SlotIndex = index }; return true; }, $"InitItem{index}");
    _taskManager.Enqueue(() => LiveActor.OpenItemContextMenu(index), $"OpenItemContextMenu{index}");
    _taskManager.DelayNext(Pacing.Click());
    _taskManager.Enqueue(RetainerPanelActions.ClickAdjustPrice, $"ClickAdjustPrice{index}");
    _taskManager.DelayNext(Pacing.Click());
    // Enqueue the shared BoardReadLadder sequence (DelayMB -> ClickComparePrice ->
    // escalating await windows with retries) using index-scoped task labels.
    _pricing.Board.EnqueueBoardRead(BoardReadLadder.Labels.ForIndex(index));
    _taskManager.Enqueue(_pricing.SetNewPrice, $"SetNewPrice{index}");
  }

  /// <summary>
  /// Same as EnqueueSingleItem but uses Insert (prepend) instead of Enqueue (append).
  /// Steps are added in reverse order because Insert pushes to the front of the queue.
  /// Used when processing items within the PinchAllRetainers flow.
  /// </summary>
  /// <param name="index">Item index in the RetainerSellList addon (0-based).</param>
  private void InsertSingleItem(int index)
  {
    _taskManager.Insert(_pricing.SetNewPrice, $"SetNewPrice{index}");
    // The same board read as EnqueueSingleItem, pushed to the front instead of the
    // back - the ladder emits its steps in reverse so they come out in order. Same
    // Labels, so the task names are byte-identical to the enqueue path's.
    _pricing.Board.InsertBoardRead(BoardReadLadder.Labels.ForIndex(index));
    _taskManager.InsertDelayNext(Pacing.Click());
    _taskManager.Insert(RetainerPanelActions.ClickAdjustPrice, $"ClickAdjustPrice{index}");
    _taskManager.InsertDelayNext(Pacing.Click());
    _taskManager.Insert(() => LiveActor.OpenItemContextMenu(index), $"OpenItemContextMenu{index}");
    _taskManager.Insert(() => { if (Plugin.CurrentRun != null) Plugin.CurrentRun.CurrentItem = new PricingItem { SlotIndex = index }; return true; }, $"InitItem{index}");
  }

  /// <summary>
  /// Triggered when posting a new item to the MB. If the Post'n'Pinch hotkey
  /// is held, creates a transient pricing request and runs the full board-read
  /// retry ladder and lane-pricing pipeline.
  /// </summary>
  private void RetainerSellPostSetup(AddonEvent type, AddonArgs args)
  {
    if (_taskManager.IsBusy || Plugin.CurrentRun != null)
      return;

    if (Plugin.Configuration.EnablePostPinchkey && Plugin.KeyState[Plugin.Configuration.PostPinchKey])
    {
      _pricing.BeginHotkeyItem();
      _pricing.Board.EnqueueBoardRead(BoardReadLadder.Labels.ForRun("PostPinch", "Posted"));
      _taskManager.Enqueue(_pricing.SetNewPrice, "SetNewPricePosted");
    }
  }

  /// <summary>Drops the pinch host queue's hold on the greeting skip (the Actor's one copy).</summary>
  internal void RemoveTalkAddonListeners() => LiveActor.StopSkippingChatter(LiveActor.PinchHostQueue);
}
