using Dalamud.Utility;
using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using Scrooge.Windows;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Orchestrates triage actions: pulling items off the MB and vendor-selling them.
/// Groups items by retainer to minimize retainer swaps.
/// Processes items in descending slot order within each retainer (bottom-first
/// so higher indices aren't shifted when lower items are removed).
/// </summary>
internal sealed class StandingOrchestrator : IDisposable
{
  private readonly TaskManager _taskManager;

  private Queue<PricingItem>? _standingQueue;
  private List<PricingItem>? _repriceQueue;
  private RunData? _repriceRun; // temp run owned by QueueReprice - cleared on cleanup
  private string? _currentRetainer;
  private int _vendorSoldCount;
  private long _vendorSoldGil;
  private int _pulledCount;

  /// <summary>
  /// Shared run lifecycle for standing batches. Serves as the single terminal latch
  /// across batch completion, reprice completion, and wedge teardown.
  /// </summary>
  private readonly RunLifecycle _run = new(TimeSpan.FromSeconds(45));

  /// <summary>The lifecycle, for the round's rail and the completion summary.</summary>
  internal RunLifecycle Run => _run;

  /// <summary>True while a triage run is in progress.</summary>
  internal bool IsRunning => _run.IsRunning;

  /// <summary>Plain-English reason why the most recent queue call returned false, or null.</summary>
  internal string? LastRefusalReason { get; private set; }

  private bool Refuse(string reason)
  {
    LastRefusalReason = reason;
    return false;
  }

  /// <summary>
  /// Framework-tick wedge watchdog detecting TaskManager AbortOnTimeout queue drops
  /// so <see cref="IsRunning"/> and Talk listeners always recover, even when UI
  /// windows are closed.
  /// </summary>
  private readonly QueueWedgeWatchdog _wedge;

  /// <summary>
  /// Board read ladder bound to this orchestrator's <see cref="TaskManager"/> so
  /// board reads run sequentially inside the reprice chain while sharing the pricing
  /// pipeline's cache and handler (<see cref="ItemPricingPipeline.BoardOn"/>).
  /// </summary>
  private readonly BoardReadLadder _board;

  internal StandingOrchestrator()
  {
    _taskManager = new TaskManager
    {
      TimeLimitMS = 10000,
      AbortOnTimeout = true,
    };
    // PinchHost is built before this orchestrator (Plugin ctor order) - the
    // pipeline it owns is the one handler every board read in the plugin shares.
    _board = Plugin.PinchHost.Pricing.BoardOn(_taskManager);
    // isLive reads the LIFECYCLE, not a bool the executor kept in step by hand: the
    // truer signal, because it cannot still be true after a terminal transition.
    _wedge = new QueueWedgeWatchdog(
      isLive: () => _run.IsRunning,
      isBusy: () => _taskManager.IsBusy,
      onWedged: () =>
      {
        Svc.Log.Warning("[Standing] Batch died mid-flight (task timeout) — recovering state.");
        Communicator.PrintStandingSummary(_vendorSoldCount, _vendorSoldGil, _pulledCount);
        CleanupRunState("a task timed out and the batch's queue died", stalled: true);
      });
  }

  public void Dispose()
  {
    _wedge.Disarm();
    _taskManager.Abort();
    RemoveTalkListeners();
  }

  /// <summary>Queue a single item for pull + vendor. Returns false if rejected.</summary>
  internal bool QueueSingle(PricingItem item) => QueueAll([item]);

