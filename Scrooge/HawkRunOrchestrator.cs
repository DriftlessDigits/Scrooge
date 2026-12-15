using Dalamud.Plugin.Services;
using Dalamud.Utility;
using ECommons;
using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Scrooge.Windows;
using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Orchestrates hawk runs: navigating to the sell view, processing items
/// one at a time, and swapping retainers when full.
/// </summary>
internal sealed class HawkRunOrchestrator : IDisposable
{
  private readonly TaskManager _taskManager;
  private readonly ItemPricingPipeline _pricing;

  private Queue<ListableItem>? _hawkQueue;
  private int _hawkRetainerSlotsUsed;

  /// <summary>
  /// Banked <c>decision_cache</c> rows within <c>ReconFreshHours</c>, loaded once at
  /// run start (empty on unreadable DB, causing fallback to live board reads).
  ///
  /// <para>Loaded once to avoid per-item SQLite reads during task execution; per-item
  /// gating re-evaluates freshness against the current clock so long runs fall back to
  /// live board reads if cached decisions age out mid-run.</para>
  /// </summary>
  private Dictionary<(uint ItemId, bool IsHq), DecisionCacheRow> _banked = [];

  /// <summary>The shared run-host lifecycle (state, progress, value, stall terminal).</summary>
  private readonly RunLifecycle _run = new(TimeSpan.FromSeconds(45));

  // Alias RetainerSellNav expectations so Hawk and Recon share one sell-view state definition.
  private static ExpectedState ListExpected => RetainerSellNav.ListExpected;
  private static List<FacetReading> ReadListState() => RetainerSellNav.ReadListState();

  // Bag item IDs observed at run start and retainers visited, used to close inventory-scope
  // lane_held flags only when the entire queue drains naturally (partial exits fail toward open).
  private HashSet<uint>? _observedInventoryIds;
  private HashSet<string>? _visitedRetainers;

  /// <summary>True while a hawk run is in progress.</summary>
  internal bool IsRunning => _run.IsRunning;

  /// <summary>The live run, for the standard progress readout (see RunHostRender).</summary>
  internal RunLifecycle Run => _run;

  /// <summary>
  /// Stall watchdog polling <c>_taskManager.IsBusy</c> while <see cref="_run"/> is active.
  /// Unlike Recon, Hawk's <see cref="RunLifecycle"/> is not ticked from the framework loop,
  /// so this watchdog invokes <see cref="HawkDie"/> if the task queue times out and wedges.
  /// </summary>
  private readonly QueueWedgeWatchdog _wedge;

  internal HawkRunOrchestrator(
    TaskManager taskManager,
    ItemPricingPipeline pricing)
  {
    _taskManager = taskManager;
    _pricing = pricing;
    _wedge = new QueueWedgeWatchdog(
      isLive: () => _run.IsRunning,
      isBusy: () => _taskManager.IsBusy,
      onWedged: () =>
      {
        Svc.Chat.PrintError(
          "[Scrooge] Bell run stopped early - a step timed out and its queue died. "
          + "Run closed; everything already listed stayed listed.");
        HawkDie("a step timed out and the task queue died");
      });
  }

  /// <summary>
  /// Plugin-unload teardown. The bell holds a SelectYesno listener and a live
  /// lifecycle while it runs, and neither may outlive the plugin - a dead delegate on
  /// the addon lifecycle is a crash waiting for the next buyback dialog. Idempotent:
  /// <see cref="Abort"/>'s wasLive latch means a second call reports nothing, and
  /// disarming an unarmed watchdog is a no-op.
  /// </summary>
  public void Dispose()
  {
    _wedge.Disarm();
    Abort();
  }

  /// <summary>
  /// Fail-closed teardown on error/abort. A cancel is a PARTIAL exit - it never runs
  /// the inventory-scope zombie round (the container was not fully worked), so open
  /// lane_held flags stay open.
  /// </summary>
  internal void Abort()
  {
    _wedge.Disarm();
    // Delegates shared teardown to RunTeardown.Die and clears Hawk-only queue and dialog state.
    RunTeardown.Die(_run, RunKind.Bell, "the bell run was cancelled", () =>
    {
      _hawkQueue = null;
      LiveActor.StopConfirmingVendorDismiss("HawkRun");
    });
  }

