using ECommons;
using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using Scrooge.Windows;
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Utility;

namespace Scrooge;

/// <summary>
/// Orchestrates desynth runs over the SalvageItemSelector addon.
/// Mirrors HawkRunOrchestrator: TaskManager-driven, queue-based, addon-aware.
///
/// Pacing is intentionally slow. See spec's "Pacing and humanization" section.
/// </summary>
internal sealed class DesynthOrchestrator : IDisposable
{
  /// <summary>
  /// Conservative free-slot floor before starting a run so multi-yield desynths never hit
  /// a full inventory mid-run. Shared with <see cref="CofferLogic"/> so both bag-filling
  /// guards enforce the same safety margin.
  /// </summary>
  private const int MinFreeInventorySlots = CofferLogic.MinFreeInventorySlots;

  /// <summary>
  /// Declared expected state (spine): the salvage window must be open and the player
  /// unoccupied, since Desynthesize fails otherwise. Both are preconditions the advisor
  /// cannot self-clear, so both refuse explicitly with the gap name.
  /// </summary>
  internal static readonly ExpectedState MeltExpected = new("melt",
    new SpineExpectation(Spine.Facet.View, "the desynthesis window open", Spine.Rung.Refuse),
    new SpineExpectation(Spine.Facet.Occupancy, "to be un-occupied", Spine.Rung.Refuse));

  /// <summary>Reads the melt's expected-state facets from live game sensors.</summary>
  private static System.Collections.Generic.List<FacetReading> ReadMeltState() => new()
  {
    SpineSensors.AddonReady("SalvageItemSelector", "it isn't open (talk to Mutamix first)"),
    SpineSensors.Unoccupied(),
  };

  private readonly TaskManager _taskManager;
  private readonly Random _random = new();

  private Queue<DesynthItem>? _queue;

  /// <summary>
  /// The reachability sentence computed at StartRun (routed pile vs the window's
  /// filtered view), spoken beside the EndRun summary. Null = the window covered
  /// the pile and the summary stays clean. See the check in StartRun for why the
  /// compare cannot happen at end time.
  /// </summary>
  private string? _unreachableLine;
  private int _processed;
  private int _itemsUntilNextLongPause;

  /// <summary>
  /// True when the run may auto-continue: the player selected every non-protected item
  /// (Select All intent), so when the agent list repopulates after draining (the game
  /// truncates large inventories at 100 entries) the queue refills instead of ending
  /// early. Hand-picked subsets report leftovers without continuing.
  /// </summary>
  private bool _autoContinue;

  /// <summary>
  /// Slots already attempted this run. A rescan only feeds the queue slots we
  /// have not touched - a stuck item must not produce an infinite
  /// rescan-melt-rescan loop.
  /// </summary>
  private readonly HashSet<(uint Container, int Slot)> _attempted = new();

  /// <summary>_processed at the start of the current round; a continuation
  /// round that makes no progress ends the run loudly instead of rescanning.</summary>
  private int _roundStartProcessed;

  // --- Category walk ---
  // The salvage window shows one category at a time and acts fire by list index, so a
  // routed pile wider than the starting view is melted by walking bag categories:
  // switch SelectedCategory, refresh, rescan, melt matching pile rows, then restore
  // the player's filter on exit. Category selection order lives in MeltWalk.

  /// <summary>The routed pile snapshotted at StartRun. After the walk switches
  /// the filter, the auto-continue leftovers rescan narrows to these variants -
  /// Select All intent covered the category the player was looking at, and a
  /// walked category's other eligibles were never selected by anyone.</summary>
  private HashSet<(uint ItemId, bool IsHq)> _walkPile = new();

  /// <summary>
  /// Checked hidden pile rows held aside for the category walk: each leg switches
  /// category and promotes matching rows into the live queue. Driven strictly by
  /// player selection so unchecked hidden rows are never melted.
  /// </summary>
  private readonly List<DesynthItem> _held = new();

