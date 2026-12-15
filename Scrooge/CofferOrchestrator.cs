using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Scrooge.Windows;
using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Round-context Venture Coffer rider: opens all Venture Coffers in the player's bags at
/// the front of the melt stage (the last unoccupied stop before the bell) so unlocked
/// yields and dyes are present in the bags when the bell stage scans and composes rows.
///
/// <para>Operates as a rider rather than a separate Round stage
/// (<see cref="AccountantWindow"/> invokes it at the start of the melt stage; standalone
/// manual desynth never opens coffers). TaskManager-driven like
/// <see cref="DesynthOrchestrator"/>, delegating pure identity, slot-guard, and
/// set-diff attribution to <see cref="CofferLogic"/>.</para>
/// </summary>
internal sealed class CofferOrchestrator : IDisposable
{
  /// <summary>
  /// Expected state before opening coffers: player must be unoccupied. Known retainer windows
  /// are closed by the melt stage fire before this runs; any remaining occupancy causes an
  /// explicit refusal while still letting the melt stage proceed.
  /// </summary>
  internal static readonly ExpectedState OpenExpected = new("open coffers",
    new SpineExpectation(Spine.Facet.Occupancy, "to be un-occupied", Spine.Rung.Refuse));

  /// <summary>Reads the rider's expected-state facet from live game sensors.</summary>
  private static List<FacetReading> ReadOpenState() => new()
  {
    SpineSensors.Unoccupied(),
  };

  /// <summary>Base inter-open delay (ms). Conservative: coffers have a short use
  /// lockout and a server round trip; a stack opens politely, never machine-gun.</summary>
  private const int InterOpenBaseMs = 1500;

  private readonly TaskManager _taskManager;
  private readonly Random _random = new();

  private Action? _onComplete;
  private int _opened;
  private Dictionary<(uint ItemId, bool Hq), int> _riderBefore = new();

  /// <summary>
  /// Shared run lifecycle with terminal latch ensuring EndRider and CloseRiderAborted
  /// cannot both fire the melt handoff.
  /// </summary>
  private readonly RunLifecycle _run = new(TimeSpan.FromSeconds(45));

  /// <summary>The lifecycle, for the round's rail and the completion summary.</summary>
  internal RunLifecycle Run => _run;

  /// <summary>True while the rider is opening coffers.</summary>
  internal bool IsRunning => _run.IsRunning;

  /// <summary>
  /// Watchdog detecting if TaskManager clears its queue on timeout without callback.
  /// Teardown delegates to <see cref="QueueWedgeWatchdog"/> and still hands off to the melt
  /// stage so a stalled coffer loop never stalls the Round.
  /// </summary>
  private readonly QueueWedgeWatchdog _wedge;

  internal CofferOrchestrator()
  {
    _taskManager = new TaskManager
    {
      TimeLimitMS = 15000,
      AbortOnTimeout = true,
    };
    // Read lifecycle state directly so watchdog aborts and completion stay mutually exclusive.
    _wedge = new QueueWedgeWatchdog(
      isLive: () => _run.IsRunning,
      isBusy: () => _taskManager.IsBusy,
      onWedged: () =>
      {
        Svc.Chat.PrintError(
          "[Scrooge] Coffer rider stalled (task queue died) - stopping. Any coffers left are untouched; open them by hand or re-run the round.");
        CloseRiderAborted("watchdog: task queue died", stalled: true);
      });
  }

  public void Dispose()
  {
    _taskManager.Abort();
    _wedge.Disarm();
  }

