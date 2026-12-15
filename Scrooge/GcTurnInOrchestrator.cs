using ECommons;
using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using Scrooge.Windows;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// GC Expert Delivery turn-in executor. Consumes the approved Turn In checklist while
/// standing at the GC personnel officer with the Expert Delivery tab open.
///
/// <para>Walks the displayed list top-down rather than following a fixed queue order so
/// in-flight list rebuilds and reload frames cannot mis-click rows. Every delivery fails
/// closed: the reward dialog must name the clicked item, the seal wallet must increase,
/// unapproved HQ offers select No, and finishing a scan reports any missing approved items.</para>
/// </summary>
internal sealed class GcTurnInOrchestrator
{
  private readonly TaskManager _taskManager;
  private readonly System.Random _random = new();

  // The checklist: approved entries by item id, ticked off as deliveries
  // verify. _passedOver = ids we deliberately walk past for the rest of
  // the run (HQ row offered, no HQ approval).
  private Dictionary<uint, List<GcTurnInItem>>? _approved;
  private readonly HashSet<uint> _passedOver = [];
  private int _remaining;
  private bool _pendingHqDelivery;

  private uint _sealsBefore;
  private int _itemsUntilLongPause;

  /// <summary>
  /// Declared expected state (spine): player must have the GC Expert Delivery window open.
  /// Rounds offer <see cref="PortPlan"/> teleports on click, while <see cref="StartRun"/>
  /// refuses until the player reaches the counter and opens the window.
  /// </summary>
  internal static readonly ExpectedState TurnInExpected = new("turn in",
    new SpineExpectation(Spine.Facet.Place, "to be at your GC's Expert Delivery", Spine.Rung.PortOnClick));

  /// <summary>
  /// Reports turn-in door refusals. Flow-fired auto-starts must report
  /// <see cref="RunFlow.ReportDied"/> via <see cref="GracePlan.ShouldReport"/> so an
  /// unsatisfied expectation halts the Round rather than skipping silently; direct manual
  /// starts print the chat error only.
  /// </summary>
  private static void RefuseTurnIn(SpineEvaluation eval, bool playerPressed)
  {
    Svc.Chat.PrintError($"[Scrooge] {eval.Message} (open it at the personnel officer)");
    if (GracePlan.ShouldReport(playerPressed))
      RunFlow.ReportDied(RunKind.TurnIn, eval.Message, run: null); // refused at the door - no run, nothing turned in
  }

  private static System.Collections.Generic.List<FacetReading> ReadTurnInState() => new()
  {
    SpineSensors.AtExpertDelivery(),
  };

  /// <summary>
  /// Shared run-host lifecycle tracking state, item progress, seal totals, ETA, and stall timeout.
  /// </summary>
  private readonly RunLifecycle _run = new(System.TimeSpan.FromSeconds(30));

  internal bool IsRunning => _run.IsRunning;

  /// <summary>The live run, for the standard progress readout (see RunHostRender).</summary>
  internal RunLifecycle Run => _run;

  /// <summary>The plan's wallet-fit count at launch, for the completion line's honesty clause.</summary>
  private int? _plannedFits;

  /// <summary>
  /// Wedge watchdog. A task timeout clears the queue inside ECommons without
  /// notifying us - a live run over an idle task manager is exactly that state and
  /// nothing else. Stall the run (fail closed) so it can't jam StartRun (and the
  /// Cancel button) until a manual cancel. The predicate and the framework plumbing
  /// are <see cref="QueueWedgeWatchdog"/>'s; the turn-in keeps only its own outcome.
  /// </summary>
  private readonly QueueWedgeWatchdog _wedge;

  public GcTurnInOrchestrator()
  {
    _taskManager = new TaskManager
    {
      TimeLimitMS = 10000,
      AbortOnTimeout = true,
    };
    _wedge = new QueueWedgeWatchdog(
      isLive: () => _run.IsRunning,
      isBusy: () => _taskManager.IsBusy,
      onWedged: () => FinishState(RunState.Stalled, "timed out (the game stopped responding)"));
  }

