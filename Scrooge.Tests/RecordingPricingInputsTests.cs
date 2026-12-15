using Scrooge.Recording;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE PRICING DECISION'S DOOR (round capsule 7d, seam 1): <see cref="PricingRecorder"/>
/// records the snapshot a pass decides on, then decides it with <see cref="PricingPass.Decide"/>
/// and hands the verdict back unchanged. Each test writes a real capsule through
/// <see cref="TestCapsule"/> and reads it back only through <see cref="CapsuleReader"/>.
/// </summary>
public sealed class PricingRecorderTests : IDisposable
{
  private const long Now = 1_790_000_000;
  private const long Day = 86_400;
  private const string Name = "Test Ingot";

  private readonly TestCapsule _capsule = new();

  public void Dispose() => _capsule.Dispose();

  /// <summary>The knobs at Configuration's shipped defaults (a fixed 1-gil undercut, no floor).</summary>
  private static readonly PricingSettings Shipped = new()
  {
    UpwardRepriceMultiplier = 3.0f,
    LaneMinHistorySamples = RoutingDefaults.MinHistorySamples,
    LaneHalfLifeDays = 30,
    HqPremiumPercent = 25,
    SeatBudget = 4,
    HqPricing = true,
    PriceFloorMode = PriceFloorMode.None,
    MinimumListingPrice = 0,
    UndercutMode = UndercutMode.FixedAmount,
    UndercutAmount = 1,
    HumanizedMaxPinch = 3,
    UndercutSelf = false,
    EnableMaxPriceIncreaseCap = false,
    MaxPriceIncreasePercentage = 50f,
    StalePriceDays = 30,
    AutoVendorSellOnPriceCheckFail = false,
  };

  /// <summary>
  /// A pinch over our own 1,100 listing of four HQ Test Ingots on Retainer A, sell-list row 3,
  /// against three HQ sellers from 1,000 and five HQ sales at 1,000: the pass undercuts to 999.
  /// <paramref name="tapeRead"/> runs when the decision reads the tape.
  /// </summary>
  private static PricingSnapshot Snapshot(Action? tapeRead = null) => new()
  {
    Mode = RunMode.Pinch,
    RawName = Name,
    CleanName = Name,
    Panel = new PanelIdentity(5057, true),
    PanelAsk = 1100,
    Item = new PricingItem
    {
      SlotIndex = 3,
      ItemId = 5057,
      ItemName = Name,
      IsHq = true,
      Quantity = 4,
      RetainerName = "Retainer A",
      CurrentListingPrice = 1100,
      VendorPrice = 10,
    },
    HotKeyPrice = null,
    Settings = Shipped,
    BannedItemIds = new HashSet<uint>(),
    BoardTotal = 3,
    RoundRunId = 42,
    Clock = FakeClock.AtUnix(Now),
    Reads = new PassReads
    {
      Tape = _ =>
      {
        tapeRead?.Invoke();
        return Enumerable.Range(1, 5).Select(d => new LaneSale(1000, Now - d * Day, true)).ToList();
      },
      Board = (_, _) => [new(1000, IsOwn: false, IsHq: true), new(1010, IsOwn: false, IsHq: true), new(1020, IsOwn: false, IsHq: true)],
      Community = _ => null,
      FallbackVelocity = (_, _) => null,
      OwnLastSale = (_, _) => null,
      Dice = new FakeDice(),
      FreshBoard = (_, _) => null,
    },
  };

  [Fact]
  public void APass_LeavesOnePricingRecord_HoldingTheItemTheDecisionWasHanded()
  {
    _capsule.Begin(42);

    var verdict = new PricingRecorder(_capsule.Slot).Decide(Snapshot());

    Assert.Equal((PassOutcome.Repriced, (int?)999), (verdict.Outcome, verdict.Ask));
    Assert.Empty(_capsule.Errors);
    var record = Assert.Single(_capsule.Records(PricingRecorder.Door));
    Assert.Equal(PricingRecorder.PassKind, record.Kind);
    var p = record.Payload;
    Assert.Equal("Pinch", p.GetProperty("mode").GetString());
    Assert.Equal(Name, p.GetProperty("rawName").GetString());
    Assert.Equal(Name, p.GetProperty("cleanName").GetString());
    Assert.Equal("{\"itemId\":5057,\"isHq\":true}", p.GetProperty("panel").GetRawText());
    Assert.Equal(1100, p.GetProperty("panelAsk").GetInt32());
    Assert.Equal("null", p.GetProperty("hotKeyPrice").GetRawText());
    Assert.Equal(3, p.GetProperty("boardTotal").GetInt32());
    Assert.Equal(42, p.GetProperty("roundRunId").GetInt64());
    var item = p.GetProperty("item");
    Assert.Equal(5057u, item.GetProperty("itemId").GetUInt32());
    Assert.True(item.GetProperty("isHq").GetBoolean());
    Assert.Equal(4, item.GetProperty("quantity").GetInt32());
    Assert.Equal(1100, item.GetProperty("currentListingPrice").GetInt32());
    Assert.Equal("Retainer A", item.GetProperty("retainerName").GetString());
    Assert.Equal(3, item.GetProperty("slotIndex").GetInt32());
    Assert.Equal("Pending", item.GetProperty("result").GetString());
    // Not recorded here: the settings and the ban list ride settings.json, the clock every envelope, the reads their own doors.
    Assert.False(p.TryGetProperty("settings", out _));
    Assert.False(p.TryGetProperty("bannedItemIds", out _));
    Assert.False(p.TryGetProperty("clock", out _));
    Assert.False(p.TryGetProperty("reads", out _));
  }