  /// <summary>Bag categories still owed a visit; null = walk not armed
  /// (no hidden rows were selected).</summary>
  private Queue<int>? _walkCategories;

  /// <summary>The player's filter at the first switch, restored at run end.</summary>
  private int? _originalCategory;

  /// <summary>True once the run has switched the filter at least once.</summary>
  private bool _walkStarted;

  /// <summary>
  /// Per-run monotonic counter incremented at the head of every act (including
  /// stack continuations). Yields from one act share the same value, used as
  /// desynth_yields.attempt_seq for grouping.
  /// </summary>
  private int _currentAttemptSeq;

  /// <summary>Read by DesynthYieldTracker to stamp the attempt_seq on incoming yield rows.</summary>
  internal int CurrentAttemptSeq => _currentAttemptSeq;

  /// <summary>
  /// Shared run lifecycle with terminal latch so simultaneous completion and queue timeout
  /// cannot emit both a completion and an abort report.
  /// </summary>
  private readonly RunLifecycle _run = new(TimeSpan.FromSeconds(45));

  /// <summary>The lifecycle, for the round's rail and the completion summary.</summary>
  internal RunLifecycle Run => _run;

  /// <summary>True while a desynth run is in progress.</summary>
  internal bool IsRunning => _run.IsRunning;

  /// <summary>
  /// True when the player's condition flags block Desynthesize (<see cref="Rounds.RoundLocation.PlayerOccupied"/>).
  /// </summary>
  internal static bool PlayerOccupied(out string why)
    => Rounds.RoundLocation.PlayerOccupied(Plugin.Game.Conditions, out why);

  internal DesynthOrchestrator()
  {
    _taskManager = new TaskManager
    {
      TimeLimitMS = 10000,
      AbortOnTimeout = true,
    };
    // Reads lifecycle state directly so watchdog aborts and normal completion stay mutually exclusive.
    _wedge = new QueueWedgeWatchdog(
      isLive: () => _run.IsRunning,
      isBusy: () => _taskManager.IsBusy,
      onWedged: () =>
      {
        Svc.Chat.PrintError(
          "[Scrooge] Desynth run stalled (task queue died without finishing) - run closed. " +
          "Your desynth queue is untouched; run it again when you're clear.");
        CloseRunAborted("watchdog: task queue died without run end", stalled: true);
      });
  }

  /// <summary>
  /// Per-action humanizer, over this run's own randomness. Bands match the spec's
  /// "Pacing and humanization" table per call site; the rule is <see cref="Pacing"/>.
  /// </summary>
  private int Jitter(int baseMs, int band) => Pacing.Jitter(_random, baseMs, band);

  public void Dispose()
  {
    _taskManager.Abort();
    _wedge.Disarm();
  }

  /// <summary>Resets state on error/abort.</summary>
  internal void Abort()
  {
    _taskManager.Abort();
    CloseRunAborted("user-initiated abort or addon closed mid-run");
  }

  /// <summary>
  /// Unified abort funnel: every abort path (user cancel, addon timeout, watchdog) updates
  /// the run row, clears busy state, restores the filter, and notifies RoundFlow.
  /// </summary>
  private void CloseRunAborted(string reason, bool stalled = false)
  {
    // Read liveness before the terminal transition so duplicate abort paths cannot
    // overwrite the Round's halt banner.
    var wasLive = _run.IsRunning;
    var now = Plugin.Clock.UtcDateTime();
    if (stalled) _run.Stall(now); else _run.Cancel(now);
    _queue = null;
    RestoreWalkCategory();
    // Capture the melt run before clearing CurrentRun so the bell stage can still
    // admit any yields produced before the abort.
    RunData? melt = null;
    if (Plugin.CurrentRun != null && Plugin.CurrentRun.Mode == RunMode.Desynth)
    {
      melt = Plugin.CurrentRun;
      RunCoordinator.Cancel(melt);
      if (melt.DesynthRunId is long runId)
      {
        try
        {
          Plugin.DesynthYieldStore?.AbortRun(runId, Plugin.Clock.UtcNow, reason);
        }
        catch (Exception ex)
        {
          Svc.Log.Error(ex, "Failed to update desynth_runs row on abort");
        }
      }
      Plugin.CurrentRun = null;
    }
    if (wasLive)
      RunFlow.ReportDied(RunKind.Melt, reason, melt);
  }