  /// <summary>
  /// External cancel (Cancel button, plugin dispose). Never call from inside
  /// a task - tasks end their run via FinishState and a return value instead
  /// (the LegacyTaskManager abort invariant).
  /// </summary>
  internal void Abort()
  {
    _taskManager.Abort();
    FinishState(RunState.Cancelled, "cancelled");
  }

  /// <summary>
  /// Fail-closed teardown: drives the lifecycle to a terminal state and cleans up
  /// every resource the run holds, on EVERY exit path. Safe from inside a task -
  /// it never touches the task manager. Already-queued follow-ups no-op on the
  /// IsRunning guard at their top. A watchdog Stall may have ended the run before
  /// this call, in which case only the cleanup runs (once). Non-complete finishes
  /// close a still-open reward dialog so an abort never leaves the game mid-prompt.
  /// </summary>
  private unsafe void FinishState(RunState outcome, string how)
  {
    _approved = null;
    _passedOver.Clear();
    var now = Plugin.Clock.UtcDateTime();
    var justEnded = _run.IsRunning
      && (outcome == RunState.Complete ? _run.Complete(now)
          : outcome == RunState.Stalled ? _run.Stall(now)
          : _run.Cancel(now));
    if (justEnded)
    {
      _wedge.Disarm();
      if (outcome != RunState.Complete)
        LiveActor.CloseRewardDialog();

      // Close out the run log only when CurrentRun is our GC run, preserving any
      // concurrent pinch/hawk run log; capture churn before clearing for RunFacts.
      RunData? churn = null;
      if (Plugin.CurrentRun?.Mode == RunMode.Gc)
      {
        churn = Plugin.CurrentRun;
        if (outcome == RunState.Complete)
        {
          churn.AddRunEntry(RunEvent.Summary, $"{_run.Value:N0} seals earned");
          RunCoordinator.Complete(churn);
        }
        else
        {
          if (_run.Value > 0)
            churn.AddRunEntry(RunEvent.Summary, $"{_run.Value:N0} seals earned");
          RunCoordinator.Cancel(churn);
        }
        Plugin.CurrentRun = null;
      }

      var beatThePlan = outcome == RunState.Complete
        && _plannedFits is int planned && _run.Done > planned
          ? $" (the plan expected ~{planned} to fit your seal wallet - you made room mid-run)"
          : "";
      Svc.Chat.Print($"[Scrooge] Turn-in run {how}: {_run.Done} items, {_run.Value:N0} seals.{beatThePlan}");
      _plannedFits = null;

      // A non-complete outcome passes the orchestrator's failure reason to the halt banner.
      if (outcome == RunState.Complete)
        RunFlow.ReportDone(RunKind.TurnIn, churn);
      else
        RunFlow.ReportDied(RunKind.TurnIn, how, churn);
    }
  }