  /// <summary>
  /// Where the player is standing, as both queueing doors read it: sell list &gt;
  /// retainer menu &gt; retainer list &gt; error. Inside a retainer the sell list may
  /// already be open (pull immediately) or not (open it first); at the roster there
  /// is no active retainer yet and both outs are the walk's business.
  ///
  /// <para>False means the state was refused and the player has already been told
  /// why - either they are nowhere near a bell, or the retainer is unreadable.</para>
  /// </summary>
  private unsafe bool TryReadRetainerState(out string? activeRetainer, out bool sellListOpen)
  {
    activeRetainer = null;
    sellListOpen = false;

    var insideRetainer = false;
    if (LiveGame.IsOpen("RetainerSellList"))
    {
      activeRetainer = Plugin.Game.ActiveRetainerName();
      insideRetainer = true;
      sellListOpen = true;
    }
    else if (LiveGame.IsOpen("SelectString"))
    {
      activeRetainer = Plugin.Game.ActiveRetainerName();
      insideRetainer = true;
    }
    else if (!LiveGame.IsOpen("RetainerList"))
    {
      Svc.Chat.PrintError("[Scrooge] Talk to a retainer or open the retainer list first.");
      return Refuse("not at a retainer or retainer list");
    }

    if (insideRetainer && activeRetainer == null)
    {
      Svc.Chat.PrintError("[Scrooge] Couldn't read the active retainer — try reopening the retainer.");
      return Refuse("couldn't read the active retainer");
    }

    return true;
  }