  [Fact]
  public void TheRecord_IsWrittenBeforeTheDecisionRuns()
  {
    _capsule.Begin(42);
    var recordedWhenTheTapeWasRead = -1;

    new PricingRecorder(_capsule.Slot).Decide(Snapshot(() =>
      recordedWhenTheTapeWasRead = _capsule.Records(PricingRecorder.Door).Count));

    Assert.Equal(1, recordedWhenTheTapeWasRead);
  }

  [Fact]
  public void Off_WritesNothing_AndDecidesTheSameVerdict()
  {
    var sink = new RecordingDoorsTests.SpySink { Open = false };

    var verdict = new PricingRecorder(sink).Decide(Snapshot());

    Assert.Equal((PassOutcome.Repriced, (int?)999), (verdict.Outcome, verdict.Ask));
    Assert.Equal(RecordedPricingTests.Form(PricingPass.Decide(Snapshot())), RecordedPricingTests.Form(verdict));
    Assert.Equal((0, 0), (sink.Appends, sink.GenerationReads));
    Assert.False(Directory.Exists(_capsule.Folder));
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void AThrowingSink_ChangesNoVerdict(bool faultPathThrowsToo)
  {
    var sink = new RecordingDoorsTests.ThrowingSink(faultPathThrowsToo);

    var verdict = new PricingRecorder(sink).Decide(Snapshot());

    Assert.Equal((PassOutcome.Repriced, (int?)999), (verdict.Outcome, verdict.Ask));
    Assert.Equal(RecordedPricingTests.Form(PricingPass.Decide(Snapshot())), RecordedPricingTests.Form(verdict));
    Assert.Equal(["pricing/pass"], sink.Faults);
  }
}

/// <summary>
/// THE PINCH'S SELL LIST, RECORDED (round capsule 7d, seam 2): <see cref="SellListRecorder"/>
/// records what the listing snapshot read off a retainer's sell list, only when it changed.
/// Each test writes a real capsule through <see cref="TestCapsule"/>, read back through
/// <see cref="CapsuleReader"/>.
/// </summary>
public sealed class SellListRecorderTests : IDisposable
{
  private readonly TestCapsule _capsule = new();

  public void Dispose() => _capsule.Dispose();

  /// <summary>One retainer's sell list: four HQ Test Ingots at 1,100 in row 3, then a Test Ore stack.</summary>
  private static List<SellListEntry> List(int ingotQuantity = 4) =>
  [
    new(1_021_001, "Test Ingot", ingotQuantity, "1,100", 3),
    new(21_002, "Test Ore", 99, "40", 0),
  ];

  private List<CapsuleRecord> Records() => _capsule.Records(SellListRecorder.Door);

  [Fact]
  public void TheSameListForTheSameRetainer_ReadAgain_RecordsNothing()
  {
    var recorder = new SellListRecorder(_capsule.Slot);
    _capsule.Begin(42);

    recorder.Seen("Retainer A", List());
    recorder.Seen("Retainer A", List()); // a new list holding the same rows

    var record = Assert.Single(Records());
    Assert.Equal(SellListRecorder.SellListKind, record.Kind);
    Assert.Equal(
      "{\"retainer\":\"Retainer A\",\"rows\":["
      + "{\"iconId\":1021001,\"rawName\":\"Test Ingot\",\"quantity\":4,\"priceText\":\"1,100\",\"slotIndex\":3},"
      + "{\"iconId\":21002,\"rawName\":\"Test Ore\",\"quantity\":99,\"priceText\":\"40\",\"slotIndex\":0}]}",
      record.Payload.GetRawText());
    Assert.Empty(_capsule.Errors);
  }

  [Fact]
  public void AChangedList_OrADifferentRetainer_Records()
  {
    var recorder = new SellListRecorder(_capsule.Slot);
    _capsule.Begin(42);

    recorder.Seen("Retainer A", List());
    recorder.Seen("Retainer A", List(ingotQuantity: 3));
    recorder.Seen("Retainer B", List(ingotQuantity: 3));

    var records = Records();
    Assert.Equal(
      [("Retainer A", 4), ("Retainer A", 3), ("Retainer B", 3)],
      records.Select(r => (r.Payload.GetProperty("retainer").GetString(),
        r.Payload.GetProperty("rows")[0].GetProperty("quantity").GetInt32())));
  }

  [Fact]
  public void ANewCapsule_RecordsItsFirstReadAgain()
  {
    var recorder = new SellListRecorder(_capsule.Slot);
    _capsule.Begin(42);
    recorder.Seen("Retainer A", List());

    _capsule.Begin(43); // the next Round's capsule replaces the first whole
    recorder.Seen("Retainer A", List());

    var record = Assert.Single(Records());
    Assert.Equal("Retainer A", record.Payload.GetProperty("retainer").GetString());
  }

  [Fact]
  public void ANullRead_RecordsNothing()
  {
    var recorder = new SellListRecorder(_capsule.Slot);
    _capsule.Begin(42);

    recorder.Seen("Retainer A", null);

    Assert.Empty(Records());
    Assert.Empty(_capsule.Errors);
  }

  [Fact]
  public void Off_WritesNothing()
  {
    var sink = new RecordingDoorsTests.SpySink { Open = false };

    new SellListRecorder(sink).Seen("Retainer A", List());

    Assert.Equal((0, 0), (sink.Appends, sink.GenerationReads));
  }
}