  /// <summary>
  /// Entry point. Requires the Expert Delivery tab of the GC supply window
  /// to be open (the routing window's Churn button checks the same thing).
  /// </summary>
  internal unsafe void StartRun(List<GcTurnInItem> items, int? plannedFits = null)
  {
    if (_taskManager.IsBusy || IsRunning || items.Count == 0)
      return;

    // Retained so the completion line can explain when mid-run seal spending allowed more
    // deliveries than the initial wallet fit estimate.
    _plannedFits = plannedFits;

    // Read ONCE, up top: the same fact decides whether the refusal waits, and whether
    // it reports. Asking twice is how a stage ends up graced as auto-fired and then
    // reported as player-pressed.
    var playerPressed = !Plugin.Accountant.RoundActive;

    var eval = SpineEvaluator.Evaluate(TurnInExpected, ReadTurnInState());
    if (!eval.CanFire)
    {
      // Stage-boundary grace: during an active Round, wait briefly for a closing prior
      // stage before reporting a location refusal.
      if (GracePlan.ShouldWaitOut(eval, playerPressed)
          && SpineGrace.Hold("the Expert Delivery window", GracePlan.AutoFireGraceMs,
               met: () => SpineEvaluator.Evaluate(TurnInExpected, ReadTurnInState()).CanFire,
               onReturned: () => StartRun(items),
               onExpired: () => RefuseTurnIn(eval, playerPressed)))
        return;

      RefuseTurnIn(eval, playerPressed);
      return;
    }

    if (Plugin.Game.CompanySeals() is not { } seals)
    {
      // The same hole one line further down: an auto-fired stage that cannot read the
      // wallet is a stage that did nothing, and the round had already marked it done.
      Svc.Chat.PrintError("[Scrooge] Couldn't read your seal wallet - not starting.");
      if (GracePlan.ShouldReport(playerPressed))
        RunFlow.ReportDied(RunKind.TurnIn, "couldn't read the seal wallet", run: null);
      return;
    }

    _approved = [];
    foreach (var it in items)
    {
      if (!_approved.TryGetValue(it.ItemId, out var list))
        _approved[it.ItemId] = list = [];
      list.Add(it);
    }
    _remaining = items.Count;
    _passedOver.Clear();
    _itemsUntilLongPause = _random.Next(8, 16);
    _run.Start(items.Count, RunValueUnit.Seals, Plugin.Clock.UtcDateTime(), $"Turn in {items.Count} items");
    _wedge.Arm();

    // Run log records per-item deliveries and summary; RunLifecycle owns seal/ETA/stall state.
    RunCoordinator.Begin(new RunData { Mode = RunMode.Gc });
    Plugin.RunLog.SetCurrentRetainer("Grand Company");
    Plugin.RunLog.SetTotalItems(items.Count);

    Svc.Chat.Print($"[Scrooge] Turning in {items.Count} items ({seals.Current:N0}/{seals.Max:N0} seals).");
    _taskManager.Enqueue(ProcessNext, "GcProcessNext");
  }

  /// <summary>
  /// One delivery per pass: scan the DISPLAYED list top-down, click the
  /// first row still on the checklist, hand off to the reward-dialog
  /// steps. No checklist row in a loaded list = the run is done.
  /// </summary>
  private unsafe bool? ProcessNext()
  {
    if (!IsRunning)
      return true; // run ended from an earlier task - queued follow-ups no-op

    if (_approved == null || _remaining == 0)
    {
      FinishState(RunState.Complete, "complete");
      return true;
    }

    if (!LiveGame.TryGetReadyWindow("GrandCompanySupplyList", out var addon))
      return false; // false = keep polling until timeout (null would signal ABORT)

    // The displayed list rebuilds after each delivery; keep polling while reloading so
    // transient loading frames never read as missing items.
    if (!LiveGame.TryReadSupplyList(addon, out var entries))
      return false;

    var displayedIds = new uint[entries.Length];
    for (var i = 0; i < entries.Length; i++)
      displayedIds[i] = entries[i].ItemId;

    if (!GcTurnInSelection.HasApprovedRow(displayedIds, _approved, _passedOver))
    {
      // Loaded list, no checklist rows left - done. Anything unticked never
      // appeared (filtered out, already gone, or ineligible) - say so.
      FinishState(RunState.Complete, _remaining > 0
        ? $"complete - {_remaining} approved {(_remaining == 1 ? "item" : "items")} never appeared in the delivery list"
        : "complete");
      return true;
    }

    // Read the seal wallet before scanning rows so heavier overflowing items can be
    // walked past in favor of smaller approved items that still fit under the cap.
    if (Plugin.Game.CompanySeals() is not { } seals)
    {
      FinishState(RunState.Cancelled, "aborted (seal wallet unreadable mid-run)");
      return true;
    }

    var pick = GcTurnInSelection.PickNextFitting(displayedIds, _approved, _passedOver, seals.Current, seals.Max);
    if (pick.Item == null)
    {
      // WalletHalt.Marker is the phrase that makes this halt RECOGNIZABLE to the flow,
      // which re-offers the stage once the wallet has room again. Composed from the
      // constant so the writer and the recognizer cannot drift apart.
      FinishState(RunState.Cancelled, $"stopped - {WalletHalt.Marker} ({seals.Current:N0}/{seals.Max:N0}), {_remaining} items left");
      return true;
    }

    var index = pick.Index;
    var item = pick.Item;
    _sealsBefore = seals.Current;
    _pendingHqDelivery = false;

    // Select the display row -> pops the reward dialog. The trailing zero
    // AtkValue matches the event signature the game expects.
    LiveActor.SelectSupplyRow(addon, index);

    _taskManager.Enqueue(() => ConfirmReward(item), $"GcConfirm_{item.Name}");
    _taskManager.DelayNext(Jitter(350, 150));
    _taskManager.Enqueue(() => VerifyAndAdvance(item), $"GcVerify_{item.Name}");

    // Inter-item beat - humanized base + jitter, plus an occasional longer
    // pause, mirroring the desynth orchestrator's pacing grammar.
    var interItemMs = Jitter(900, 400);
    if (--_itemsUntilLongPause <= 0)
    {
      interItemMs += _random.Next(3000, 8001);
      _itemsUntilLongPause = _random.Next(8, 16);
    }
    _taskManager.DelayNext(interItemMs);
    _taskManager.Enqueue(ProcessNext, "GcProcessNext");
    return true;
  }

