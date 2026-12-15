using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Recording;

/// <summary>
/// THE ACTOR, RECORDED: an <see cref="IActor"/> over the real one that
/// writes every act the Round asked for, with its arguments and its answer, into the Round's
/// capsule - door <c>actor</c>. The Round branches on the Actor's answers mid-stage (travel,
/// the bell reach, the ask write and the panel close answer whether they happened; the
/// occupancy clear proceeds or refuses; the coffers hand back what the openings added), so a
/// replay's Actor has to give back exactly what this one recorded.
///
/// <para><b>When</b>: each act asks the real Actor exactly once, and is recorded after it
/// answers. An act that answers through a callback - the occupancy clear, the coffers - is
/// recorded when the real Actor calls back, before the caller's callback runs, so the answer
/// is on disk before any of its consequences (the completion recorder's precedent). An act
/// that throws is not recorded, and its exception reaches the caller unchanged.</para>
///
/// <para><b>What</b> (payloads; every argument in a serializable form, no pointers):
/// <c>start-pinch</c> <c>{}</c>; <c>start-recon</c> <c>{bypassFreshness}</c>;
/// <c>clear-occupancy</c> <c>{action, proceeded, refusal}</c>; <c>open-coffers</c>
/// <c>{gains: [{itemId, isHq}]}</c>; <c>open-salvage</c> <c>{}</c>; <c>reach-for-bell</c>
/// <c>{answer}</c>; <c>stop-stage</c> <c>{stage, meltStaged, reason}</c>;
/// <c>start-standing-batch</c> <c>{batch: [{rowKey, action}], answer}</c> (each standing item
/// by its lane key, <see cref="BoardKeys.Listed(PricingItem)"/>, as the choices save it);
/// <c>start-bell-run</c> <c>{items}</c>; <c>start-turn-in</c> <c>{items, plannedFits}</c>;
/// <c>start-melt</c> <c>{items, allEligibleSelected}</c>; <c>travel</c>
/// <c>{destination, answer}</c>; <c>write-ask</c> <c>{price, answer}</c>; <c>close-panel</c>
/// <c>{confirm, answer}</c>; <c>cancel-panel-after-throw</c> <c>{}</c>. The item lists are the
/// plain rows, saved whole, as a melt choice saves its rows.</para>
///
/// <para><b><see cref="Busy"/> is a per-frame read</b>, so it is recorded the Viewer's way -
/// only when it changes (<see cref="AnswerWatch{T}"/>: <c>busy</c>, the bool), the first read
/// in a capsule always.</para>
///
/// <para><b>The raw acts stay unrecorded</b>: <c>LiveActor</c>'s static members (using an item,
/// the window clicks, the listeners) are what the executors do behind a stage, and a replay
/// never runs an executor, so they are not on the interface and never pass through here.</para>
///
/// <para>Live it is <c>Plugin.Actor</c>, installed once over the one <c>LiveActor</c>. With no
/// capsule open each act asks the real Actor and hands back its answer after one check (the
/// callbacks of the clear and the coffers are handed through unwrapped, as the network hands
/// back the transport's own task); a
/// fault while recording goes to the capsule's fault path (<see cref="CapsuleWrites"/>), never
/// to the caller. Dalamud-free and linked into the tests.</para>
/// </summary>
internal sealed class RecordingActor : IActor
{
  /// <summary>The door the Actor's records come through.</summary>
  internal const string Door = "actor";

  /// <summary>The busy gate, when it changed: the bool.</summary>
  internal const string BusyKind = "busy";

  /// <summary>The pinch: <c>{}</c>.</summary>
  internal const string StartPinchKind = "start-pinch";

  /// <summary>Recon: <c>{bypassFreshness}</c>.</summary>
  internal const string StartReconKind = "start-recon";

  /// <summary>The occupancy clear's answer: <c>{action, proceeded, refusal}</c>.</summary>
  internal const string ClearOccupancyKind = "clear-occupancy";

  /// <summary>The coffers' answer: <c>{gains: [{itemId, isHq}]}</c>.</summary>
  internal const string OpenCoffersKind = "open-coffers";

  /// <summary>The salvage window: <c>{}</c>.</summary>
  internal const string OpenSalvageKind = "open-salvage";

  /// <summary>The bell reach: <c>{answer}</c>.</summary>
  internal const string ReachForBellKind = "reach-for-bell";

  /// <summary>The Round's stage abort: <c>{stage, meltStaged, reason}</c>.</summary>
  internal const string StopStageKind = "stop-stage";

  /// <summary>The bell's standing leg: <c>{batch: [{rowKey, action}], answer}</c>.</summary>
  internal const string StartStandingBatchKind = "start-standing-batch";

  /// <summary>The bell's listing leg: <c>{items}</c>.</summary>
  internal const string StartBellRunKind = "start-bell-run";

  /// <summary>The turn-in: <c>{items, plannedFits}</c>.</summary>
  internal const string StartTurnInKind = "start-turn-in";

  /// <summary>The melt run: <c>{items, allEligibleSelected}</c>.</summary>
  internal const string StartMeltKind = "start-melt";

  /// <summary>The teleport: <c>{destination, answer}</c>.</summary>
  internal const string TravelKind = "travel";

  /// <summary>The ask write: <c>{price, answer}</c>.</summary>
  internal const string WriteAskKind = "write-ask";

  /// <summary>The panel close: <c>{confirm, answer}</c>.</summary>
  internal const string ClosePanelKind = "close-panel";

  /// <summary>The panel cancel after a pass threw: <c>{}</c>.</summary>
  internal const string CancelPanelAfterThrowKind = "cancel-panel-after-throw";

