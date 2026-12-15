using Scrooge.Recording;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE ACTOR, RECORDED (round capsule 7), at the seam the other doors are tested at: the
/// recording Actor over the tests' <see cref="FakeActor"/>, writing a real capsule
/// (<see cref="TestCapsule"/>) read back through <see cref="CapsuleReader"/>. Each act asks the
/// fake once and is recorded with its arguments and its answer; the callback acts are recorded
/// before the caller hears them; <c>Busy</c> only when it changes; and no fault reaches a caller.
/// </summary>
public sealed class RecordingActorTests : IDisposable
{
  private readonly TestCapsule _capsule = new();

  public void Dispose() => _capsule.Dispose();

  private List<CapsuleRecord> Acts() => _capsule.Records(RecordingActor.Door);

  [Fact]
  public void EveryAct_IsRecordedWithItsArgumentsAndItsAnswer_AndTheRealActorIsAskedOnce()
  {
    var fake = new FakeActor { PanelReady = false, BellReachable = false, TravelCasts = true, StandingBatchHandedOff = true };
    var actor = new RecordingActor(fake, _capsule.Slot);
    _capsule.Begin(42);

    actor.StartPinch();
    actor.StartRecon(bypassFreshness: true);
    actor.OpenSalvage();
    Assert.False(actor.ReachForBell());
    actor.StopStage(RoundStage.BellRun, meltStaged: true, "the round was abandoned");
    var standing = new PricingItem { ItemId = 5057, IsHq = true, RetainerName = "Seller", ItemName = "Darksteel Ore" };
    Assert.True(actor.StartStandingBatch(new Dictionary<PricingItem, StandingAction> { [standing] = StandingAction.Vendor }));
    actor.StartBellRun([new ListableItem { ItemId = 5063, Quantity = 3, Container = 0, SlotIndex = 4 }]);
    actor.StartTurnIn([new GcTurnInItem(10_501, false, "Tunic", 120)], plannedFits: 7);
    actor.StartMelt([new DesynthItem { ItemId = 5064 }], allEligibleSelected: true);
    Assert.True(actor.Travel(new PortDestination(8, 128, "Limsa Lominsa")));
    Assert.False(actor.WriteAsk(1_499));
    Assert.False(actor.ClosePanel(confirm: true));
    actor.CancelPanelAfterThrow();

    // The real Actor was asked each act once, in order.
    Assert.Equal(["pinch", "recon bypass", "salvage", "reach for bell", "stop BellRun and the melt: the round was abandoned",
      "standing 1", "bell 1", "turn-in 1 fits 7", "melt 1", "travel Limsa Lominsa", "write 1499", "confirm",
      "cancel after throw"], fake.Asked);
    var acts = Acts();
    Assert.Equal([RecordingActor.StartPinchKind, RecordingActor.StartReconKind, RecordingActor.OpenSalvageKind,
      RecordingActor.ReachForBellKind, RecordingActor.StopStageKind, RecordingActor.StartStandingBatchKind,
      RecordingActor.StartBellRunKind, RecordingActor.StartTurnInKind, RecordingActor.StartMeltKind, RecordingActor.TravelKind,
      RecordingActor.WriteAskKind, RecordingActor.ClosePanelKind, RecordingActor.CancelPanelAfterThrowKind],
      acts.Select(r => r.Kind));
    var payloads = acts.ToDictionary(r => r.Kind, r => r.Payload.GetRawText());
    Assert.Equal("{}", payloads[RecordingActor.StartPinchKind]);
    Assert.Equal("{\"bypassFreshness\":true}", payloads[RecordingActor.StartReconKind]);
    Assert.Equal("{\"answer\":false}", payloads[RecordingActor.ReachForBellKind]);
    Assert.Equal("{\"stage\":\"BellRun\",\"meltStaged\":true,\"reason\":\"the round was abandoned\"}", payloads[RecordingActor.StopStageKind]);
    Assert.Equal("{\"batch\":[{\"rowKey\":\"listed:5057:True:Seller\",\"action\":\"Vendor\"}],\"answer\":true}",
      payloads[RecordingActor.StartStandingBatchKind]);
    Assert.Equal("{\"items\":[{\"itemId\":10501,\"isHq\":false,\"name\":\"Tunic\",\"sealReward\":120}],\"plannedFits\":7}",
      payloads[RecordingActor.StartTurnInKind]);
    Assert.Equal("{\"destination\":{\"aetheryteId\":8,\"territoryId\":128,\"name\":\"Limsa Lominsa\"},\"answer\":true}",
      payloads[RecordingActor.TravelKind]);
    Assert.Equal("{\"price\":1499,\"answer\":false}", payloads[RecordingActor.WriteAskKind]);
    Assert.Equal("{\"confirm\":true,\"answer\":false}", payloads[RecordingActor.ClosePanelKind]);
    Assert.Equal("{}", payloads[RecordingActor.CancelPanelAfterThrowKind]);
    var bell = acts.Single(r => r.Kind == RecordingActor.StartBellRunKind).Payload.GetProperty("items")[0];
    Assert.Equal((5063u, 3, 4), (bell.GetProperty("itemId").GetUInt32(), bell.GetProperty("quantity").GetInt32(), bell.GetProperty("slotIndex").GetInt32()));
    var melt = acts.Single(r => r.Kind == RecordingActor.StartMeltKind).Payload;
    Assert.Equal(5064u, melt.GetProperty("items")[0].GetProperty("itemId").GetUInt32());
    Assert.True(melt.GetProperty("allEligibleSelected").GetBoolean());
    Assert.Empty(_capsule.Errors);
  }