  /// <summary>
  /// Backstop for the backstop: if the ECommons TaskManager's TimeLimitMS ever
  /// fires (it clears the queue WITHOUT telling us), the run would otherwise
  /// stay "in progress" forever and wedge every busy-gate in the plugin. The
  /// predicate and the framework plumbing are <see cref="QueueWedgeWatchdog"/>'s;
  /// what stays here is what the melt owes the player when it happens.
  /// </summary>
  private readonly QueueWedgeWatchdog _wedge;

  /// <summary>
  /// Entry point. Called by DesynthPreviewWindow when user clicks Run.
  /// <paramref name="allEligibleSelected"/> = the player took every
  /// non-protected item in the scan (Select All intent) - the run may
  /// auto-continue if the window repopulates after the queue drains.
  /// </summary>
  internal unsafe void StartRun(List<DesynthItem> items, bool allEligibleSelected = false)
  {
    if (IsRunning || _taskManager.IsBusy || items.Count == 0)
      return;

    // The salvage window must be open and the player un-occupied (the game
    // refuses Desynthesize otherwise - the desynth windows still force-open,
    // which is the trap). Both flow through the one spine evaluation now, so
    // the refusal names the gap in the same vocabulary every executor uses,
    // instead of timing out ten silent seconds into the run.
    var eval = SpineEvaluator.Evaluate(MeltExpected, ReadMeltState());
    if (!eval.CanFire)
    {
      Svc.Chat.PrintError($"[Scrooge] {eval.Message}");
      return;
    }

    int freeSlots = Bags.FreeSlots(Plugin.Game.Bag);
    if (freeSlots < MinFreeInventorySlots)
    {
      Svc.Chat.PrintError(
        $"[Scrooge] Only {freeSlots} free inventory slot(s) — need at least {MinFreeInventorySlots} before starting a desynth run. " +
        $"Yields go into your inventory; running out mid-run leaves the desynth dialog stuck.");
      return;
    }

    // Snapshot melt reachability at start while the board cache still holds the pile
    // (an end-time compare would count melted items as unreachable before refresh).
    _unreachableLine = null;
    _walkPile = new HashSet<(uint, bool)>();
    _walkCategories = null;
    _originalCategory = null;
    _walkStarted = false;
    _held.Clear();
    try
    {
      // Narrow reachability to variants actually missing from any bag (e.g., retainer stock
      // or mid-round loss); unchecked hidden rows are intentional exclusions.
      var pile = Plugin.Accountant.MeltPileVariants();
      if (pile.Count > 0)
      {
        var visible = DesynthInventoryScanner.Scan();
        var hiddenRows = DesynthInventoryScanner.ScanHiddenPile(pile, visible);
        var reachable = 0;
        foreach (var v in pile)
          if (visible.Exists(i => i.ItemId == v.ItemId && i.IsHq == v.IsHq)
              || hiddenRows.Exists(i => i.ItemId == v.ItemId && i.IsHq == v.IsHq))
            reachable++;
        _unreachableLine = RunLogVoice.MeltUnreachable(pile.Count, reachable);
        _walkPile = pile;
      }
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "Melt reachability check failed - the run proceeds without it");
    }

    // SELECTED HIDDEN ROWS ARM THE WALK: they wait in _held while the visible
    // queue drains, then the walk legs switch the filter and resolve them. The
    // checkbox was the contract - nothing outside this selection is ever taken
    // from a walked category.
    var startingQueue = new List<DesynthItem>();
    foreach (var item in items)
    {
      if (item.Hidden) _held.Add(item);
      else startingQueue.Add(item);
    }
    if (_held.Count > 0)
    {
      if (Plugin.Game.Salvage is { } salvage)
        _walkCategories = new Queue<int>(MeltWalk.CategoriesToVisit(salvage.Category));
    }