  /// <summary>
  /// Reprices an undercut or cap-deferred item by running it through the normal pricing
  /// pipeline with price guards bypassed. Navigates from the retainer list or switches
  /// retainers automatically when needed; refuses if not at a summoning bell or retainer menu.
  /// </summary>
  internal unsafe bool QueueReprice(PricingItem item)
  {
    LastRefusalReason = null;
    if (IsRunning) return Refuse("another standing batch is already running");

    // Verify summoning-bell UI state (sell list, retainer menu, or retainer list)
    if (!TryReadRetainerState(out var activeRetainer, out var sellListOpen)) return false;

    // Reset item state for repricing. QueuedAction is the Skipped() contract:
    // without a real action stamped here, every chained step no-ops.
    item.QueuedAction = StandingAction.Reprice;
    item.BypassPriceGuards = true;
    // Every reprice runs the full spine against the live board.
    var priorResult = item.Result;
    // Capture starting ask before the pricing pipeline overwrites CurrentListingPrice
    // so StandingBookFeed records the accurate price delta.
    var priorListingPrice = item.CurrentListingPrice ?? 0;
    item.Result = PricingResult.Pending;
    item.FinalPrice = null;
    // Reset prior board-await state on reused PricingItem instances before starting the ladder.
    item.ResetBoardWait();

    // Reuses the active standing batch RunData when chained from vendor/pull so one
    // batch stays one Run Log entry; Mode stays Pinch so PricingPass routes through
    // pinch pricing.
    var joinedLiveRun = Plugin.CurrentRun is { IsStandingRun: true };
    var tempRun = joinedLiveRun
      ? Plugin.CurrentRun!
      // This item plus whatever else is still queued behind it - a reprice-only
      // batch starts here, so declaring a total of 1 would under-count the errand.
      : new RunData
      {
        Mode = RunMode.Pinch,
        IsStandingRun = true,
        TotalItems = 1 + (_repriceQueue?.Count ?? 0),
      };
    tempRun.CurrentItem = item;
    _repriceRun = tempRun;
    if (!joinedLiveRun)
      RunCoordinator.Begin(tempRun);

    // Each chained reprice runs as its own lifecycle window after the previous finishes.
    _run.Start(tempRun.TotalItems, RunValueUnit.Gil, Plugin.Clock.UtcDateTime(),
      $"Reprice {tempRun.TotalItems} listing{(tempRun.TotalItems == 1 ? "" : "s")}");
    _currentRetainer = activeRetainer;

    // Navigate to retainer + sell list if needed
    if (activeRetainer != null && item.RetainerName != activeRetainer)
    {
      // Wrong retainer - close and navigate
      if (sellListOpen)
      {
        _taskManager.Enqueue(LiveActor.CloseRetainerSellList, "RepriceCloseSellList");
        _taskManager.DelayNext(Pacing.Panel());
      }
      _taskManager.Enqueue(LiveActor.CloseRetainer, "RepriceCloseRetainer");
      _taskManager.DelayNext(Pacing.Panel());
      _taskManager.Enqueue(() => NavigateToRetainer(item.RetainerName), $"RepriceNav_{item.RetainerName}");
      _taskManager.DelayNext(Pacing.Panel());
      _taskManager.Enqueue(LiveActor.ClickSellItems, "RepriceOpenSellList");
      _taskManager.DelayNext(Pacing.Settle(1000));
      _currentRetainer = item.RetainerName;
    }
    else if (activeRetainer == null)
    {
      // At retainer list - navigate to the correct one
      _taskManager.Enqueue(() => NavigateToRetainer(item.RetainerName), $"RepriceNav_{item.RetainerName}");
      _taskManager.DelayNext(Pacing.Panel());
      _taskManager.Enqueue(LiveActor.ClickSellItems, "RepriceOpenSellList");
      _taskManager.DelayNext(Pacing.Settle(1000));
      _currentRetainer = item.RetainerName;
    }
    else if (!sellListOpen)
    {
      // Right retainer, but sell list not open
      _taskManager.Enqueue(LiveActor.ClickSellItems, "RepriceOpenSellList");
      _taskManager.DelayNext(Pacing.Settle(1000));
    }

    // Auto-dismiss retainer greeting dialogs
    LiveActor.SkipChatter(LiveActor.StandingQueue, () => _taskManager.IsBusy);

    // Standard pinch item flow: right-click -> adjust price -> compare prices -> set price.
    // Row re-resolved by id at execution (see SellListRowSteps.OpenRow); a no-longer-
    // listed item marks itself Skipped and the remaining steps no-op.
    var pricing = Plugin.PinchHost.Pricing;
    _taskManager.Enqueue(() => SellListRowSteps.OpenRow(item, isReprice: true),
      $"RepriceRightClick_{item.ItemName}");
    _taskManager.DelayNext(Pacing.Panel());
    _taskManager.Enqueue(() => SellListRowSteps.Skipped(item) ? true : RetainerPanelActions.ClickAdjustPrice(), $"RepriceAdjust_{item.ItemName}");
    _taskManager.DelayNext(Pacing.Click());
    // Shared BoardReadLadder on this orchestrator's TaskManager runs sequentially with
    // SetNewPrice below; unresponsive boards hold via MbTimedOut rather than falling
    // back to stale history.
    _board.EnqueueBoardRead("Reprice", item.ItemName);
    _taskManager.Enqueue(() => SellListRowSteps.Skipped(item) ? true : pricing.SetNewPrice(), $"RepriceSetPrice_{item.ItemName}");

    // Cleanup: check result and update triage, chain next reprice if any
    _taskManager.Enqueue(() =>
    {
      // Close compare-prices immediately on item completion so stale windows do not linger.
      LiveActor.CloseItemSearchResult();
      RemoveTalkListeners();
      var success = item.Result == PricingResult.Applied;
      // One item's beat, then this reprice link closes. StartNextReprice (below)
      // starts the next one; FinishStandingRun closes the errand when none is left.
      // PricingPassEnding already calls Plugin.RunLog.IncrementProcessed() for the pass.
      var now = Plugin.Clock.UtcDateTime();
      _run.RecordProgress(1, 0, now);
      _run.Complete(now);

      if (success)
      {
        // The ask MOVED on a listing that was already standing, and it moved AFTER
        // the pinch that set the baseline - so only the delta is the book's news.
        StandingBookFeed.Repriced(item.ItemId, item.IsHq, item.RetainerName,
          item.FinalPrice ?? 0, priorListingPrice, Math.Max(1, item.Quantity));
        Plugin.Accountant.RemoveItem(item);
      }
      else if (item.Result == PricingResult.Skipped)
        Plugin.Accountant.RemoveItem(item); // no longer listed - row is moot
      else
      {
        Svc.Chat.PrintError($"[Scrooge] Reprice failed for {item.ItemName}: {item.Result}");
        // Restore the pre-reprice verdict so the triage row keeps its real
        // reason (and its Reprc button) instead of degrading to Unknown.
        item.Result = priorResult;
      }

      // Chain next reprice if batch has more. CurrentRun deliberately survives -
      // the next reprice joins this same run so one errand is one log entry.
      if (_repriceQueue != null && _repriceQueue.Count > 0)
      {
        StartNextReprice();
        return true;
      }

      // Last reprice done - close up shop like the vendor/pull path does
      // (the sell list only needed to stay open BETWEEN reprices).
      _repriceQueue = null;
      _taskManager.Enqueue(LiveActor.CloseRetainerSellList, "RepriceFinalCloseSellList");
      _taskManager.DelayNext(Pacing.Panel());
      _taskManager.Enqueue(LiveActor.CloseRetainer, "RepriceFinalCloseRetainer");
      // Taskbar flashing is owned by the completion handler.
      _taskManager.Enqueue(() => { FinishStandingRun(); return true; }, "RepriceAllDone");
      return true;
    }, "RepriceEnd");

    _wedge.Arm();
    return true;
  }