  /// <summary>
  /// The coffers answer through a callback, and what they hand back feeds the Round's next
  /// decisions - so the answer is recorded when the real Actor calls back, before the caller's
  /// callback runs, and the caller gets the very list the real Actor handed over.
  /// </summary>
  [Fact]
  public void TheCoffers_AreRecordedWhenTheyAnswer_BeforeTheCallerHearsWhatTheyAdded()
  {
    var fake = new FakeActor();
    fake.CofferGains.Add((5063, true));
    fake.CofferGains.Add((5064, false));
    var actor = new RecordingActor(fake, _capsule.Slot);
    _capsule.Begin(42);
    IReadOnlyList<(uint ItemId, bool IsHq)>? heard = null;
    var recordedWhenHeard = -1;

    actor.OpenCoffers(gains =>
    {
      heard = gains;
      recordedWhenHeard = Acts().Count;
    });

    Assert.Same(fake.CofferGains, heard);
    Assert.Equal(1, recordedWhenHeard);
    var record = Assert.Single(Acts());
    Assert.Equal(RecordingActor.OpenCoffersKind, record.Kind);
    Assert.Equal("{\"gains\":[{\"itemId\":5063,\"isHq\":true},{\"itemId\":5064,\"isHq\":false}]}", record.Payload.GetRawText());
    Assert.Equal(["coffers"], fake.Asked);
  }

  [Theory]
  [InlineData(null, "{\"action\":\"melt\",\"proceeded\":true,\"refusal\":null}")]
  [InlineData("Can't melt - expected to be un-occupied, but talking to an NPC.",
    "{\"action\":\"melt\",\"proceeded\":false,\"refusal\":\"Can\\u0027t melt - expected to be un-occupied, but talking to an NPC.\"}")]
  public void TheOccupancyClear_RecordsWhetherItProceeded_BeforeTheCallerHears(string? refusal, string recorded)
  {
    var fake = new FakeActor { OccupancyRefusal = refusal };
    var actor = new RecordingActor(fake, _capsule.Slot);
    _capsule.Begin(42);
    var heard = new List<string>();

    actor.ClearOccupancyThen("melt",
      () => heard.Add($"proceeded after {Acts().Count}"),
      why => heard.Add($"refused after {Acts().Count}: {why}"));

    Assert.Equal([refusal is null ? "proceeded after 1" : $"refused after 1: {refusal}"], heard);
    Assert.Equal(recorded, Assert.Single(Acts()).Payload.GetRawText());
    Assert.Equal(["clear for melt"], fake.Asked);
  }