  /// <summary>
  /// In-queue death handler invoked by the wedge watchdog, preserving <paramref name="reason"/>
  /// for the round halt banner while cancelling the run lifecycle and tearing down the bell run.
  ///
  /// <para><see cref="RunLifecycle.Cancel"/> latches against terminal states so an already-ended
  /// run cannot report a second death. Because the run exited partially, inventory-scope
  /// <c>lane_held</c> flags remain open.</para>
  /// </summary>
  /// <returns>True if this call was the one that killed the run.</returns>
  private bool HawkDie(string reason)
  {
    if (!_run.Cancel(Plugin.Clock.UtcDateTime())) return false;
    var bell = EndBellRun();
    // Taskbar flash is owned by the round halt handler.
    RunFlow.ReportDied(RunKind.Bell, reason, bell);
    return true;
  }

  /// <summary>
  /// Shared teardown for both in-queue endings once the lifecycle reaches a terminal state:
  /// disarms the watchdog and buyback-dialog listener, closes the run transcript, and clears the queue.
  /// </summary>
  /// <returns>The run that just ended, for completion reporting.</returns>
  private RunData? EndBellRun()
  {
    _wedge.Disarm();
    LiveActor.StopConfirmingVendorDismiss("HawkRun");
    var bell = Plugin.CurrentRun;
    RunCoordinator.Complete(bell);
    Plugin.CurrentRun = null;
    _hawkQueue = null;
    return bell;
  }

  /// <summary>
  /// Completion handler for both <see cref="BellEnding"/> outcomes (queue drained or all
  /// retainer sell lists filled). Keeps placed listings, runs the inventory zombie round
  /// only when fully observed, and appends any unlisted summary line when the fleet filled.
  ///
  /// <para>Enqueued behind close-up steps; <see cref="RunLifecycle.Complete"/> latches against
  /// prior terminal states so a wedged run never emits a spurious completion.</para>
  /// </summary>
  /// <returns>True always - the task is finished with the queue either way.</returns>
  private bool HawkFinish(BellEnding ending)
  {
    if (!_run.Complete(Plugin.Clock.UtcDateTime())) return true;
    if (ending.Unlisted is { } unlisted)
      Plugin.CurrentRun?.AddRunEntry(RunEvent.Summary, unlisted);
    var bell = EndBellRun();
    // Close inventory-scope lane_held flags only when the full queue was worked.
    HawkZombieRound(ending.FullyObserved);
    // Taskbar flash is owned by the round completion handler.
    // Newly placed listings are fed to StandingBookFeed in HandlePostPrice when listed.
    RunFlow.ReportDone(RunKind.Bell, bell);
    return true;
  }

  /// <summary>
  /// Scans the player's tradeable bags for the item ids present right now - the full
  /// container an inventory-scope lane_held flag points at, as this run first sees it.
  /// Null when the inventory manager is unreadable OR any of the four main pages did
  /// not read (the round then treats observation as incomplete and closes nothing - a
  /// page that failed to read would otherwise make its items look gone). Base item ids
  /// only (HQ is a slot flag); a superset is safe here - more ids present means fewer
  /// closes, i.e. fail toward open.
  /// </summary>
  private static HashSet<uint>? ScanBagInventoryItemIds()
    // An unreadable or part-read bag answers null here - observation incomplete -
    // rather than an honest-looking set.
    => Bags.ItemIds(Plugin.Game.Bag);

  /// <summary>
  /// Closes inventory-scope <c>lane_held</c> flags whose item left the bags during this run.
  /// Gated by <see cref="RunLifecycle.HawkRoundInputs"/> so partial exits close nothing.
  /// </summary>
  private void HawkZombieRound(bool fullyObserved)
  {
    if (_observedInventoryIds is not { } observed || _visitedRetainers == null) return;

    var inputs = RunLifecycle.HawkRoundInputs(fullyObserved, observed);
    if (inputs == null) return;

    foreach (var retainer in _visitedRetainers)
    {
      try
      {
        GilStorage.ZombieRoundLaneHeldFlags(retainer, StandingMemory.FlagScope.Inventory, inputs);
      }
      catch (Exception ex)
      {
        Svc.Log.Warning($"[Standing] Hawk zombie lane_held round failed for {retainer}: {ex.Message}");
      }
    }
  }