  /// <summary>
  /// Opens all Venture Coffers in bags, then invokes <paramref name="onComplete"/> exactly
  /// once (whether coffers opened, none existed, or the rider aborted mid-loop) so the melt
  /// stage always proceeds after any unlocked items land.
  /// </summary>
  internal unsafe void OpenAllForRound(Action onComplete)
  {
    // Config escape hatch (default on). Off -> the rider is inert; the melt proceeds.
    if (!Plugin.Configuration.OpenVentureCoffers)
    {
      onComplete();
      return;
    }

    if (IsRunning || _taskManager.IsBusy)
    {
      // Something is already running; don't stack. Hand straight on.
      onComplete();
      return;
    }

    int cofferQty = CoffersInBags();
    if (cofferQty == 0)
    {
      onComplete(); // nothing to open - stay silent, proceed to the melt
      return;
    }

    // Melt stage entry clears known occupancy; any remaining occupancy is an external blocker.
    var eval = SpineEvaluator.Evaluate(OpenExpected, ReadOpenState());
    if (!eval.CanFire)
    {
      Svc.Chat.PrintError($"[Scrooge] {eval.Message} Coffers left unopened; Desynth continues.");
      onComplete();
      return;
    }

    // Free-slot guard: opening against a near-full inventory risks a lost item or a
    // stuck state (mirrors the melt's MinFreeInventorySlots precedent).
    int freeSlots = Bags.FreeSlots(Plugin.Game.Bag);
    if (!CofferLogic.CanOpen(freeSlots))
    {
      Svc.Chat.PrintError(
        $"[Scrooge] {freeSlots} free inventory slot(s) - need at least {CofferLogic.MinFreeInventorySlots} "
        + "before opening Venture Coffers (the unlocked item needs somewhere to land). Coffers left unopened; Desynth continues.");
      onComplete();
      return;
    }

    _onComplete = onComplete;
    _opened = 0;
    _riderBefore = SnapshotBags();
    LastRiderGains = [];

    _run.Start(cofferQty, RunValueUnit.None, Plugin.Clock.UtcDateTime(),
      $"Open {cofferQty} Venture Coffer{(cofferQty == 1 ? "" : "s")}");
    RunCoordinator.Begin(new RunData { Mode = RunMode.Coffer });
    Plugin.RunLog.SetCurrentRetainer("Venture Coffers");
    Plugin.RunLog.SetTotalItems(cofferQty);

    _wedge.Arm();

    _taskManager.Enqueue(OpenNext, "CofferOpenNext");
  }

  /// <summary>
  /// Per-coffer chain head. Re-scans coffers (the stack decrements each open),
  /// re-checks the guards, uses one coffer, waits for the yield to land, narrates
  /// it, then paces before the next.
  /// </summary>
  private unsafe bool? OpenNext()
  {
    if (!IsRunning) return true;

    int cofferQty = CoffersInBags();
    if (cofferQty == 0)
    {
      EndRider();
      return true;
    }

    // Re-gate every open: the world can change under a multi-second loop.
    var eval = SpineEvaluator.Evaluate(OpenExpected, ReadOpenState());
    if (!eval.CanFire)
    {
      Svc.Chat.PrintError($"[Scrooge] {eval.Message} Stopping the coffer rider at {_opened} opened.");
      CloseRiderAborted(eval.Message);
      return true;
    }

    int freeSlots = Bags.FreeSlots(Plugin.Game.Bag);
    if (!CofferLogic.CanOpen(freeSlots))
    {
      Svc.Chat.PrintError(
        $"[Scrooge] Down to {freeSlots} free slot(s) - stopping the coffer rider at {_opened} opened before an item is lost.");
      CloseRiderAborted($"inventory nearly full ({freeSlots} free)");
      return true;
    }

    var before = SnapshotBags();
    int cofferQtyBefore = cofferQty;

    _taskManager.Enqueue(() => { UseOneCoffer(); return true; }, "CofferUse");

    // Small "the game reacts" beat, then wait for both the coffer drop and the unlocked
    // yield to land in bags before narrating. Bounded by the shared server ceiling.
    _taskManager.DelayNext(Jitter(600, 150));
    _taskManager.Enqueue(WaitForOpen(before, cofferQtyBefore, Plugin.Configuration.ServerRoundTripCeilingMs), "CofferWaitOpen");
    _taskManager.Enqueue(() => { NarrateOpen(before); return true; }, "CofferNarrate");

    // Polite inter-open pacing, then the next coffer.
    _taskManager.DelayNext(Jitter(InterOpenBaseMs, 500));
    _taskManager.Enqueue(OpenNext, "CofferOpenNext");
    return true;
  }

