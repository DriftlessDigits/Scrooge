using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using ECommons;
using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using Scrooge.Windows;
using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Recon run orchestrator - reads the market board, banks decisions, and cancels without listing.
///
/// <para>Recon walks the listable bag at a bell just like a listing run (context menu, Put Up for
/// Sale, market-board ask, full pricing spine) and cancels the final listing step. No price is
/// written, no listing is posted, and no sell slot is consumed; each visited item yields a decision
/// receipt, a market-memory diff, sale-history tape entries, and a <c>decision_cache</c> row.</para>
///
/// <para><b>Why recon runs before desynthesis.</b> Desynthesis destroys items irreversibly; running
/// recon first ensures the List exit is scored against live board data rather than stale guesses.
/// Each item pays the same ~4s server round trip as a hawk listing, and the stage rail narrates the
/// cost from its measured pace.</para>
///
/// <para><b>Why recon is separate from the hawk orchestrator.</b> Both share sell-view navigation
/// (<see cref="RetainerSellNav"/>), then diverge completely: hawk routes always-vendor items,
/// tracks sell slots, swaps retainers at 20/20, updates the standing book, and stamps routing
/// receipts, whereas recon mutates no listings.</para>
///
/// <para><b>The work set derives from freshness.</b> It scans listable bag items and filters to
/// entries whose banked decision is missing or older than <c>ReconFreshHours</c>. When everything
/// is fresh the stage counts zero and advances silently. See <see cref="ReconFreshness"/>.</para>
/// </summary>
internal sealed class ReconRunOrchestrator : IDisposable
{
  private readonly TaskManager _taskManager;
  private readonly ItemPricingPipeline _pricing;
  private readonly Func<int, int> _applyJitter;

  private Queue<ListableItem>? _queue;

  /// <summary>
  /// The shared run-host lifecycle (state, progress, stall terminal).
  ///
  /// <para>A 60s stall bound rather than the bell's 45s, and the reason is the
  /// retry ladder: recon runs the escalating market-board await windows (keep-open
  /// + 3s + 5s + 10s), so a single stubborn item can legitimately go ~20s without
  /// recording progress. A watchdog tighter than the wait it is watching kills
  /// honest runs, which is the same reasoning RunData already carries for its own
  /// 60s bound.</para>
  /// </summary>
  private readonly RunLifecycle _run = new(TimeSpan.FromSeconds(60));

  /// <summary>True while a recon run is in progress.</summary>
  internal bool IsRunning => _run.IsRunning;

  /// <summary>The live run, for the standard progress readout (see RunHostRender).</summary>
  internal RunLifecycle Run => _run;

  internal ReconRunOrchestrator(
    TaskManager taskManager,
    ItemPricingPipeline pricing,
    Func<int, int> applyJitter)
  {
    _taskManager = taskManager;
    _pricing = pricing;
    _applyJitter = applyJitter;
  }