  /// <summary>
  /// Bell run entry point: starts immediately if already in a retainer's sell view,
  /// navigates from the bell roster to the first retainer with open sell space, or
  /// refuses loudly when away from a bell.
  /// </summary>
  internal unsafe void NavigateAndStartHawkRun(List<ListableItem> items)
  {
    // Always report refusals explicitly so confirm presses never fail silently.
    if (items.Count == 0)
    {
      Svc.Chat.PrintError("[Scrooge] Nothing to run - no eligible items.");
      return;
    }
    if (_taskManager.IsBusy)
    {
      Svc.Chat.PrintError("[Scrooge] Another run is still working - wait for it (or /scrooge to check).");
      return;
    }

    // Evaluate sell-view readiness: fire directly, navigate from roster, or refuse.
    var eval = SpineEvaluator.Evaluate(ListExpected, ReadListState());
    switch (eval.Rung)
    {
      case Spine.Rung.Fire:
        StartHawkRunCore(items);
        break;
      case Spine.Rung.SelfNavigate:
        // RetainerSellNav handles deeper roster failures; a fleet already full at entry
        // completes with unlisted items logged so the Round advances, while an unreadable
        // roster fails the run.
        var road = EnqueueNavigateToSellView(_ => StartHawkRunCore(items));
        var unlisted = road == SellViewRoad.AllFull ? FleetFullOf(items).Unlisted : null;
        if (unlisted != null) Svc.Chat.Print($"[Scrooge] {unlisted}.");
        if (BellRoad.Ending(road, unlisted) is { } ending)
          RunFlow.Report(ending); // no run existed on either refusal - nothing processed
        break;
      default:
        // Transient UI gaps (e.g., while AutoRetainer summons a retainer) wait through
        // SpineGrace before failing the run.
        if (GracePlan.ShouldWaitOut(eval, playerPressed: !Plugin.Accountant.RoundActive)
            && SpineGrace.Hold("the retainer bell", GracePlan.PlaceGraceMs,
                 met: () => SpineEvaluator.Evaluate(ListExpected, ReadListState()).Rung
                   is Spine.Rung.Fire or Spine.Rung.SelfNavigate,
                 onReturned: () => NavigateAndStartHawkRun(items),
                 onExpired: () => RefuseList(eval)))
          break;

        RefuseList(eval);
        break;
    }
  }

  /// <summary>
  /// Reports a pre-run refusal to chat and <see cref="RunFlow"/> so an active Round
  /// halts cleanly instead of advancing past an unstarted stage.
  /// </summary>
  private static void RefuseList(SpineEvaluation eval)
  {
    Svc.Chat.PrintError($"[Scrooge] {eval.Message}");
    RunFlow.ReportDied(RunKind.Bell, eval.Message, run: null); // refused before the run existed
  }

  /// <summary>
  /// Shared roster hop via <see cref="RetainerSellNav.EnqueueToSellView"/> using Hawk's
  /// all-full guidance text.
  /// </summary>
  private SellViewRoad EnqueueNavigateToSellView(Action<int> onArrived)
    => RetainerSellNav.EnqueueToSellView(
      _taskManager, RetainerSellNav.HawkAllFull, onArrived);

  /// <summary>
  /// Starts the Hawk run once <c>RetainerSellList</c> is verified open, callable from
  /// <see cref="NavigateAndStartHawkRun"/> or from the roster-navigation callback where
  /// <c>_taskManager</c> is already running the navigation chain.
  /// </summary>
  private unsafe void StartHawkRunCore(List<ListableItem> items)
  {
    if (items.Count == 0)
      return;

    if (!LiveGame.IsOpen("RetainerSellList"))
    {
      Svc.Chat.PrintError("[Scrooge] Not in retainer sell view - couldn't reach one. Summon your retainers and retry.");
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
    _banked = ReadBankedDecisions();
    _run.Start(items.Count, RunValueUnit.Gil, Plugin.Clock.UtcDateTime(), $"List {items.Count} items");
    RunCoordinator.Begin(new RunData { Mode = RunMode.Hawk });
    _hawkQueue = new Queue<ListableItem>(items);
    _hawkRetainerSlotsUsed = 0;

    // Snapshot bag inventory before listing removes items so still-held thin items remain open.
    _observedInventoryIds = ScanBagInventoryItemIds();
    _visitedRetainers = new HashSet<string> { retainerName };

    Plugin.RunLog.SetTotalItems(items.Count);

    // Set retainer name for log grouping (ClickRetainer doesn't fire when already inside a retainer)
    Plugin.RunLog.SetCurrentRetainer(retainerName);

    // Read current retainer's listing count from RetainerSellList
    _hawkRetainerSlotsUsed = LiveGame.RetainerSellListLength() ?? 0;

    // Auto-dismiss retainer greeting dialogs (needed for retainer swaps)
    LiveActor.SkipChatter(LiveActor.PinchHostQueue, () => _taskManager.IsBusy);

    // Auto-confirm vendor dismiss dialog
    LiveActor.ConfirmVendorDismiss("HawkRun");

    // Start processing
    _taskManager.Enqueue(HawkProcessNext, "HawkProcessNext");
    _wedge.Arm();
  }

  /// <summary>
  /// Loads fresh banked decisions, failing closed to an empty map if storage is unreadable
  /// so every item falls back to live board reads.
  /// </summary>
  private static Dictionary<(uint ItemId, bool IsHq), DecisionCacheRow> ReadBankedDecisions()
  {
    try
    {
      return GilStorage.GetFreshDecisionCache(ReconFreshness.Cutoff(
        Plugin.Clock.UnixSeconds(), Plugin.Configuration.ReconFreshHours));
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Bell] Decision cache unreadable, every item pays the board: {ex.Message}");
      return [];
    }
  }