  private readonly IActor _inner;
  private readonly ICapsuleSink _sink;
  private readonly AnswerWatch<bool> _busy = AnswerWatch<bool>.ByValue(Door, BusyKind);

  /// <summary>The Actor <paramref name="inner"/>, recorded into whatever capsule <paramref name="sink"/> holds open.</summary>
  /// <exception cref="ArgumentNullException">No sink (see <see cref="CapsuleWrites.Require"/>).</exception>
  internal RecordingActor(IActor inner, ICapsuleSink sink)
  {
    _inner = inner;
    _sink = CapsuleWrites.Require(sink, nameof(RecordingActor));
  }

  /// <inheritdoc/>
  public bool Busy => _busy.Seen(_inner.Busy, _sink);

  /// <inheritdoc/>
  public void StartPinch()
  {
    _inner.StartPinch();
    if (Recording) Record(StartPinchKind, () => new { });
  }

  /// <inheritdoc/>
  public void StartRecon(bool bypassFreshness)
  {
    _inner.StartRecon(bypassFreshness);
    if (Recording) Record(StartReconKind, () => new { bypassFreshness });
  }

  /// <inheritdoc/>
  public void ClearOccupancyThen(string action, Action proceed, Action<string> onRefused)
  {
    if (!Recording)
    {
      _inner.ClearOccupancyThen(action, proceed, onRefused);
      return;
    }
    _inner.ClearOccupancyThen(action,
      () =>
      {
        if (Recording) Record(ClearOccupancyKind, () => new { action, proceeded = true, refusal = (string?)null });
        proceed();
      },
      refusal =>
      {
        if (Recording) Record(ClearOccupancyKind, () => new { action, proceeded = false, refusal });
        onRefused(refusal);
      });
  }

  /// <inheritdoc/>
  public void OpenCoffers(Action<IReadOnlyList<(uint ItemId, bool IsHq)>> then)
  {
    if (!Recording)
    {
      _inner.OpenCoffers(then);
      return;
    }
    _inner.OpenCoffers(gains =>
    {
      if (Recording) Record(OpenCoffersKind, () => new { gains = gains.Select(g => new { itemId = g.ItemId, isHq = g.IsHq }).ToArray() });
      then(gains);
    });
  }

  /// <inheritdoc/>
  public void OpenSalvage()
  {
    _inner.OpenSalvage();
    if (Recording) Record(OpenSalvageKind, () => new { });
  }

  /// <inheritdoc/>
  public bool ReachForBell()
  {
    var answer = _inner.ReachForBell();
    if (Recording) Record(ReachForBellKind, () => new { answer });
    return answer;
  }

  /// <inheritdoc/>
  public void StopStage(RoundStage? stage, bool meltStaged, string reason)
  {
    _inner.StopStage(stage, meltStaged, reason);
    if (Recording) Record(StopStageKind, () => new { stage, meltStaged, reason });
  }

  /// <inheritdoc/>
  public bool StartStandingBatch(Dictionary<PricingItem, StandingAction> batch)
  {
    var answer = _inner.StartStandingBatch(batch);
    if (Recording) Record(StartStandingBatchKind, () => new
    {
      batch = batch.Select(entry => new { rowKey = BoardKeys.Listed(entry.Key), action = entry.Value }).ToArray(),
      answer,
    });
    return answer;
  }

  /// <inheritdoc/>
  public string? StandingBatchRefusalReason() => _inner.StandingBatchRefusalReason();

  /// <inheritdoc/>
  public void StartBellRun(List<ListableItem> items)
  {
    _inner.StartBellRun(items);
    if (Recording) Record(StartBellRunKind, () => new { items });
  }

  /// <inheritdoc/>
  public void StartTurnIn(List<GcTurnInItem> items, int? plannedFits)
  {
    _inner.StartTurnIn(items, plannedFits);
    if (Recording) Record(StartTurnInKind, () => new { items, plannedFits });
  }

  /// <inheritdoc/>
  public void StartMelt(List<DesynthItem> items, bool allEligibleSelected)
  {
    _inner.StartMelt(items, allEligibleSelected);
    if (Recording) Record(StartMeltKind, () => new { items, allEligibleSelected });
  }

  /// <inheritdoc/>
  public bool Travel(PortDestination destination)
  {
    var answer = _inner.Travel(destination);
    if (Recording) Record(TravelKind, () => new { destination, answer });
    return answer;
  }

  /// <inheritdoc/>
  public bool WriteAsk(int price)
  {
    var answer = _inner.WriteAsk(price);
    if (Recording) Record(WriteAskKind, () => new { price, answer });
    return answer;
  }

  /// <inheritdoc/>
  public bool ClosePanel(bool confirm)
  {
    var answer = _inner.ClosePanel(confirm);
    if (Recording) Record(ClosePanelKind, () => new { confirm, answer });
    return answer;
  }

  /// <inheritdoc/>
  public void CancelPanelAfterThrow()
  {
    _inner.CancelPanelAfterThrow();
    if (Recording) Record(CancelPanelAfterThrowKind, () => new { });
  }

  /// <summary>Whether a capsule is open, so an act is recorded: asked before any payload is built, so with none open nothing is.</summary>
  private bool Recording => CapsuleWrites.IsOpen(_sink);

  /// <summary>Records one act, its payload built inside the fault rule; only called once <see cref="Recording"/> said yes. Never throws.</summary>
  private void Record(string kind, Func<object> payload) => CapsuleWrites.Write(_sink, Door, kind, payload);
}