  /// <summary>
  /// Processes a batch of triage decisions. Vendor/Pull items are batched together
  /// (grouped by retainer, descending slot order). Reprices chain sequentially after.
  /// </summary>
  internal unsafe bool QueueStandingBatch(Dictionary<PricingItem, StandingAction> actions)
  {
    LastRefusalReason = null;
    if (IsRunning) return Refuse("another standing batch is already running");
    if (actions.Count == 0) return Refuse("no standing actions to run");

    // Melt and Gc items pull during this standing pass; pulled Gc items execute at Turn-in
    // later in the same Round, while Melt items remain staged for the next Round's Desynth.
    // Pull intents bank only on pull completion so failed retrieves stay inert.
    var vendorPull = actions
      .Where(a => a.Value is StandingAction.Vendor or StandingAction.Pull
        or StandingAction.Melt or StandingAction.Gc)
      .Select(a => { a.Key.QueuedAction = a.Value; return a.Key; })
      .ToList();

    var reprices = actions
      .Where(a => a.Value == StandingAction.Reprice)
      .Select(a => a.Key)
      .ToList();

    _repriceQueue = reprices.Count > 0 ? reprices : null;

    if (vendorPull.Count > 0)
      return QueueAll(vendorPull);

    // No vendor/pull items - start reprices directly
    if (_repriceQueue != null && _repriceQueue.Count > 0)
      return StartNextReprice();

    return Refuse("no runnable standing actions");
  }

  /// <summary>Starts the next reprice from the reprice queue.</summary>
  private bool StartNextReprice()
  {
    if (_repriceQueue == null || _repriceQueue.Count == 0)
    {
      _repriceQueue = null;
      return false;
    }

    var item = _repriceQueue[0];
    _repriceQueue.RemoveAt(0);
    return QueueReprice(item);
  }

  /// <summary>
  /// Queue multiple items for pull + vendor. Groups by retainer,
  /// sorts by descending slot index to avoid index shifting.
  /// Returns false if the queue was rejected (not at retainer list, no space, etc.).
  /// </summary>
  internal unsafe bool QueueAll(List<PricingItem> items)
  {
    LastRefusalReason = null;
    if (IsRunning) return Refuse("another standing batch is already running");
    if (items.Count == 0) return Refuse("no standing actions to run");

    // Need at least 1 inventory slot to hold the pulled item.
    // An unreadable bag reads as 0 free slots - can't verify, don't start.
    var freeSlots = Bags.FreeSlots(Plugin.Game.Bag);
    if (freeSlots < 1)
    {
      Svc.Chat.PrintError("[Scrooge] No inventory space to pull items from MB.");
      return Refuse("no free bag slot to pull items from the market board");
    }

    if (!TryReadRetainerState(out var activeRetainer, out var sellListOpen)) return false;

    // Group by retainer, descending slot index (bottom-first prevents index shifting)
    var sorted = items
      .OrderBy(i => i.RetainerName)
      .ThenByDescending(i => i.SlotIndex)
      .ToList();

    _standingQueue = new Queue<PricingItem>(sorted);
    _currentRetainer = activeRetainer;
    _vendorSoldCount = 0;
    _vendorSoldGil = 0;
    _pulledCount = 0;
    _run.Start(sorted.Count, RunValueUnit.Gil, Plugin.Clock.UtcDateTime(),
      $"Work {sorted.Count} triage row{(sorted.Count == 1 ? "" : "s")}");

    // Narrate standing runs in the Run Log; chained reprices join the same RunData.
    RunCoordinator.Begin(new RunData
    {
      Mode = RunMode.Pinch, // the pricing path a reprice takes; see QueueReprice
      IsStandingRun = true,
      TotalItems = items.Count + (_repriceQueue?.Count ?? 0),
    });

    // If we're inside a retainer but sell list isn't open, open it first
    if (activeRetainer != null && !sellListOpen)
    {
      _taskManager.Enqueue(LiveActor.ClickSellItems, "StandingOpenSellList");
      _taskManager.DelayNext(Pacing.Panel());
    }

    // Auto-dismiss retainer greeting dialogs
    LiveActor.SkipChatter(LiveActor.StandingQueue, () => _taskManager.IsBusy);

    // Auto-confirm "unable to process item buyback requests" on retainer dismiss
    LiveActor.ConfirmVendorDismiss("Standing");

    _taskManager.Enqueue(ProcessNext, "StandingProcessNext");
    _wedge.Arm();
    return true;
  }

