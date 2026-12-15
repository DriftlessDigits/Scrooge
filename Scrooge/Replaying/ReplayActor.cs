#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// THE ACTOR, replayed: every act completes immediately with what the Round
/// recorded for it - the next recorded act of the same kind, in order. Its answer is the
/// recorded answer (the bell reached or not, the ask written or not); a callback act calls back
/// as recorded (the occupancy clear proceeds or refuses with the recorded words, the coffers hand
/// back the recorded gains). An act asked with other arguments than the Round's is named as a
/// divergence and still answered as recorded; an act the Round never made stops the replay.
/// <c>Busy</c> is state, like the Viewer's: the latest recorded answer up to the position's horizon.
///
/// <para>A stage's END is not the Actor's: the Round's executors report it through the
/// completion hub, and stepped replay reports the recorded completion there. A replay never
/// runs an executor. Debug-only.</para>
/// </summary>
internal sealed class ReplayActor(ReplaySession session) : IActor
{
  /// <inheritdoc/>
  public bool Busy
  {
    get
    {
      for (var i = session.Horizon; i >= 0; i--)
      {
        var r = session.Records[i];
        if (r.Door == RecordingActor.Door && r.Kind == RecordingActor.BusyKind) return r.Payload.GetBoolean();
      }
      throw session.Stop(RecordingActor.Door, "whether it was busy, before the Round had asked");
    }
  }

  /// <inheritdoc/>
  public void StartPinch() => Act(RecordingActor.StartPinchKind, new { });

  /// <inheritdoc/>
  public void StartRecon(bool bypassFreshness) => Act(RecordingActor.StartReconKind, new { bypassFreshness });

  /// <inheritdoc/>
  public void ClearOccupancyThen(string action, Action proceed, Action<string> onRefused)
  {
    var p = Act(RecordingActor.ClearOccupancyKind, new { action });
    if (p.GetProperty("proceeded").GetBoolean()) proceed();
    else onRefused(p.GetProperty("refusal").GetString() ?? "");
  }

  /// <inheritdoc/>
  public void OpenCoffers(Action<IReadOnlyList<(uint ItemId, bool IsHq)>> then)
  {
    var p = Act(RecordingActor.OpenCoffersKind, new { });
    then(p.GetProperty("gains").EnumerateArray()
      .Select(g => (g.GetProperty("itemId").GetUInt32(), g.GetProperty("isHq").GetBoolean())).ToList());
  }

  /// <inheritdoc/>
  public void OpenSalvage() => Act(RecordingActor.OpenSalvageKind, new { });

  /// <inheritdoc/>
  public bool ReachForBell() => Answer(Act(RecordingActor.ReachForBellKind, new { }));

  /// <inheritdoc/>
  public void StopStage(RoundStage? stage, bool meltStaged, string reason)
    => Act(RecordingActor.StopStageKind, new { stage, meltStaged, reason });

  /// <inheritdoc/>
  public bool StartStandingBatch(Dictionary<PricingItem, StandingAction> batch)
    => Answer(Act(RecordingActor.StartStandingBatchKind,
      new { batch = batch.Select(entry => new { rowKey = BoardKeys.Listed(entry.Key), action = entry.Value }).ToArray() }));

  /// <inheritdoc/>
  public void StartBellRun(List<ListableItem> items) => Act(RecordingActor.StartBellRunKind, new { items });

  /// <inheritdoc/>
  public void StartTurnIn(List<GcTurnInItem> items, int? plannedFits) => Act(RecordingActor.StartTurnInKind, new { items, plannedFits });

  /// <inheritdoc/>
  public void StartMelt(List<DesynthItem> items, bool allEligibleSelected)
    => Act(RecordingActor.StartMeltKind, new { items, allEligibleSelected });

  /// <inheritdoc/>
  public bool Travel(PortDestination destination) => Answer(Act(RecordingActor.TravelKind, new { destination }));

  /// <inheritdoc/>
  public bool WriteAsk(int price) => Answer(Act(RecordingActor.WriteAskKind, new { price }));

  /// <inheritdoc/>
  public bool ClosePanel(bool confirm) => Answer(Act(RecordingActor.ClosePanelKind, new { confirm }));

  /// <inheritdoc/>
  public void CancelPanelAfterThrow() => Act(RecordingActor.CancelPanelAfterThrowKind, new { });

  /// <summary>
  /// Raised with each recorded act as it is taken, after its divergences are named and before
  /// the act answers its caller: stepped replay listens here to observe which act the replayed
  /// code asked for and opens a stage's run when the stage starts, matching where the live
  /// executor opens it.
  /// </summary>
  internal event Action<CapsuleRecord>? Acted;

  private static bool Answer(JsonElement payload) => payload.GetProperty("answer").GetBoolean();

  /// <summary>
  /// Takes the next recorded act of <paramref name="kind"/> and compares the arguments it was
  /// asked with (<paramref name="asked"/>, in the recorder's own shape) against the recorded ones.
  /// </summary>
  private JsonElement Act(string kind, object asked)
  {
    var args = JsonSerializer.SerializeToElement(asked, CapsuleWrites.Json);
    var record = session.Take(RecordingActor.Door, r => r.Kind == kind, $"to {kind} {args.GetRawText()}");
    foreach (var arg in args.EnumerateObject())
    {
      var recorded = record.Payload.TryGetProperty(arg.Name, out var r) ? r.GetRawText() : "(absent)";
      if (recorded != arg.Value.GetRawText())
        session.Diverged($"record {record.Seq}: the Actor was asked to {kind} with {arg.Name} {arg.Value.GetRawText()}; the Round asked {recorded}");
    }
    Acted?.Invoke(record);
    return record.Payload;
  }
}
#endif