  /// <summary>Uses one Venture Coffer via the inventory-context item-use path.</summary>
  private static void UseOneCoffer() => LiveActor.UseItem(CofferLogic.VentureCofferItemId);

  /// <summary>
  /// Polls until the coffer count drops below <paramref name="cofferQtyBefore"/> AND a
  /// positive bag gain appears (handling split remove/add inventory packets), bounded by a
  /// short post-drop grace window and the overall <paramref name="timeoutMs"/> ceiling.
  /// </summary>
  private Func<bool?> WaitForOpen(
    Dictionary<(uint ItemId, bool Hq), int> before, int cofferQtyBefore, int timeoutMs)
  {
    long? deadline = null;
    long? dropGraceDeadline = null;
    return () =>
    {
      var now = Plugin.Clock.NowMs;
      deadline ??= now + timeoutMs;

      var dropped = CoffersInBags() < cofferQtyBefore;
      if (dropped)
        dropGraceDeadline ??= now + CofferLogic.YieldGraceAfterDropMs;

      var yieldLanded = dropped && CofferLogic.NewItems(before, SnapshotBags()).Count > 0;
      return CofferLogic.WaitSettled(dropped, yieldLanded, now, deadline.Value, dropGraceDeadline);
    };
  }

  /// <summary>
  /// Attributes the just-opened coffer's yield by diffing the bags around the open
  /// and narrates it. Honest fallback: an empty or ambiguous per-open diff (lag, or
  /// the yield stacked in a way the poll missed) narrates a plain "coffer opened" -
  /// the end summary's rider-wide diff still reports everything that appeared.
  /// </summary>
  private void NarrateOpen(Dictionary<(uint ItemId, bool Hq), int> before)
  {
    _opened++;
    _run.RecordProgress(1, 0, Plugin.Clock.UtcDateTime()); // one coffer opened; the rider earns no gil
    Plugin.RunLog.IncrementProcessed();

    var after = SnapshotBags();
    var gained = CofferLogic.NewItems(before, after);

    if (gained.Count == 1)
    {
      var y = gained[0];
      var name = GilTracker.GetItemName(y.ItemId);
      var qty = y.Qty > 1 ? $"{y.Qty}x " : "";
      Plugin.RunLog.AddEntry(ItemOutcome.Unlocked, Format.Hq(name, y.IsHq),
        $"unlocked {qty}from a Venture Coffer");
    }
    else if (gained.Count > 1)
    {
      // More than one new item appeared in the window (a stacked yield, or two
      // things landing together) - name them all, honestly, on one entry.
      var parts = new List<string>();
      foreach (var y in gained)
        parts.Add($"{(y.Qty > 1 ? y.Qty + "x " : "")}{Format.Hq(GilTracker.GetItemName(y.ItemId), y.IsHq)}");
      Plugin.RunLog.AddEntry(ItemOutcome.Unlocked, "Venture Coffer",
        "unlocked " + string.Join(", ", parts));
    }
    else
    {
      // Yield not seen in time - honest per-open line; the end summary catches it.
      Plugin.RunLog.AddEntry(ItemOutcome.Unlocked, "Venture Coffer",
        "opened (yield not detected in time - see the run summary)");
    }
  }

  /// <summary>
  /// Rider-wide bag diff of items unlocked during this run, refreshed on both normal
  /// completion and early abort so Round admission lets partial coffer gains ride the bell.
  /// </summary>
  internal List<(uint ItemId, bool IsHq)> LastRiderGains { get; private set; } = [];

  /// <summary>The rider-wide diff, banked for <see cref="LastRiderGains"/>' readers.</summary>
  private List<CofferYield> BankRiderGains()
  {
    var allNew = CofferLogic.NewItems(_riderBefore, SnapshotBags());
    var gains = new List<(uint ItemId, bool IsHq)>(allNew.Count);
    foreach (var y in allNew) gains.Add((y.ItemId, y.IsHq));
    LastRiderGains = gains;
    return allNew;
  }