  /// <summary>Base +- uniform jitter, floored at 1ms (the shared pacing helper).</summary>
  private int Jitter(int baseMs, int band) => Pacing.Jitter(_random, baseMs, band);

  /// <summary>Outcome of an HQ-confirm check: no dialog, answered Yes, or refused.</summary>
  private enum HqAnswer { None, AnsweredYes, PassedOver }

  /// <summary>
  /// Answers the HQ confirmation dialog wherever it surfaces in the flow (row-select can
  /// open it modally before the reward dialog). Approves only if an HQ copy is on the
  /// checklist; otherwise declines and passes over that item ID for the rest of the run.
  /// </summary>
  private unsafe HqAnswer AnswerHqConfirm(GcTurnInItem item)
  {
    if (!LiveGame.TryGetReadyWindow("SelectYesno", out var yesno))
      return HqAnswer.None;

    var approvedHq = _approved?.GetValueOrDefault(item.ItemId)?.Find(e => e.IsHq);
    if (approvedHq != null)
    {
      if (Plugin.Game.CompanySeals() is { } seals
          && GcTurnInSelection.FitsHqConfirm(approvedHq, seals.Current, seals.Max))
      {
        _pendingHqDelivery = true;
        LiveActor.AnswerYesno(yesno, yes: true);
        return HqAnswer.AnsweredYes;
      }

      LiveActor.AnswerYesno(yesno, yes: false);
      LiveActor.CloseRewardDialog();
      _passedOver.Add(item.ItemId);
      Svc.Chat.Print($"[Scrooge] Passed over {item.Name} HQ - its {approvedHq.SealReward:N0} seals would overflow your seal wallet.");
      return HqAnswer.PassedOver;
    }

    LiveActor.AnswerYesno(yesno, yes: false);
    LiveActor.CloseRewardDialog();
    _passedOver.Add(item.ItemId);
    Svc.Chat.Print($"[Scrooge] Passed over {item.Name} - the list offered the HQ copy but only the NQ one was approved.");
    return HqAnswer.PassedOver;
  }

  /// <summary>
  /// The reward dialog is up - verify it shows the item we clicked before
  /// touching Deliver. A mismatch means the list event did something we
  /// didn't intend, and the only safe move is a full stop.
  /// </summary>
  private unsafe bool? ConfirmReward(GcTurnInItem item)
  {
    if (!IsRunning)
      return true;

    // The HQ confirm can pop on row-select and modally block the reward
    // dialog - answer it here or the poll below times the run out.
    if (AnswerHqConfirm(item) == HqAnswer.PassedOver)
      return true; // skipped; the queued ProcessNext moves on

    if (!LiveGame.TryGetReadyWindow("GrandCompanySupplyReward", out var addon))
      return false; // false = keep polling until timeout (null would signal ABORT)

    if (!LiveGame.RewardDialogShows(addon, item.Name))
    {
      // Evidence before the abort: what DID the dialog say? Settles whether
      // the wrong row was clicked (different item's strings) or the dialog
      // doesn't carry names in AtkValues at all (RetainerTaskResult disease).
      DumpAddonStrings("GrandCompanySupplyReward", LiveGame.AddonStrings(addon));
      LiveActor.CloseWindow(addon);
      FinishState(RunState.Cancelled, $"ABORTED - reward dialog didn't show {item.Name}. Nothing delivered for it");
      return true;
    }

    LiveActor.Deliver(addon);
    return true;
  }