  /// <summary>
  /// Composes recon's current work set: the full listable bag scan deduped by variant
  /// and filtered to stale or unbanked items.
  ///
  /// <para><b>Full scope for evidence-derived verdicts.</b> Items whose prior verdict
  /// routed elsewhere still get scanned so stale market evidence never prevents fresh
  /// board reads.</para>
  ///
  /// <para><b>Always-vendor items are excluded.</b> Because always-vendor is a fixed
  /// player exit that no market board read can alter, recon never spends a ~4s board
  /// read on it - even during a Re-Look, which overrides the cache rather than player
  /// rules.</para>
  ///
  /// <para>Composed fresh when launched because freshness is time-dependent: items can
  /// become stale while the player reviews the deck.</para>
  /// </summary>
  /// <param name="bypassFreshness">
  /// Re-Look mode: ignores the freshness filter and scans every listable item. Kept
  /// explicit (never defaulted true) so it only triggers from an intentional Re-Look.
  /// </param>
  internal static List<ListableItem> ComposeWorkSet(bool bypassFreshness = false)
  {
    Dictionary<(uint ItemId, bool IsHq), string> pullIntents;
    try { pullIntents = GilStorage.GetOpenPullIntents(); }
    catch (Exception ex)
    {
      Svc.Log.Debug($"[Recon] Open pull intents unreadable: {ex.Message}");
      pullIntents = [];
    }
    var pullKeys = pullIntents.Count > 0 ? new HashSet<(uint, bool)>(pullIntents.Keys) : null;
    var scope = Plugin.Accountant?.Conductor.Scope;

    List<ListableItem> listable;
    try { listable = ListableInventoryScanner.Scan(scope, pullKeys); }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Recon] Bag scan failed: {ex.Message}");
      return [];
    }

    // Always-vendor items have a fixed exit unaffected by board reads (see ComposeWorkSet).
    listable.RemoveAll(static r => r.IsAlwaysVendor);

    // A Re-Look never reads the cache at all: the bank is exactly what it is
    // overruling, and asking it could only produce an answer the verb ignores.
    if (bypassFreshness)
      return ReconFreshness.AllVariants(listable, r => (r.ItemId, r.IsHq));

    Dictionary<(uint, bool), long> banked;
    try { banked = GilStorage.GetDecisionCacheBankTimes(); }
    catch (Exception ex)
    {
      // Storage unreadable: every row reads as never-banked, so recon walks the
      // whole bag. Slow, never wrong - the opposite failure (treat everything as
      // fresh) would hand the act half a cache nobody could confirm exists.
      Svc.Log.Warning($"[Recon] Decision cache unreadable, treating everything as stale: {ex.Message}");
      banked = [];
    }

    return ReconFreshness.WorkSet(
      listable, r => (r.ItemId, r.IsHq), banked,
      Plugin.Clock.UnixSeconds(),
      Plugin.Configuration.ReconFreshHours);
  }

  /// <summary>
  /// Fail-closed teardown on error/abort/dispose. Recon holds nothing that can be
  /// half-written - it consumes no slots, posts nothing, and each item's cache row
  /// is banked whole at that item's own decision - so a partial exit simply leaves
  /// the un-walked half stale, which is the state that self-corrects.
  /// </summary>
  /// <param name="reason">
  /// Failure reason recorded verbatim on the round's halt banner. Callers from the
  /// pricing pipeline and overlay draw catch supply their specific fault messages so
  /// the banner names the actual cause instead of a generic cancellation.
  /// </param>
  internal void Abort(string reason = "the bag scan was cancelled")
    // Shared teardown in RunTeardown.Die handles lifecycle/run cleanup; clear recon-specific state here.
    => RunTeardown.Die(_run, RunKind.Recon, reason, () =>
    {
      _queue = null;
      LiveActor.StopSkippingChatter(LiveActor.PinchHostQueue);
    });

  /// <summary>
  /// Plugin-unload teardown: a live recon must not outlive the plugin. Idempotent -
  /// <see cref="Abort"/>'s wasLive latch means a second call reports nothing, and the
  /// listener removal is safe with no run in flight.
  /// </summary>
  public void Dispose() => Abort();

  /// <summary>
  /// THE STALL WATCHDOG. Asked once per framework tick: a live run that has gone
  /// its whole stall bound without a single item completing is wedged, not slow.
  /// The teardown is the ordinary fail-closed one, and the death is reported in the
  /// executor's own words so the round's halt banner names the gap.
  /// </summary>
  internal void Tick()
  {
    if (!_run.CheckStall(Plugin.Clock.UtcDateTime())) return;

    var done = _run.Done;
    var total = _run.Total;
    _queue = null;
    var recon = Plugin.CurrentRun;
    RunCoordinator.Cancel(recon);
    Plugin.CurrentRun = null;
    LiveActor.StopSkippingChatter(LiveActor.PinchHostQueue);
    Svc.Chat.PrintError("[Scrooge] Bag Scan stopped responding - stopping the pass.");
    RunFlow.ReportDied(RunKind.Recon,
      $"the market board stopped answering, aborted at {done}/{total}", recon);
  }

  /// <summary>
  /// The round's entry: already in a retainer's sell view -> start now; at the bell
  /// roster -> hop to the first retainer with sell space and start on arrival;
  /// nowhere near a bell -> refuse loudly, naming the walk.
  ///
  /// <para>The game refuses to open the sell panel when a retainer's sell list is
  /// 20/20 (it gates opening the panel, not posting), so recon requires one retainer
  /// with at least one free slot. Because recon never posts, that single slot serves
  /// the whole pass with no mid-run retainer swap.</para>
  ///
  /// <para><b>Refusals along this path leave any Re-Look latch armed.</b> None of the
  /// entry guards (busy task manager, all retainers 20/20, bell-addon grace timeout,
  /// or sell-view failure in <see cref="StartReconRunCore"/>) read a board; the latch
  /// is consumed only once board reading starts, so a retry after refusal still walks
  /// the full bag.</para>
  /// </summary>
  internal void NavigateAndStartReconRun(List<ListableItem> items)
  {
    // Every refusal on this road notifies the player and reports completion/omission/death
    // so the round never stalls waiting on an unreported stage.
    if (items.Count == 0)
    {
      // NOT a death, and this is the one refusal on the road that isn't. An empty
      // work set means every listable decision is still fresh - which is the stage
      // having nothing to do, not the stage failing. The deck's count answers zero
      // on that same fact and the cursor skips the stage silently; this path only
      // exists for the narrow race where the last stale item leaves the bags between
      // the frame that counted it and the press that fired. Halting the round over
      // "there was nothing to do" would make a good night look like a broken one.
      Svc.Chat.Print("[Scrooge] Nothing to scan - every listable item's decision is still fresh.");
      return;
    }
    if (_taskManager.IsBusy)
    {
      Svc.Chat.PrintError("[Scrooge] Another run is still working - wait for it (or /scrooge to check).");
      RunFlow.ReportDied(RunKind.Recon, "another run was still working", run: null);
      return;
    }

    var eval = SpineEvaluator.Evaluate(RetainerSellNav.ListExpected, RetainerSellNav.ReadListState());
    switch (eval.Rung)
    {
      case Spine.Rung.Fire:
        StartReconRunCore(items);
        break;
      case Spine.Rung.SelfNavigate:
        // Inner refusals live inside the hop (all retainers 20/20 vs unreadable roster)
        // and recon reports both so the stage never hangs. A full fleet reports an omission
        // (nothing read or banked; round advances to bell/turn-in), while an unreadable
        // roster reports stage death. Neither starts a run (RunFacts.None).
        if (ReconOmission.Ending(RetainerSellNav.EnqueueToSellView(
              _taskManager,
              RetainerSellNav.ReconAllFull, _ => StartReconRunCore(items))) is { } ending)
          RunFlow.Report(ending);
        break;
      default:
        // Wait through the bell grace window when a retainer summon is transitioning
        // addons so a mid-summon read does not fail while standing at the bell.
        if (GracePlan.ShouldWaitOut(eval, playerPressed: !Plugin.Accountant.RoundActive)
            && SpineGrace.Hold("the retainer bell", GracePlan.PlaceGraceMs,
                 met: () => SpineEvaluator.Evaluate(
                     RetainerSellNav.ListExpected, RetainerSellNav.ReadListState()).Rung
                   is Spine.Rung.Fire or Spine.Rung.SelfNavigate,
                 onReturned: () => NavigateAndStartReconRun(items),
                 onExpired: () => RefuseRecon(eval)))
          break;

        RefuseRecon(eval);
        break;
    }
  }

  /// <summary>Recon's refusal, said once and reported once.</summary>
  private static void RefuseRecon(SpineEvaluation eval)
  {
    Svc.Chat.PrintError($"[Scrooge] {eval.Message}");
    RunFlow.ReportDied(RunKind.Recon, eval.Message, run: null); // refused on the road - no run behind it
  }

  /// <summary>
  /// The run start proper, minus the TaskManager busy guard - callable from the tail
  /// of the sell-view navigation queue (where the manager is by definition busy
  /// running the very task that arrived here). All fail-closed checks stay.
  /// </summary>
  private unsafe void StartReconRunCore(List<ListableItem> items)
  {
    if (items.Count == 0) return;

    if (!LiveGame.IsOpen("RetainerSellList"))
    {
      Svc.Chat.PrintError("[Scrooge] Not in retainer sell view - couldn't reach one. Summon your retainers and retry.");
      RunFlow.ReportDied(RunKind.Recon, "couldn't reach a retainer's sell view", run: null);
      return;
    }

    // Read before mutating any run state - fail closed if the retainer can't be
    // resolved (avoids a half-started run).
    var retainerName = Plugin.Game.ActiveRetainerName();
    if (retainerName == null)
    {
      Svc.Chat.PrintError("[Scrooge] Couldn't read the active retainer - try reopening the sell list.");
      RunFlow.ReportDied(RunKind.Recon, "couldn't read the active retainer", run: null);
      return;
    }

    // Spend the Re-Look latch only once all entry guards pass and board reading is
    // guaranteed to begin; earlier refusals keep the latch armed for the next attempt.
    // The work set was already composed against the latch upstream.
    Plugin.Accountant.Conductor.ConsumeReLookLatch();

    _pricing.ClearState();
    _run.Start(items.Count, RunValueUnit.None, Plugin.Clock.UtcDateTime(), $"Bag Scan {items.Count} items");
    RunCoordinator.Begin(new RunData { Mode = RunMode.Recon });
    _queue = new Queue<ListableItem>(items);

    Plugin.RunLog.SetTotalItems(items.Count);
    // The retainer whose panel we are borrowing. Recon reads the SAME board from
    // whichever retainer it stands at - the market board is not per-retainer - so
    // this is a log-grouping fact, never a scoping one.
    Plugin.RunLog.SetCurrentRetainer(retainerName);

    // Auto-dismiss retainer greeting dialogs.
    LiveActor.SkipChatter(LiveActor.PinchHostQueue, () => _taskManager.IsBusy);

    _taskManager.Enqueue(ReconProcessNext, "ReconProcessNext");
  }

  /// <summary>
  /// Walks the next item: open its context menu, ask for the sell panel, ask the
  /// board, wait for the full board, run the spine, bank, cancel.
  ///
  /// <para><b>Escalating await windows prevent truncated page-1 reads.</b> The
  /// shared ladder holds until the captured board matches the proxy total, because
  /// recon banks its answer for a day and later stages rely on it.</para>
  ///
  /// <para>Pacing between panel opens is the hawk's, unchanged: 100ms after the
  /// context menu, 100ms after Put Up for Sale, then the jittered
  /// <c>GetMBPricesDelayMS</c> that <c>DelayMarketBoard</c> inserts whenever the
  /// item has no cached price - which, on a variant-deduped work set, is every
  /// item. Recon therefore opens panels strictly slower than a hawk run does, and
  /// every gap it opens them across is jittered.</para>
  /// </summary>
  private bool? ReconProcessNext()
  {
    if (_queue == null || _queue.Count == 0)
    {
      // Shared close-up sequence owns resetting sell-view navigation state.
      RetainerSellNav.EnqueueSellViewCloseUp(_taskManager, () => {
        if (!_run.Complete(Plugin.Clock.UtcDateTime())) return true;
        var recon = Plugin.CurrentRun;
        RunCoordinator.Complete(recon);
        Plugin.CurrentRun = null;
        _queue = null;
        // Taskbar flashing is owned by the round completion handler.
        // Recon changed nothing about the market, so there is no write-side event
        // to raise here - no standing book entry, no inventory-scope zombie round
        // (nothing left the bags). The completion exists so the round's cursor
        // moves and the Ledger re-reads the cache rows this pass just banked.
        RunFlow.ReportDone(RunKind.Recon, recon);
        return true;
      });
      return true;
    }

    var item = _queue.Dequeue();

    _taskManager.Enqueue(() => {
      if (Plugin.CurrentRun != null)
        Plugin.CurrentRun.CurrentItem = new PricingItem { ItemId = item.ItemId };
      return true;
    }, $"ReconInitItem_{item.Name}");
    _taskManager.Enqueue(() => RetainerPanelActions.ClickInventoryItem(item), $"ReconClickItem_{item.Name}");
    _taskManager.DelayNext(Pacing.Click());
    _taskManager.Enqueue(RetainerPanelActions.ClickPutUpForSale, $"ReconPutUpForSale_{item.Name}");
    _taskManager.DelayNext(Pacing.Click());
    // Shared board-read ladder waits until the full listing count arrives.
    _pricing.Board.EnqueueBoardRead("Recon", item.Name);
    // SetNewPrice runs the spine, writes the receipt, banks the decision cache row, and cancels the panel.
    _taskManager.Enqueue(_pricing.SetNewPrice, $"ReconSpine_{item.Name}");
    // Pacing between items is provided by the next item's DelayMarketBoard wait.
    _taskManager.Enqueue(() => {
      _run.RecordProgress(1, 0, Plugin.Clock.UtcDateTime());
      return true;
    }, $"ReconBeat_{item.Name}");
    _taskManager.Enqueue(ReconProcessNext, "ReconProcessNext");

    return true;
  }
}