  /// <summary>Aborts the triage run and cleans up listeners.</summary>
  internal void Abort()
  {
    _taskManager.Abort();
    CleanupRunState("you cancelled the batch");
  }

  /// <summary>
  /// Closes the narrated triage run at its natural end: the log gets its End and
  /// summary lines, CurrentRun clears, and the completion event fires so the Ledger
  /// re-reads what this errand just changed. Idempotent - the vendor/pull tail and
  /// the reprice tail both land here and only the first one has a run to close.
  /// </summary>
  private void FinishStandingRun()
  {
    _wedge.Disarm();
    if (Plugin.CurrentRun is not { IsStandingRun: true } standing) return;
    RunCoordinator.Complete(standing);
    Plugin.CurrentRun = null;
    _repriceRun = null;
    // The run itself rides the completion (RunFacts): the handler is a tick late and
    // has nothing left to ask by the time it runs.
    RunFlow.ReportDone(RunKind.Standing, standing);
  }

  /// <summary>Shared teardown for abort/stall paths - every resource a run holds.</summary>
  private void CleanupRunState(string reason = "the batch stopped", bool stalled = false)
  {
    _wedge.Disarm();
    var now = Plugin.Clock.UtcDateTime();
    if (stalled) _run.Stall(now); else _run.Cancel(now);
    _standingQueue = null;
    _repriceQueue = null;
    var narrating = Plugin.CurrentRun is { IsStandingRun: true };
    var standing = narrating ? Plugin.CurrentRun : null;
    if (narrating)
    {
      RunCoordinator.Cancel(standing);
      Plugin.CurrentRun = null;
    }
    else if (_repriceRun != null && ReferenceEquals(Plugin.CurrentRun, _repriceRun))
    {
      RunCoordinator.Cancel(_repriceRun);
      Plugin.CurrentRun = null;
    }
    _repriceRun = null;
    RemoveTalkListeners();
    LiveActor.StopConfirmingVendorDismiss("Standing");
    if (narrating)
      RunFlow.ReportDied(RunKind.Standing, reason, standing);
  }