  /// <summary>
  /// THE FORK, per item: does this listing spend a banked decision or pay the board?
  ///
  /// <para>Asked HERE, at enqueue time, because the answer decides which tasks the
  /// item gets - and declining the cache here costs literally nothing, since the
  /// classic chain is what gets enqueued instead. Asking it later, mid-panel, would
  /// mean discovering the cache was unusable while standing at a sell panel with no
  /// board read and no cheap way to get one.</para>
  ///
  /// <para>The freshness question is <see cref="ReconFreshness"/>'s, verbatim - one
  /// rule, two doors - and it is re-asked against the CURRENT clock rather than the
  /// cutoff <see cref="_banked"/> was read at, so a long run degrades honestly as
  /// rows age out from under it.</para>
  /// </summary>
  private CachedPostPlan PlanPost(ListableItem item)
  {
    var row = _banked.TryGetValue((item.ItemId, item.IsHq), out var banked)
      ? banked : (DecisionCacheRow?)null;

    return CachedPostGate.Decide(row,
      Plugin.Clock.UnixSeconds(),
      Plugin.Configuration.ReconFreshHours,
      ItemPricingPipeline.GuardsNow(item.ItemId));
  }

  /// <summary>
  /// Processes the next item in the hawk queue. If the current retainer is full,
  /// swaps to the next retainer with space before continuing.
  /// </summary>
  private unsafe bool? HawkProcessNext()
  {
    if (_hawkQueue == null || _hawkQueue.Count == 0)
    {
      // All done - shared sell-view close-up chain (RetainerSellNav owns close steps and terminal latch).
      RetainerSellNav.EnqueueSellViewCloseUp(_taskManager,
        () => HawkFinish(BellEnding.Drained));
      return true;
    }

    // Peek first - route Always Vendor items before checking slot capacity
    var item = _hawkQueue.Peek();

    // Path A: direct vendor sell, no MB, no retainer slot - Always Vendor rule or routed Vendor verdict.
    if (item.IsAlwaysVendor || item.RoutedVendor)
    {
      _hawkQueue.Dequeue();
      _taskManager.Enqueue(() => { if (Plugin.CurrentRun != null) Plugin.CurrentRun.CurrentItem = new PricingItem { ItemId = item.ItemId }; return true; }, $"HawkInitItem_{item.Name}");
      _taskManager.Enqueue(() => RetainerPanelActions.ClickInventoryItem(item), $"HawkClickItem_{item.Name}");
      _taskManager.DelayNext(Pacing.Click());
      _taskManager.Enqueue(RetainerPanelActions.ClickHaveRetainerSellItems, $"HawkVendorSell_{item.Name}");
      _taskManager.DelayNext(Pacing.Click());
      _taskManager.Enqueue(() => { TrackVendorSale(item); return true; }, $"HawkTrackVendor_{item.Name}");
      _taskManager.Enqueue(HawkProcessNext, "HawkProcessNext");
      return true;
    }

    // Slot capacity check - only for non-vendor items
    if (_hawkRetainerSlotsUsed >= 20)
    {
      // Swap to next retainer (item stays in queue since we only peeked)
      _taskManager.Enqueue(LiveActor.CloseRetainerSellList, "HawkSwapCloseSellList");
      _taskManager.DelayNext(Pacing.Click());
      _taskManager.Enqueue(LiveActor.CloseRetainer, "HawkSwapCloseRetainer");
      _taskManager.DelayNext(Pacing.Click());
      _taskManager.Enqueue(HawkFindNextRetainer, "HawkFindNextRetainer");
      return true;
    }

    // Path C: Normal MB flow - safe to dequeue now
    _hawkQueue.Dequeue();

    // Cached posts reuse a fresh banked Recon price and skip the board-read ladder;
    // missing, stale, held, or guard-rejected rows walk the live board-read chain.
    var plan = PlanPost(item);

    _taskManager.Enqueue(() => {
      if (Plugin.CurrentRun != null)
        Plugin.CurrentRun.CurrentItem = new PricingItem {
          ItemId = item.ItemId,
          CachedPost = plan.RidesCache ? plan : null,
        };
      return true;
    }, $"HawkInitItem_{item.Name}");
    _taskManager.Enqueue(() => RetainerPanelActions.ClickInventoryItem(item), $"HawkClickItem_{item.Name}");
    _taskManager.DelayNext(Pacing.Click());
    _taskManager.Enqueue(RetainerPanelActions.ClickPutUpForSale, $"HawkPutUpForSale_{item.Name}");
    _taskManager.DelayNext(Pacing.Click());
    if (!plan.RidesCache)
    {
      // Shared escalating board-read await chain - see BoardReadLadder.EnqueueBoardRead.
      _pricing.Board.EnqueueBoardRead("Hawk", item.Name);
    }
    else
    {
      // Cached posts still run the shared DelayMarketBoard pacing beat so panel cadence
      // includes jitter matching live board reads without waiting twice on the read path.
      _taskManager.Enqueue(_pricing.Board.DelayMarketBoard, $"HawkCachedBeat_{item.Name}");
    }
    _taskManager.Enqueue(_pricing.SetNewPrice, $"HawkSetPrice_{item.Name}");
    _taskManager.Enqueue(() => HandlePostPrice(item), $"HawkPostPrice_{item.Name}");
    // NOTE: HawkProcessNext is NOT enqueued here - HandlePostPrice owns it

    return true;
  }