  /// <summary>Busy is read every frame: recorded only when it changes - five reads, three records.</summary>
  [Fact]
  public void Busy_IsRecordedOnlyWhenItChanges()
  {
    var fake = new FakeActor();
    var actor = new RecordingActor(fake, _capsule.Slot);
    _capsule.Begin(42);

    Assert.False(actor.Busy);
    Assert.False(actor.Busy);
    fake.Busy = true;
    Assert.True(actor.Busy);
    Assert.True(actor.Busy);
    fake.Busy = false;
    Assert.False(actor.Busy);

    var busy = Acts();
    Assert.All(busy, r => Assert.Equal(RecordingActor.BusyKind, r.Kind));
    Assert.Equal(["false", "true", "false"], busy.Select(r => r.Payload.GetRawText()));
  }

  [Fact]
  public void Busy_InANewCapsule_IsRecordedAgainOnItsFirstRead()
  {
    var fake = new FakeActor();
    var actor = new RecordingActor(fake, _capsule.Slot);
    _capsule.Begin(42);
    _ = actor.Busy;

    _capsule.Begin(43); // the next Round: a fresh capsule replaces the first whole
    _ = actor.Busy;     // the same answer the first capsule recorded

    Assert.Equal("false", Assert.Single(Acts()).Payload.GetRawText());
  }

  [Fact]
  public void WithNoCapsuleOpen_EveryActIsTheRealActorsAnswer_AndNothingIsWritten()
  {
    var sink = new RecordingDoorsTests.SpySink { Open = false };
    var fake = new FakeActor { BellReachable = false };
    fake.CofferGains.Add((5063, true));
    var actor = new RecordingActor(fake, sink);
    IReadOnlyList<(uint ItemId, bool IsHq)>? heard = null;

    Assert.False(actor.ReachForBell());
    Assert.True(actor.WriteAsk(900));
    actor.OpenCoffers(gains => heard = gains);
    fake.Busy = true;
    Assert.True(actor.Busy);

    Assert.Same(fake.CofferGains, heard);
    Assert.Equal(["reach for bell", "write 900", "coffers"], fake.Asked);
    Assert.Equal(0, sink.Appends);
    Assert.Equal(0, sink.GenerationReads); // off asks nothing past the one check
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void AThrowingSink_LeavesEveryAnswerUnchanged_AndAsksTheRealActorOnce(bool faultPathThrowsToo)
  {
    var sink = new RecordingDoorsTests.ThrowingSink(faultPathThrowsToo);
    var fake = new FakeActor { BellReachable = true, Busy = true };
    fake.CofferGains.Add((5063, true));
    var actor = new RecordingActor(fake, sink);
    var heard = new List<string>();

    Assert.True(actor.Busy);
    Assert.True(actor.ReachForBell());
    actor.StartMelt([new DesynthItem { ItemId = 5064 }], allEligibleSelected: false);
    actor.OpenCoffers(gains => heard.Add($"coffers {gains.Count}"));
    actor.ClearOccupancyThen("melt", () => heard.Add("proceeded"), _ => heard.Add("refused"));

    Assert.Equal(["coffers 1", "proceeded"], heard);
    Assert.Equal(["reach for bell", "melt 1", "coffers", "clear for melt"], fake.Asked);
    Assert.Equal(["actor/busy", "actor/reach-for-bell", "actor/start-melt", "actor/open-coffers", "actor/clear-occupancy"], sink.Faults);
  }
}