    // Count total individual desynth acts (stacks drain one unit per act) so progress
    // bars, ETAs, and desynth_runs reflect actual operations rather than slot count.
    var totalActs = items.Sum(i => Math.Max(1, i.Quantity));
    _run.Start(totalActs, RunValueUnit.None, Plugin.Clock.UtcDateTime(), $"Desynth {totalActs} items");
    var meltRun = new RunData { Mode = RunMode.Desynth };

    // Mode inference: any red/yellow row tags Skillup; otherwise Burn. Imperfect
    // (a player running Burn over a red-eligible inventory would be tagged Skillup).
    // If/when DesynthPreviewWindow surfaces the preset, thread that through for accuracy.
    var modeLabel = items.Any(i =>
        i.Color == DesynthSkillupColor.Red || i.Color == DesynthSkillupColor.Yellow)
      ? "Skillup" : "Burn";

    try
    {
      meltRun.DesynthRunId =
        Plugin.DesynthYieldStore?.StartRun(modeLabel, totalActs, Plugin.Clock.UtcNow);
    }
    catch (Exception ex)
    {
      Svc.Log.Error(ex, "Failed to insert desynth_runs row — yield capture for this run will be unattributed");
    }
    _currentAttemptSeq = 0;

    _queue = new Queue<DesynthItem>(startingQueue);
    _processed = 0;
    _autoContinue = allEligibleSelected;
    _attempted.Clear();
    _roundStartProcessed = 0;
    _itemsUntilNextLongPause = NextPauseInterval();

    RunCoordinator.Begin(meltRun);
    // Run Log renders LogEntry rows only under an open RetainerHeader tree.
    // Set a synthetic "retainer" name so per-item rows render.
    Plugin.RunLog.SetCurrentRetainer("Desynth");
    Plugin.RunLog.SetTotalItems(totalActs);

    // Keep TaskManager's queue timeout comfortably above per-task wait ceilings so
    // graceful WaitForAddon timeouts always fire before TaskManager wipes the queue.
    _taskManager.TimeLimitMS =
      Math.Max(15000, Plugin.Configuration.ServerRoundTripCeilingMs + 5000);

    _wedge.Arm();