  /// <summary>
  /// After SetNewPrice completes, decides whether to increment retainer slots
  /// (item was listed on MB) or vendor-sell (price check failed, auto-vendor enabled).
  /// HandlePostPrice is the single gateway to the next item - every path ends by
  /// enqueuing HawkProcessNext.
  /// </summary>
  private unsafe bool? HandlePostPrice(ListableItem item)
  {
    var result = Plugin.CurrentRun?.CurrentItem?.Result ?? PricingResult.Pending;

    if (result == PricingResult.VendorSell)
    {
      // Path B: price check failed → vendor sell instead
      _taskManager.Enqueue(() => RetainerPanelActions.ClickInventoryItem(item), $"HawkReClickItem_{item.Name}");
      _taskManager.DelayNext(Pacing.Click());
      _taskManager.Enqueue(RetainerPanelActions.ClickHaveRetainerSellItems, $"HawkVendorSell_{item.Name}");
      _taskManager.DelayNext(Pacing.Click());
      _taskManager.Enqueue(() => { TrackVendorSale(item); return true; }, $"HawkTrackVendor_{item.Name}");
      _taskManager.Enqueue(HawkProcessNext, "HawkProcessNext");
      return true;
    }

    if (result == PricingResult.Listed)
    {
      _hawkRetainerSlotsUsed++;
      // Stamp the standing routing receipt: the item's List verdict executed.
      RoutingReceiptStamp.Executed(item.ItemId, item.IsHq, "Listed");

      // Record the newly placed listing into StandingBookFeed immediately with the
      // active retainer, stack quantity, and applied ask so standing state stays current
      // without waiting for the next Pinch read.
      var listed = Plugin.CurrentRun?.CurrentItem?.FinalPrice ?? 0;
      if (listed > 0)
      {
        StandingBookFeed.Listed(item.ItemId, item.IsHq,
          Plugin.Game.ActiveRetainerName() ?? "", listed, item.Quantity);
        // Record listed gil value on the active Round lifecycle.
        Plugin.CurrentRun?.RecordListed(listed, item.Quantity);
      }
    }

    // One item processed (listed, or held/skipped) - advance the lifecycle and reset
    // its stall watchdog. Listing value is tracked via Plugin.RunLog; vendor value is
    // recorded on the vendor paths (TrackVendorSale).
    _run.RecordProgress(1, 0, Plugin.Clock.UtcDateTime());
    _taskManager.Enqueue(HawkProcessNext, "HawkProcessNext");
    return true;
  }