  /// <summary>Dumps every non-empty string AtkValue of an addon (mismatch evidence), as the Viewer read them.</summary>
  private static void DumpAddonStrings(string name, List<(int Index, string Text)> strings)
  {
    var sb = new System.Text.StringBuilder($"[GcTurnIn] {name} strings: ");
    foreach (var (i, text) in strings)
      sb.Append($"[{i}]={text} ");
    Svc.Log.Info(sb.ToString());
  }

  /// <summary>
  /// Post-Deliver bookkeeping: the wallet must have grown. No growth after
  /// the retry window = the hand-in didn't happen - stop rather than churn
  /// blind (a stuck dialog or a full wallet both land here).
  /// </summary>
  private unsafe bool? VerifyAndAdvance(GcTurnInItem item)
  {
    if (!IsRunning)
      return true;

    // The HQ confirm normally fires on row-select (handled in
    // ConfirmReward), but answer it here too if it surfaces late.
    if (AnswerHqConfirm(item) == HqAnswer.PassedOver)
      return true;

    if (Plugin.Game.CompanySeals() is not { } seals)
    {
      FinishState(RunState.Cancelled, "aborted (seal wallet unreadable mid-run)");
      return true;
    }

    if (seals.Current <= _sealsBefore)
      return false; // not landed yet - keep polling (seals lag the Deliver packet)

    // One delivery landed: advance done + accrue the seal delta, resetting the
    // stall watchdog. The lifecycle owns the progress/value/ETA bookkeeping now.
    var sealDelta = seals.Current - _sealsBefore;
    _run.RecordProgress(1, sealDelta, Plugin.Clock.UtcDateTime());

    // Mirror the delivery into the run log.
    Plugin.RunLog.AddEntry(ItemOutcome.TurnedIn, item.Name, $"turned in for {sealDelta:N0} seals");
    Plugin.RunLog.IncrementProcessed();

    // V20: stamp the standing routing receipt - the item's Gc exit executed.
    RoutingReceiptStamp.Executed(item.ItemId, item.IsHq, "TurnedIn");

    var delivered = TickOff(item.ItemId);
    var deliveredIsHq = delivered?.IsHq ?? (_pendingHqDelivery || item.IsHq);
    try { GilStorage.ConsumePullIntent(item.ItemId, deliveredIsHq, nameof(StandingAction.Gc)); }
    catch (System.Exception ex) { Svc.Log.Warning($"[GcTurnIn] Pull intent not consumed for {item.ItemId}: {ex.Message}"); }
    return true;
  }

  /// <summary>
  /// Removes and returns one checklist entry for a delivered id - the HQ entry when the
  /// HQ confirm fired, otherwise an NQ entry first (an unconfirmed delivery
  /// is an NQ trade).
  /// </summary>
  private GcTurnInItem? TickOff(uint itemId)
  {
    if (_approved?.GetValueOrDefault(itemId) is not { Count: > 0 } list)
      return null;
    var entry = _pendingHqDelivery
      ? list.Find(e => e.IsHq) ?? list[0]
      : list.Find(e => !e.IsHq) ?? list[0];
    list.Remove(entry);
    _remaining--;
    return entry;
  }

  /// <summary>The supply window open and ready on its Expert Delivery tab (<see cref="Rounds.RoundLocation.AtExpertDelivery"/>, over the live Viewer).</summary>
  internal static bool AtExpertDelivery() => Rounds.RoundLocation.AtExpertDelivery(Plugin.Game);
}