    _taskManager.Enqueue(ProcessNext, "DesynthProcessNext");
  }

  /// <summary>
  /// Per-item chain head. Fresh queue items enter through here. Mid-stack
  /// continuations re-enter via <see cref="EnqueueActChain"/> directly with
  /// <c>isContinuation: true</c>.
  /// </summary>
  private unsafe bool? ProcessNext()
  {
    if (!IsRunning) return true;
    if (_queue == null)
    {
      EndRun();
      return true;
    }
    if (_queue.Count == 0)
      return TryContinueOrEnd();

    // Verify the addon is still open. If the player walked away from Mutamix
    // mid-run, abort cleanly.
    if (!LiveGame.IsOpen("SalvageItemSelector"))
    {
      Svc.Chat.PrintError("[Scrooge] Desynth window closed mid-run. Aborting.");
      EndRun();
      return true;
    }

    var item = _queue.Peek();
    int agentIndex = FindAgentIndex(item);
    if (agentIndex < 0)
    {
      // Item not in the agent list (player switched filter mid-run, or stack
      // depleted between enqueue and now). Skip and continue.
      _queue.Dequeue();
      Svc.Chat.Print($"[Scrooge] Skipped \"{item.Name}\" — no longer in list.");
      _taskManager.Enqueue(ProcessNext, "DesynthProcessNext");
      return true;
    }

    _attempted.Add((item.Container, item.SlotIndex));
    EnqueueActChain(item, agentIndex, isContinuation: false);
    return true;
  }

  /// <summary>
  /// Queue drained. Rescan the window before declaring success: the game's
  /// agent list truncates large inventories, so a drained queue does not mean
  /// a drained inventory. All-eligible runs refill and continue (progress
  /// guard: a round that melted nothing ends loudly rather than rescanning);
  /// hand-picked runs report the leftovers - fail loud even on success.
  /// </summary>
  private bool? TryContinueOrEnd()
  {
    // Once the walk has switched the filter, "eligible" narrows to the pile:
    // Select All intent covered the category the player was LOOKING AT, and a
    // walked category's other eligibles were never selected by anyone.
    var leftovers = DesynthInventoryScanner.Scan()
      .FindAll(i => !i.IsProtected
                 && !_attempted.Contains((i.Container, i.SlotIndex))
                 && (!_walkStarted || _walkPile.Contains((i.ItemId, i.IsHq))));

    if (leftovers.Count == 0)
    {
      if (TryStartWalkLeg()) return true;
      EndRun();
      return true;
    }

    if (!_autoContinue)
    {
      if (TryStartWalkLeg()) return true;
      Svc.Chat.Print(
        $"[Scrooge] Desynth run complete — {leftovers.Count} more eligible item(s) still in the window.");
      EndRun();
      return true;
    }

    if (_processed <= _roundStartProcessed)
    {
      // Advance into any queued walk legs before treating zero progress as a stall:
      // an initial run with an empty visible category still has checked hidden rows owed.
      if (TryStartWalkLeg()) return true;
      Svc.Chat.PrintError(
        $"[Scrooge] Desynth window still shows {leftovers.Count} eligible item(s) but the last round made no progress. Stopping.");
      EndRun();
      return true;
    }

    _roundStartProcessed = _processed;
    _queue = new Queue<DesynthItem>(leftovers);
    // The continuation round revises the total in place - the lifecycle must learn
    // it too, or its ETA keeps quoting against the round that already drained.
    // Acts, not slots: _processed already counts acts, so the leftovers must too.
    var remainingActs = _processed + leftovers.Sum(i => Math.Max(1, i.Quantity));
    _run.SetTotal(remainingActs, RunValueUnit.None, Plugin.Clock.UtcDateTime());
    Plugin.RunLog.SetTotalItems(remainingActs);
    if (Plugin.CurrentRun?.DesynthRunId is long continuedRunId)
    {
      try
      {
        Plugin.DesynthYieldStore?.UpdateTotalItems(continuedRunId, remainingActs);
      }
      catch (Exception ex)
      {
        Svc.Log.Error(ex, "Failed to update desynth_runs total_items on auto-continue");
      }
    }
    Svc.Chat.Print(
      $"[Scrooge] Desynth window refilled — continuing with {leftovers.Count} more item(s).");

    _taskManager.Enqueue(ProcessNext, "DesynthProcessNext");
    return true;
  }

  // --- Category walk legs ---

  /// <summary>
  /// Starts the next walk leg if held rows remain: switch the agent's filter to
  /// the next bag category, refresh its list, and schedule the pickup. Returns
  /// false when nothing is held or the categories are exhausted - and on
  /// exhaustion any rows still held get their skip line (they resolved under no
  /// category: consumed mid-run, or the world moved), so the run never ends
  /// silently over a checked row it did not melt.
  /// </summary>
  private bool TryStartWalkLeg()
  {
    if (_held.Count == 0)
      return false;

    if (_walkCategories == null || _walkCategories.Count == 0)
    {
      foreach (var item in _held)
        Svc.Chat.Print($"[Scrooge] Skipped \"{item.Name}\" — no longer in list.");
      _held.Clear();
      return false;
    }

    if (Plugin.Game.Salvage is not { } salvage)
    {
      _walkCategories = null;
      return false;
    }

    var category = _walkCategories.Dequeue();
    if (!_walkStarted)
    {
      _originalCategory = salvage.Category;
      _walkStarted = true;
    }

    // A switch that could not happen ends the walk the way an unreadable list does above:
    // no leg, no pickup, and the caller ends the run.
    if (!LiveActor.SwitchSalvageCategory(category))
    {
      _walkCategories = null;
      return false;
    }

    // Give the addon a beat to repaint off the rebuilt agent list before the
    // pickup reads it - act indices come from that list.
    _taskManager.DelayNext(Jitter(600, 200));
    _taskManager.Enqueue(() => WalkPickup(category), "DesynthWalkPickup");
    return true;
  }

  /// <summary>
  /// The pickup half of a walk leg: move the held rows the freshly switched
  /// category can resolve into the live queue and melt them through the normal
  /// chain. Rows the category cannot resolve stay held for the next leg. Totals
  /// need no revision - held rows were counted into the run's acts at StartRun,
  /// because the player's press covered them.
  /// </summary>
  private bool? WalkPickup(int category)
  {
    if (!IsRunning) return true;

    var resolved = new List<DesynthItem>();
    for (int i = _held.Count - 1; i >= 0; i--)
    {
      if (FindAgentIndex(_held[i]) < 0) continue;
      resolved.Add(_held[i]);
      _held.RemoveAt(i);
    }

    if (RunLogVoice.MeltWalkPickup(resolved.Count, MeltWalk.CategoryLabel(category)) is string line)
      Svc.Chat.Print($"[Scrooge] {line}");

    if (resolved.Count > 0)
    {
      _queue = new Queue<DesynthItem>(resolved);
      _roundStartProcessed = _processed;
    }

    // An empty pickup falls straight back through the drained-queue funnel,
    // which starts the next leg or ends the run.
    _taskManager.Enqueue(ProcessNext, "DesynthProcessNext");
    return true;
  }

  /// <summary>
  /// Puts the filter back where the player had it. Leave-as-found: the run
  /// changed the window's state for its own errand; the errand is over.
  /// Safe on any exit path - a no-op unless a walk actually switched.
  /// </summary>
  private void RestoreWalkCategory()
  {
    if (_originalCategory is not int category) return;
    _originalCategory = null;
    if (Plugin.Game.Salvage is not { } salvage) return;
    if (salvage.Category == category) return;
    // The restore is every exit path's last step, so a failed switch has nothing after it
    // to stop; the switch's own warning is the record that the filter was left moved.
    LiveActor.SwitchSalvageCategory(category);
  }

  // --- Agent / addon helpers ---

  /// <summary>
  /// Finds the current index of the given DesynthItem in the desynthesis agent's list
  /// (the Viewer's answer). Returns -1 if not present (player switched filter, item
  /// disappeared, etc.).
  ///
  /// Matches by (InventoryType, InventorySlot) - SalvageListItem.ItemId is a
  /// game-internal ID that doesn't map to Lumina Item.RowId, so we use the
  /// slot identity that stays stable across the run.
  /// </summary>
  private static int FindAgentIndex(DesynthItem item)
    => Plugin.Game.SalvageIndexOf(item.Container, item.SlotIndex);

  // --- Chain ---

  /// <summary>
  /// Enqueues one act of the desynth chain. <paramref name="isContinuation"/>
  /// distinguishes fresh-queue-item entry (uses FireSelectorCallback) from
  /// mid-stack continuation (uses FireRetryCallback on the still-open
  /// SalvageResult to re-open SalvageDialog).
  /// </summary>
  private unsafe void EnqueueActChain(DesynthItem item, int agentIndex, bool isContinuation)
  {
    _currentAttemptSeq++;

    // Track current item for the run log and chat-yield attribution before each act.
    _taskManager.Enqueue(() =>
    {
      if (Plugin.CurrentRun != null)
        Plugin.CurrentRun.CurrentItem = new PricingItem { ItemId = item.ItemId, IsHq = item.IsHq };
      return true;
    }, $"DesynthInit_{item.Name}");

    if (!isContinuation)
    {
      // Fresh entry - click the item in the selector to open SalvageDialog.
      _taskManager.Enqueue(() => { LiveActor.FireSelectorCallback(agentIndex); return true; },
        $"DesynthSelect_{item.Name}");

      // Wait for SalvageDialog (lag-absorption ceiling: 4000ms).
      _taskManager.DelayNext(Jitter(800, 200));
      _taskManager.Enqueue(WaitForAddon("SalvageDialog", 4000),
        $"DesynthWaitDialog_{item.Name}");
    }
    else
    {
      // Continuation - click Retry on the still-open SalvageResult to re-open
      // SalvageDialog with the stack quantity decremented.
      _taskManager.Enqueue(() => { LiveActor.FireRetryCallback(); return true; },
        $"DesynthRetry_{item.Name}");

      // Same wait band - Retry path also produces SalvageDialog.
      _taskManager.DelayNext(Jitter(800, 200));
      _taskManager.Enqueue(WaitForAddon("SalvageDialog", 4000),
        $"DesynthWaitDialog_{item.Name}");
    }

    // "Read the dialog" beat - humanized 300+-150ms before firing confirm.
    _taskManager.DelayNext(Jitter(300, 150));

    // AddonSalvageDialog exposes only BulkDesynchCheckboxNode (untouched); untradable
    // and unique items show a post-Confirm SelectYesno popup instead of a pre-Confirm tick.
    _taskManager.Enqueue(() => { LiveActor.FireSalvageDialogConfirm(); return true; },
      $"DesynthConfirm_{item.Name}");

    // Confirm optional SelectYesno popup for untradable/unique items (non-blocking).
    if (item.RequiresUntradableConfirm)
    {
      _taskManager.DelayNext(Jitter(400, 150));
      _taskManager.Enqueue(() => { LiveActor.TryConfirmSelectYesno(); return true; },
        $"DesynthYesno_{item.Name}");
    }

    // Wait for SalvageResult (strict server round-trip ceiling, abort on timeout).
    _taskManager.DelayNext(Jitter(600, 200));
    _taskManager.Enqueue(WaitForAddon("SalvageResult", Plugin.Configuration.ServerRoundTripCeilingMs),
      $"DesynthWaitResult_{item.Name}");

    // PostActDecision logs the act and decides Retry-vs-Close.
    _taskManager.Enqueue(() => PostActDecision(item), $"DesynthPostAct_{item.Name}");
  }

  /// <summary>
  /// Runs after `WaitForAddon("SalvageResult")` succeeds. Logs the act, runs
  /// long-pause-injection bookkeeping, then decides whether to iterate the
  /// stack (Retry) or advance to the next queue item (Close + dequeue).
  /// </summary>
  private unsafe bool? PostActDecision(DesynthItem item)
  {
    // Bail if a prior task aborted the run (e.g. WaitForAddon timeout).
    if (!IsRunning || _queue == null) return true;

    // Log the act.
    _processed++;
    _run.RecordProgress(1, 0, Plugin.Clock.UtcDateTime()); // one item done; the melt earns no gil
    Plugin.RunLog.AddEntry(ItemOutcome.Desynthed, RunLogVoice.Name(item.Name, item.IsHq),
      "desynthed", itemId: item.ItemId, isHq: item.IsHq);
    Plugin.RunLog.IncrementProcessed();

    // V20: stamp the standing routing receipt - the item's Desynth exit
    // executed. Only the newest unexecuted receipt takes the stamp, so stack
    // continuations after the first act are no-ops.
    RoutingReceiptStamp.Executed(item.ItemId, item.IsHq, "Desynthed");
    try { GilStorage.ConsumePullIntent(item.ItemId, item.IsHq, nameof(StandingAction.Melt)); }
    catch (Exception ex) { Svc.Log.Warning($"[Desynth] Pull intent not consumed for {item.ItemId}: {ex.Message}"); }

    // Long-pause injection - counted per-act, not per-queue-item, so a stack
    // of 99 contributes 99 acts toward the next pause. Decrement first; if
    // <= 0, inject the pause AFTER advancing the chain (so the pause sits
    // between this act's dismiss and the next act's start).
    bool injectLongPause = (--_itemsUntilNextLongPause <= 0)
      && Plugin.Configuration.DesynthHumanPauses;
    if (injectLongPause)
      _itemsUntilNextLongPause = NextPauseInterval();

    // Re-check the agent list. If the item is still there, the stack has
    // more units; iterate via Retry. If it's gone, the stack is depleted
    // (or the player did something weird mid-run); close and advance queue.
    int nextAgentIndex = FindAgentIndex(item);
    bool stackHasMore = nextAgentIndex >= 0;

    // Inter-act beat - humanized base + jitter, plus optional long pause.
    int interActMs = Jitter(Plugin.Configuration.DesynthPerActionBaseMs, 400);
    if (injectLongPause)
      interActMs += _random.Next(3000, 8001);
    _taskManager.DelayNext(interActMs);

    if (stackHasMore)
    {
      // Continue the stack. Retry on the still-open SalvageResult.
      EnqueueActChain(item, nextAgentIndex, isContinuation: true);
    }
    else
    {
      // Stack depleted. Close SalvageResult and advance queue.
      _taskManager.Enqueue(() => { LiveActor.DismissSalvageResult(); return true; },
        $"DesynthClose_{item.Name}");
      _queue!.Dequeue();
      _taskManager.Enqueue(ProcessNext, "DesynthProcessNext");
    }

    return true;
  }

  /// <summary>
  /// Returns a task that polls until the named addon is ready or the timeout
  /// elapses. Aborts the run if the timeout hits - a stale UI state means
  /// we'd misclick.
  ///
  /// Deadline is captured lazily on first poll (not at enqueue time), so the
  /// `DelayNext` that precedes us doesn't eat into our timeout budget.
  /// </summary>
  private System.Func<bool?> WaitForAddon(string addonName, int timeoutMs)
  {
    long? deadline = null;
    return () =>
    {
      deadline ??= Plugin.Clock.NowMs + timeoutMs;
      if (LiveGame.IsReady(addonName))
        return true;
      if (Plugin.Clock.NowMs > deadline)
      {
        Svc.Chat.PrintError($"[Scrooge] Timeout waiting for {addonName}. Aborting.");
        // Don't call _taskManager.Abort() from inside a task - corrupts the
        // tick loop. CloseRunAborted clears state and stamps the run row aborted;
        // remaining enqueued tasks see IsRunning == false and exit early.
        CloseRunAborted($"timeout waiting for {addonName}");
        return true;
      }
      return false; // keep polling
    };
  }

  private void EndRun()
  {
    // Terminal latch at the single completion funnel so duplicate entries from
    // TryContinueOrEnd and ProcessNext are no-ops.
    if (!_run.Complete(Plugin.Clock.UtcDateTime())) return;
    // Capture CurrentRun before teardown so the completion event passes its run id
    // to the bell stage for yield admission.
    var melt = Plugin.CurrentRun;
    RunCoordinator.Complete(melt);
    if (melt?.DesynthRunId is long runId)
    {
      try
      {
        Plugin.DesynthYieldStore?.EndRun(runId, Plugin.Clock.UtcNow);
      }
      catch (Exception ex)
      {
        Svc.Log.Error(ex, "Failed to update desynth_runs row on end");
      }
    }
    Plugin.CurrentRun = null;
    _queue = null;
    RestoreWalkCategory();
    // Completion handler owns taskbar flashing.
    Svc.Chat.Print($"[Scrooge] Desynthed {_processed} items.");
    // Report any pile reachability gap beside the summary so partial melts never look complete.
    if (_unreachableLine is string unreachable)
    {
      Svc.Chat.PrintError($"[Scrooge] {unreachable}");
      _unreachableLine = null;
    }
    // The melt consumed bag gear and produced yields - both sides of the Ledger's
    // bag picture moved, so it re-reads before the next stage is offered.
    RunFlow.ReportDone(RunKind.Melt, melt);
  }

  /// <summary>Random 8..15 - items between long-pause injections.</summary>
  private int NextPauseInterval() => _random.Next(8, 16);

}