  /// <summary>Processes the next item in the triage queue.</summary>
  private unsafe bool? ProcessNext()
  {
    if (_standingQueue == null || _standingQueue.Count == 0)
    {
      var hasReprices = _repriceQueue != null && _repriceQueue.Count > 0;

      // Only close retainer if no reprices pending - reprices need the sell list open
      if (_currentRetainer != null && !hasReprices)
      {
        _taskManager.Enqueue(LiveActor.CloseRetainerSellList, "StandingCloseSellList");
        _taskManager.DelayNext(Pacing.Panel());
        _taskManager.Enqueue(LiveActor.CloseRetainer, "StandingCloseRetainer");
        _taskManager.DelayNext(Pacing.Panel());
      }

      _taskManager.Enqueue(() =>
      {
        Communicator.PrintStandingSummary(_vendorSoldCount, _vendorSoldGil, _pulledCount);
        // The batch's own leg is finished. A chained reprice Starts a fresh link
        // below; otherwise FinishStandingRun closes the errand.
        _run.Complete(Plugin.Clock.UtcDateTime());
        _standingQueue = null;

        // Chain reprices if any are pending - keep listeners alive
        if (hasReprices)
        {
          StartNextReprice();
          return true;
        }

        // Fully done - clean up listeners
        RemoveTalkListeners();
        LiveActor.StopConfirmingVendorDismiss("Standing");
        _repriceQueue = null;
        FinishStandingRun();
        // Taskbar flashing is owned by the completion handler.
        return true;
      }, "StandingEnd");
      return true;
    }

    var item = _standingQueue.Dequeue();

    // Navigate to the correct retainer if needed
    if (item.RetainerName != _currentRetainer)
    {
      if (_currentRetainer != null)
      {
        _taskManager.Enqueue(LiveActor.CloseRetainerSellList, "StandingCloseSellList");
        _taskManager.DelayNext(Pacing.Panel());
        _taskManager.Enqueue(LiveActor.CloseRetainer, "StandingCloseRetainer");
        _taskManager.DelayNext(Pacing.Panel());
      }

      _taskManager.Enqueue(() => NavigateToRetainer(item.RetainerName), $"StandingNav_{item.RetainerName}");
      _taskManager.DelayNext(Pacing.Panel());
      _taskManager.Enqueue(LiveActor.ClickSellItems, "StandingClickSellItems");
      _taskManager.DelayNext(Pacing.Settle(1000));
      _currentRetainer = item.RetainerName;
    }

    // Pull: right-click item in sell list -> "Return Items to Inventory".
    // The row is re-resolved by item id at execution time - recorded slot
    // indexes go stale the moment anything sells, and held-flag rows can be
    // days old. Not listed anymore = it sold; skip, never pull blind.
    _taskManager.Enqueue(() => SellListRowSteps.OpenRow(item, isReprice: false),
      $"StandingRightClick_{item.ItemName}");
    _taskManager.DelayNext(Pacing.Panel());
    _taskManager.Enqueue(() => SellListRowSteps.Skipped(item) ? true : SellListRowSteps.FailClosed(item, LiveActor.ClickReturnToInventory()),
      $"StandingReturn_{item.ItemName}");
    _taskManager.DelayNext(Pacing.Settle(1000));

    if (item.QueuedAction == StandingAction.Vendor)
    {
      // Vendor: wait for the pulled item to land in bags (server round-trip,
      // variable latency), then right-click -> "Have Retainer Sell Items".
      // Returning false retries each tick; a hard deadline marks the ITEM
      // skipped so one slow arrival costs one item, never the batch. The
      // item stays in the player's bags either way - nothing is lost.
      _taskManager.Enqueue(SellListRowSteps.BagArrivalWait(item), $"StandingClickInv_{item.ItemName}");
      _taskManager.DelayNext(Pacing.Panel());
      _taskManager.Enqueue(() => SellListRowSteps.Skipped(item) ? true : SellListRowSteps.FailClosed(item, LiveActor.ClickVendorSellItem()),
        $"StandingVendor_{item.ItemName}");
      _taskManager.DelayNext(Pacing.Panel());

      // Track the sale and retire the row (flags close on COMPLETION, not queue)
      _taskManager.Enqueue(() => { if (!SellListRowSteps.Skipped(item)) { TrackVendorSale(item); RoutingReceiptStamp.NeverCleared(item.ItemId, item.IsHq); Plugin.Accountant.RemoveItem(item); } return true; },
        $"StandingTrack_{item.ItemName}");
    }
    else
    {
      // Pull, and pull-for-X (Melt / Gc) - retrieve is identical; banking
      // the intent on completion routes the destination stage and prevents re-asking.
      _taskManager.Enqueue(() =>
      {
        if (!SellListRowSteps.Skipped(item))
        {
          _pulledCount++; _run.RecordProgress(1, 0, Plugin.Clock.UtcDateTime()); NarratePull(item); BookRemoval(item, "triage");
          BankPullIntent(item);
          RoutingReceiptStamp.NeverCleared(item.ItemId, item.IsHq); Plugin.Accountant.RemoveItem(item);
        }
        return true;
      }, $"StandingPulled_{item.ItemName}");
    }

    // Continue to next item
    _taskManager.Enqueue(ProcessNext, "StandingProcessNext");
    return true;
  }