  /// <summary>Normal completion: banks rider gains, closes the run log, and hands off to melt.</summary>

  private void EndRider()
  {
    // The terminal latch at the completion funnel: the rider's handoff must fire
    // exactly once, and this is where a natural end claims it.
    if (!_run.Complete(Plugin.Clock.UtcDateTime())) return;
    var allNew = BankRiderGains();
    int itemCount = 0;
    foreach (var y in allNew) itemCount += y.Qty;

    var rider = Plugin.CurrentRun;
    rider?.AddRunEntry(RunEvent.Summary,
      $"{_opened} coffer{(_opened == 1 ? "" : "s")} -> {itemCount} item{(itemCount == 1 ? "" : "s")} unlocked");

    _wedge.Disarm();
    RunCoordinator.Complete(rider);
    Plugin.CurrentRun = null;
    Svc.Chat.Print($"[Scrooge] Opened {_opened} Venture Coffer{(_opened == 1 ? "" : "s")}.");

    // The bags changed - the Ledger must re-route before anything reads them.
    // Coffer maps to NO round stage (see FlowPlan.StageOf), so this can only ever
    // refresh; the melt's own run still owns the stage.
    RunFlow.ReportDone(RunKind.Coffer, rider);
    Handoff();
  }

  /// <summary>
  /// Shared early-abort path: closes the run log, drops busy state, banks partial gains,
  /// and hands off to the melt so an aborted coffer loop never swallows the Round.
  /// </summary>
  private void CloseRiderAborted(string reason, bool stalled = false)
  {
    // Read liveness before the terminal transition so duplicate abort paths cannot
    // overwrite the Round's halt banner with a stale reason.
    var wasLive = _run.IsRunning;
    var now = Plugin.Clock.UtcDateTime();
    if (stalled) _run.Stall(now); else _run.Cancel(now);
    // The abort still banks what the opens produced - a bags-full halt half way
    // through is the ordinary way a big pull ends, and its items are no less real.
    BankRiderGains();
    _wedge.Disarm();
    RunData? rider = null;
    if (Plugin.CurrentRun?.Mode == RunMode.Coffer)
    {
      rider = Plugin.CurrentRun;
      RunCoordinator.Cancel(rider);
      Plugin.CurrentRun = null;
    }
    if (wasLive)
      RunFlow.ReportDied(RunKind.Coffer, reason, rider);
    Handoff();
  }

  /// <summary>
  /// External cancel for Round Abandon: stops the rider without handing off to melt
  /// (unlike <see cref="CloseRiderAborted"/>, which hands off during a live Round).
  /// </summary>
  internal void Abort(string reason)
  {
    _onComplete = null; // drop the melt continuation because the Round itself is ending
    _taskManager.Abort();
    CloseRiderAborted(reason);
  }

  /// <summary>Invokes the stored continuation (the melt's fire) exactly once.</summary>
  private void Handoff()
  {
    var cont = _onComplete;
    _onComplete = null;
    cont?.Invoke();
  }

  private int Jitter(int baseMs, int band) => Pacing.Jitter(_random, baseMs, band);

  // --- Bag helpers (the four main inventory pages, walked by Bags) ---

  /// <summary>
  /// Total quantity of Venture Coffers across the four main bags - the deck reads
  /// this to ARM the melt stage (coffers in the bags are hidden routable inventory,
  /// so the stage has work even with zero rows). Cache it on a refresh; it walks
  /// four containers.
  /// </summary>
  internal static int CoffersInBags()
    => Bags.TotalQuantityWhere(Plugin.Game.Bag, CofferLogic.IsVentureCoffer);

  /// <summary>
  /// Snapshots the bags as (itemId, HQ) -&gt; total quantity, for the set-diff
  /// attribution. Only the four main pages - coffer yields land here.
  /// </summary>
  private static Dictionary<(uint ItemId, bool Hq), int> SnapshotBags()
    => Bags.Totals(Plugin.Game.Bag);
}