  /// <summary>Tracks a vendor sale for summary, log, and chat output.</summary>
  private void TrackVendorSale(ListableItem item)
  {
    // Don't track if vendor sell failed (e.g., non-vendorable item)
    if (Plugin.CurrentRun?.CurrentItem?.Result == PricingResult.Skipped)
      return;

    // Read VendorFallbackFrom rather than Result because SetNewPrice overwrites Result
    // with VendorSell to trigger the vendor fallback path.
    var reason = item.IsAlwaysVendor
      ? "You always vendor this one."
      : item.RoutedVendor
      // Preserve the router's verdict wording rather than attributing it to Always Vendor.
      ? RunLogVoice.Reasons.NoBetterExit
      : Plugin.CurrentRun?.CurrentItem?.VendorFallbackFrom switch
        {
          // Name the effective floor that bound; DomanEnclave never reaches auto-vendor fallback.
          PricingResult.BelowFloor => RunLogVoice.Reasons.SoldUnderFloor(
            PriceFloor.Effective(
              Plugin.Configuration.PriceFloorMode,
              Plugin.CurrentRun?.CurrentItem?.VendorPrice,
              Plugin.Configuration.MinimumListingPrice)),
          _ => RunLogVoice.Reasons.NoBoardData
        };

    var totalGil = VendorSaleBook.Record(item.ItemId, item.Name, item.IsHq, item.Quantity, reason);

    Plugin.RunLog.IncrementProcessed();
    _run.RecordProgress(1, totalGil, Plugin.Clock.UtcDateTime()); // one item done + gil earned
    // Also record vendored gil on Plugin.CurrentRun so the Round progress gauge reflects vendor proceeds.
    if (totalGil > 0)
      Plugin.CurrentRun?.RecordVendored(totalGil);
  }

  /// <summary>
  /// Finds the next retainer with available sell slots and navigates to their sell view.
  /// Called when the current retainer hits 20/20 mid-run.
  /// </summary>
  private unsafe bool? HawkFindNextRetainer()
  {
    if (!LiveGame.TryGetReadyWindow("RetainerList", out var addon))
      return false;

    var retainers = LiveGame.RetainerListEntries(addon);

    for (int i = 0; i < retainers.Length; i++)
    {
      var count = LiveGame.GetRetainerListingCount(addon, i);
      if (count < 20)
      {
        _hawkRetainerSlotsUsed = count;
        _visitedRetainers?.Add(retainers[i].Name); // include this retainer in completion cleanup

        _taskManager.Enqueue(() => GameNavigation.ClickRetainer(i), "HawkSwapClickRetainer");
        _taskManager.DelayNext(Pacing.Click());
        _taskManager.Enqueue(LiveActor.ClickSellItems, "HawkSwapClickSellItems");
        _taskManager.DelayNext(Pacing.Panel());
        _taskManager.Enqueue(HawkProcessNext, "HawkProcessNext");
        return true;
      }
    }

    // All retainers full: end the run as complete so already-placed listings stand,
    // queued items remain in bags, and the Round advances to turn-in. Sell view is
    // already closed by the swap leg, so only Talk listener cleanup and finish remain.
    var ending = FleetFullOf(_hawkQueue ?? new Queue<ListableItem>());
    Svc.Chat.Print($"[Scrooge] {ending.Unlisted}.");
    _taskManager.Enqueue(() => { LiveActor.StopSkippingChatter(LiveActor.PinchHostQueue); return true; });
    _taskManager.Enqueue(() => HawkFinish(ending), "HawkRunEnd");
    return true;
  }

  /// <summary>
  /// The full fleet's ending over the items it left in the bag, in queue order: the ones
  /// that needed a sell slot, and apart from them the vendor-routed ones (the standing
  /// Always Vendor rule, a routed Vendor verdict), which needed none and were left only
  /// because the run ended. The one projection both full-fleet doors use.
  /// </summary>
  private static BellEnding FleetFullOf(IEnumerable<ListableItem> left)
  {
    var unlisted = new List<string>();
    var unvendored = new List<string>();
    foreach (var item in left)
      (item.IsAlwaysVendor || item.RoutedVendor ? unvendored : unlisted).Add(item.Name);
    return BellEnding.FleetFull(unlisted, unvendored);
  }
}