  /// <summary>
  /// Banks the pull-for-X ruling once the retrieve has completed. Plain pulls
  /// bank nothing (they answer "off the board", not "where next"). Best-effort
  /// with a warning: a failed write costs a re-ask rather than failing the pull.
  /// </summary>
  private static void BankPullIntent(PricingItem item)
  {
    if (item.QueuedAction is not (StandingAction.Melt or StandingAction.Gc)) return;
    try { GilStorage.UpsertPullIntent(item.ItemId, item.IsHq, item.QueuedAction.ToString()); }
    catch (Exception ex) { Svc.Log.Warning($"[Standing] Pull intent not banked for {item.ItemName}: {ex.Message}"); }
  }

  /// <summary>
  /// Narrates a pull - the listing came off the board and the item is in the bags.
  /// Rendered as a Banned-blue "observed, not sold" line rather than a green earn,
  /// because a pull moves an item without earning a coin.
  /// </summary>
  private static void NarratePull(PricingItem item)
  {
    Plugin.RunLog.SetCurrentRetainer(item.RetainerName);
    var ask = item.CurrentListingPrice is int p && p > 0 ? $" (was listed at {p:N0})" : "";
    Plugin.RunLog.AddEntry(ItemOutcome.Banned, item.ItemName,
      $"Pulled to inventory{ask}");
    Plugin.RunLog.IncrementProcessed();
  }

  /// <summary>
  /// Books a listing leaving the board at its standing ask price. Rows without
  /// a known listing price omit the entry rather than guessing zero.
  /// </summary>
  private static void BookRemoval(PricingItem item, string source)
  {
    if (item.CurrentListingPrice is not int ask || ask <= 0) return;
    StandingBookFeed.Removed(item.ItemId, item.IsHq, item.RetainerName, ask,
      Math.Max(1, item.Quantity), source);
  }

  /// <summary>Finds a retainer by name in the RetainerList and clicks them.</summary>
  private unsafe bool? NavigateToRetainer(string retainerName)
  {
    if (!LiveGame.TryGetReadyWindow("RetainerList", out var addon))
      return false;

    var retainers = LiveGame.RetainerListEntries(addon);

    for (int i = 0; i < retainers.Length; i++)
    {
      if (retainers[i].Name == retainerName)
        return GameNavigation.ClickRetainer(i);
    }

    Svc.Log.Warning($"[Standing] Retainer '{retainerName}' not found — skipping");
    return true;
  }

  /// <summary>Tracks a vendor sale for the triage summary.</summary>
  private void TrackVendorSale(PricingItem item)
  {
    // The listing left the board at its ASK - that is what leaves the standing
    // book. The vendor price below is what we then got for the item in the bags;
    // it is a gil event, not a board event, and must not be confused for one.
    BookRemoval(item, "triage");

    // Record the vendored listing in the Run Log.
    Plugin.RunLog.SetCurrentRetainer(item.RetainerName);

    var totalGil = VendorSaleBook.Record(item.ItemId, item.ItemName, item.IsHq,
      item.Quantity, RunLogVoice.Reasons.PulledAndVendoredFromReview);

    if (totalGil > 0)
    {
      _vendorSoldCount++;
      _vendorSoldGil += totalGil;
    }
    _run.RecordProgress(1, totalGil, Plugin.Clock.UtcDateTime()); // one row done + gil earned
    Plugin.RunLog.IncrementProcessed();
  }

  /// <summary>Drops the standing queue's hold on the greeting skip (the Actor's one copy).</summary>
  private static void RemoveTalkListeners() => LiveActor.StopSkippingChatter(LiveActor.StandingQueue);
}
