using System.Net.Http;
using System.Numerics;
using Scrooge.Recording;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE RECORDING DOORS (round capsule 7, part 2), at the seam agreed for them: each recording
/// door over the tests' own fake (<see cref="FakeGame"/>, <see cref="FakeDice"/>,
/// <see cref="FakeNetwork"/>, the board feed fed records), writing into a real capsule held by
/// a <see cref="CapsuleSlot"/>, and read back only through <see cref="CapsuleReader"/>. Each
/// test has its own temp folder standing in for the folder beside the book, and its own clock.
/// </summary>
public sealed class RecordingDoorsTests : IDisposable
{
  private readonly TestCapsule _capsule = new();

  public void Dispose() => _capsule.Dispose();

  private void Begin(long runId) => _capsule.Begin(runId);

  private List<CapsuleRecord> Records(string door) => _capsule.Records(door);

  private static BagState Bag(int quantity) => FakeGame.BagOf(new BagSlot(0, 3, 5057, quantity, false, 0, false));

  // ==========================================================================
  // The Viewer
  // ==========================================================================

  [Fact]
  public void AnUnchangedBag_ReadThreeTimes_WritesOneRecord()
  {
    var game = new FakeGame { Bag = Bag(12) };
    var viewer = new RecordingGame(game, _capsule.Slot);
    Begin(42);

    _ = viewer.Bag;
    _ = viewer.Bag;
    game.Bag = Bag(12); // a new answer object holding the same bag: equal by content, not by reference
    _ = viewer.Bag;

    var record = Assert.Single(Records("viewer"));
    Assert.Equal("bag", record.Kind);
    Assert.Equal(
      "{\"readablePages\":15,\"slots\":[{\"container\":0,\"index\":3,\"itemId\":5057,\"quantity\":12,\"isHq\":false,\"spiritbond\":0,\"hasMateria\":false}]}",
      record.Payload.GetRawText());
    Assert.Empty(_capsule.Errors);
  }

  [Fact]
  public void AChangedBag_WritesASecondRecord()
  {
    var game = new FakeGame { Bag = Bag(12) };
    var viewer = new RecordingGame(game, _capsule.Slot);
    Begin(42);

    _ = viewer.Bag;
    game.Bag = Bag(11);
    _ = viewer.Bag;

    var records = Records("viewer");
    Assert.Equal(2, records.Count);
    Assert.Equal(12, records[0].Payload.GetProperty("slots")[0].GetProperty("quantity").GetInt32());
    Assert.Equal(11, records[1].Payload.GetProperty("slots")[0].GetProperty("quantity").GetInt32());
  }

  [Fact]
  public void ANewCapsule_RecordsTheFirstReadAgain()
  {
    var game = new FakeGame { Bag = Bag(12), Territory = 129 };
    var viewer = new RecordingGame(game, _capsule.Slot);
    Begin(42);
    _ = viewer.Bag;
    _ = viewer.Territory;

    Begin(43); // the next Round: a fresh capsule replaces the first whole
    _ = viewer.Bag; // the very object the first capsule recorded
    _ = viewer.Territory;

    Assert.Equal(new[] { "bag", "territory" }, Records("viewer").Select(r => r.Kind));
    Assert.Equal("129", Records("viewer")[1].Payload.GetRawText());
  }

  [Fact]
  public void AnEventObject_IsRecordedWithoutItsAddress_AndAnAddressAloneIsNoChange()
  {
    var game = new FakeGame { EventObjects = [new WorldObject(0x1234, false, "Summoning Bell", new Vector3(1.5f, 2f, -3f))] };
    var viewer = new RecordingGame(game, _capsule.Slot);
    Begin(42);

    _ = viewer.EventObjects;
    game.EventObjects = [new WorldObject(0x5678, false, "Summoning Bell", new Vector3(1.5f, 2f, -3f))];
    _ = viewer.EventObjects;

    var record = Assert.Single(Records("viewer"));
    Assert.Equal("event-objects", record.Kind);
    Assert.Equal("[{\"isHousing\":false,\"name\":\"Summoning Bell\",\"position\":{\"x\":1.5,\"y\":2,\"z\":-3}}]",
      record.Payload.GetRawText());
  }

  [Fact]
  public void TheConditionFlags_AreRecordedAsTheirCountAndTheOrdinalsSet()
  {
    var game = new FakeGame { Conditions = ConditionState.With(100, 1, 50) };
    var viewer = new RecordingGame(game, _capsule.Slot);
    Begin(42);

    _ = viewer.Conditions;
    game.Conditions = ConditionState.With(100, 1, 50);
    _ = viewer.Conditions;

    var record = Assert.Single(Records("viewer"));
    Assert.Equal("conditions", record.Kind);
    Assert.Equal("{\"count\":100,\"set\":[1,50]}", record.Payload.GetRawText());
  }

  [Fact]
  public void ASessionEvent_IsRecordedBeforeItsSubscribersHearIt_AndNotAfterTheLastLeaves()
  {
    var game = new FakeGame();
    var viewer = new RecordingGame(game, _capsule.Slot);
    Begin(42);
    var heard = new List<string>();
    void OnLogout(int type, int code) => heard.Add($"logout {type}/{code} after {Records("viewer").Count} records");
    void OnArrival(uint territory) => heard.Add($"arrived {territory} after {Records("viewer").Count} records");
    viewer.Logout += OnLogout;
    viewer.TerritoryChanged += OnArrival;

    game.RaiseTerritoryChanged(129);
    game.RaiseLogout(1, 7);

    Assert.Equal(new[] { "arrived 129 after 1 records", "logout 1/7 after 2 records" }, heard);
    var records = Records("viewer");
    Assert.Equal("territory-changed", records[0].Kind);
    Assert.Equal("{\"territory\":129}", records[0].Payload.GetRawText());
    Assert.Equal("logout", records[1].Kind);
    Assert.Equal("{\"type\":1,\"code\":7}", records[1].Payload.GetRawText());

    // The last subscriber gone, the recording Viewer lets go of the real one's events too.
    viewer.Logout -= OnLogout;
    viewer.TerritoryChanged -= OnArrival;
    game.RaiseTerritoryChanged(130);
    game.RaiseLogout(1, 8);
    Assert.Equal(2, Records("viewer").Count);
    Assert.Equal(2, heard.Count);
  }

  // ==========================================================================
  // Off
  // ==========================================================================

  [Fact]
  public void WithNoCapsuleOpen_EveryDoorHandsBackTheInnersAnswer_AndWritesNothing()
  {
    var sink = new SpySink { Open = false };
    var bag = Bag(12);
    var objects = new[] { new WorldObject(0x1234, false, "Summoning Bell", Vector3.Zero) };
    var game = new FakeGame { Bag = bag, EventObjects = objects };
    var viewer = new RecordingGame(game, sink);
    var reply = Task.FromResult(new NetworkReply(200, "OK", "{}"));
    var network = new RecordingNetwork(new FixedNetwork(reply), sink);
    var inner = new FakeDice(2);
    var dice = new RecordingDice(inner, sink);

    Assert.Same(bag, viewer.Bag);
    Assert.Same(objects, viewer.EventObjects);
    Assert.Same(reply, network.GetAsync("https://example.test/a", CancellationToken.None));
    Assert.Equal(2, dice.Next(3));

    Assert.Equal(0, sink.Appends);
    Assert.Equal(0, sink.GenerationReads); // off asks nothing past the one check
    Assert.Empty(Directory.GetFileSystemEntries(_capsule.Home));
  }

  // ==========================================================================
  // The dice
  // ==========================================================================

  [Fact]
  public void EachRoll_IsRecordedWithItsCallAndResult_AndTheInnerDiceRollOnce()
  {
    var inner = new FakeDice(2, 7);
    var dice = new RecordingDice(inner, _capsule.Slot);
    Begin(42);

    Assert.Equal(2, dice.Next(3));
    Assert.Equal(7, dice.Next(1, 11));

    Assert.Equal(new[] { (0, 3), (1, 11) }, inner.Asked);
    var records = Records("dice");
    Assert.Equal(new[] { "roll", "roll-range" }, records.Select(r => r.Kind));
    Assert.Equal("{\"max\":3,\"rolled\":2}", records[0].Payload.GetRawText());
    Assert.Equal("{\"min\":1,\"max\":11,\"rolled\":7}", records[1].Payload.GetRawText());
  }

  // ==========================================================================
  // The network
  // ==========================================================================

  [Fact]
  public async Task EveryReply_IsRecordedRaw_AndAFailureIsRecordedAndRethrownUnchanged()
  {
    var inner = new FakeNetwork()
      .Serve("https://universalis.test/api/v2/Gilgamesh/5057", new NetworkReply(200, "OK", "{\"itemID\":5057}"))
      .Serve("https://universalis.test/api/v2/Gilgamesh/1", new NetworkReply(404, "Not Found", ""));
    var network = new RecordingNetwork(inner, _capsule.Slot);
    Begin(42);

    var ok = await network.GetAsync("https://universalis.test/api/v2/Gilgamesh/5057", CancellationToken.None);
    var missing = await network.GetAsync("https://universalis.test/api/v2/Gilgamesh/1", CancellationToken.None);
    Assert.Equal(new NetworkReply(200, "OK", "{\"itemID\":5057}"), ok);
    Assert.Equal(new NetworkReply(404, "Not Found", ""), missing);

    var failure = new HttpRequestException("No such host is known.");
    var failing = new RecordingNetwork(new FailingNetwork(failure), _capsule.Slot);
    var thrown = await Assert.ThrowsAsync<HttpRequestException>(
      () => failing.GetAsync("https://universalis.test/api/v2/Gilgamesh/2", CancellationToken.None));
    Assert.Same(failure, thrown);

    var records = Records("network");
    Assert.Equal(new[] { "reply", "reply", "failure" }, records.Select(r => r.Kind));
    Assert.Equal("https://universalis.test/api/v2/Gilgamesh/5057", records[0].Payload.GetProperty("url").GetString());
    var first = records[0].Payload.GetProperty("reply");
    Assert.Equal(200, first.GetProperty("statusCode").GetInt32());
    Assert.Equal("OK", first.GetProperty("reasonPhrase").GetString());
    Assert.Equal("{\"itemID\":5057}", first.GetProperty("body").GetString());
    var second = records[1].Payload.GetProperty("reply");
    Assert.Equal(404, second.GetProperty("statusCode").GetInt32());
    Assert.Equal("Not Found", second.GetProperty("reasonPhrase").GetString());
    Assert.Equal("", second.GetProperty("body").GetString());
    Assert.Equal("https://universalis.test/api/v2/Gilgamesh/2", records[2].Payload.GetProperty("url").GetString());
    Assert.Equal("System.Net.Http.HttpRequestException", records[2].Payload.GetProperty("type").GetString());
    Assert.Equal("No such host is known.", records[2].Payload.GetProperty("message").GetString());
  }

  // ==========================================================================
  // The board feed
  // ==========================================================================

  private sealed class SheetStub : IItemFacts
  {
    public bool CanBeHq(uint itemId) => true;
    public long VendorPrice(uint itemId) => 40;
  }

  private static readonly BoardSettings Fixed1 = new(
    HqPricing: true, UndercutSelf: false, new UndercutStyle(UndercutMode.FixedAmount, 1, 3),
    PriceFloorMode.None, MinimumListingPrice: 0);

  private static BoardFeed Feed(ICapsuleSink sink, Action<int> answer) => new(
    new FakeGame(), FakeClock.AtUnix(1_800_000_000), new FakeDice(), new SheetStub(), () => Fixed1,
    answer, debug: _ => { }, warning: (_, _) => { }, recorder: sink);

  private static OfferingsBatch Offerings()
    => new(7, [new BoardOffering(35586, 5000, 1200, 1001, true, "Seller", 3)]);

  private static SaleHistory History()
    => new(35586, [new BoardSale(1150, 1_799_990_000, true, 2, "Buyer")]);

  [Fact]
  public void TheBoardFeed_RecordsWhatItIsFed_InOrder_BeforeItActs()
  {
    Begin(42);
    var answers = new List<(int Price, int RecordedBefore)>();
    var feed = Feed(_capsule.Slot, price => answers.Add((price, Records("board").Count)));

    feed.SellWindowOpened(true);
    feed.SearchWindowOpened();
    feed.ReceiveOfferings(Offerings());
    feed.ReceiveHistory(History());

    // The feed acted (it answered the armed batch), and the batch was recorded before it did.
    Assert.Equal(new[] { (1199, 3) }, answers);
    var records = Records("board");
    Assert.Equal(new[] { "sell-window-opened", "search-window-opened", "offerings", "history" }, records.Select(r => r.Kind));
    Assert.Equal("{\"itemIsHq\":true}", records[0].Payload.GetRawText());
    Assert.Equal("{}", records[1].Payload.GetRawText());
    Assert.Equal(
      "{\"requestId\":7,\"listings\":[{\"itemId\":35586,\"listingId\":5000,\"pricePerUnit\":1200,\"retainerId\":1001,\"isHq\":true,\"retainerName\":\"Seller\",\"quantity\":3}]}",
      records[2].Payload.GetRawText());
    Assert.Equal(
      "{\"itemId\":35586,\"sales\":[{\"salePrice\":1150,\"purchasedAt\":1799990000,\"isHq\":true,\"quantity\":2,\"buyerName\":\"Buyer\"}]}",
      records[3].Payload.GetRawText());
  }

  // ==========================================================================
  // The fault rule
  // ==========================================================================

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task AThrowingSink_LeavesEveryAnswerUnchanged(bool faultPathThrowsToo)
  {
    var sink = new ThrowingSink(faultPathThrowsToo);
    var bag = Bag(12);
    var game = new FakeGame { Bag = bag, Territory = 129 };
    var viewer = new RecordingGame(game, sink);
    var inner = new FakeDice(2);
    var dice = new RecordingDice(inner, sink);
    var reply = new NetworkReply(200, "OK", "{}");
    var network = new RecordingNetwork(new FixedNetwork(Task.FromResult(reply)), sink);
    var answers = new List<int>();
    var feed = Feed(sink, answers.Add);
    var heard = 0;
    viewer.Logout += (_, _) => heard++;

    Assert.Same(bag, viewer.Bag);
    Assert.Equal(129u, viewer.Territory);
    Assert.Equal(2, dice.Next(3));
    Assert.Single(inner.Asked);
    Assert.Same(reply, await network.GetAsync("https://example.test/a", CancellationToken.None));
    feed.SellWindowOpened(true);
    feed.SearchWindowOpened();
    feed.ReceiveOfferings(Offerings());
    game.RaiseLogout();

    Assert.Equal(new[] { 1199 }, answers);
    Assert.Equal(1, heard);
    // Every record the doors tried reached the sink's fault path, named by door and kind.
    Assert.Equal(
      new[] { "viewer/bag", "viewer/territory", "dice/roll", "network/reply", "board/sell-window-opened",
        "board/search-window-opened", "board/offerings", "viewer/logout" },
      sink.Faults);
  }

  [Fact]
  public void TheSlot_MovesItsGenerationOnEveryBegin_AndAFaultStopsTheCapsule()
  {
    var before = _capsule.Slot.Generation;
    Begin(42);
    Assert.True(_capsule.Slot.IsOpen);
    Assert.True(_capsule.Slot.Generation > before);

    _capsule.Slot.Fault(new InvalidOperationException("the payload would not serialize"), "viewer", "bag");

    Assert.False(_capsule.Slot.IsOpen);
    Assert.False(_capsule.Slot.Append("dice", "roll", new { rolled = 1 }));
    var error = Assert.Single(_capsule.Errors);
    Assert.StartsWith("[Capsule] Round 42's stream stopped taking records (bag from viewer)", error);
    Assert.Equal("round-start", Assert.Single(_capsule.All()).Kind);
  }

  /// <summary>
  /// Every recorder is built once at load over <c>Plugin.Recorder</c>; one built before it (the
  /// plugin's statics reordered) would hold a null sink and record nothing in silence. Each
  /// refuses one in its constructor, so the load fails loud and names the recorder.
  /// </summary>
  [Fact]
  public void EveryRecorder_RefusesANullSink_NamingItself()
  {
    ICapsuleSink none = null!;
    var refusals = new (string Name, Action Build)[]
    {
      (nameof(RecordingGame), () => _ = new RecordingGame(new FakeGame(), none)),
      (nameof(RecordingActor), () => _ = new RecordingActor(new FakeActor(), none)),
      (nameof(RecordingDice), () => _ = new RecordingDice(new FakeDice(), none)),
      (nameof(RecordingNetwork), () => _ = new RecordingNetwork(new FakeNetwork(), none)),
      (nameof(ChoiceRecorder), () => _ = new ChoiceRecorder(none)),
      (nameof(CompletionRecorder), () => _ = new CompletionRecorder(none)),
      (nameof(PricingRecorder), () => _ = new PricingRecorder(none)),
      (nameof(SellListRecorder), () => _ = new SellListRecorder(none)),
      (nameof(SaleHistoryRecorder), () => _ = new SaleHistoryRecorder(none)),
    };

    foreach (var (name, build) in refusals)
    {
      var refused = Assert.Throws<ArgumentNullException>(build);
      Assert.StartsWith($"{name} was built with no capsule sink", refused.Message);
    }
  }

  // ==========================================================================
  // The tests' sinks and transports
  // ==========================================================================

  /// <summary>A sink that counts what it is asked; open or not as the test sets it.</summary>
  internal sealed class SpySink : ICapsuleSink
  {
    internal bool Open { get; set; }
    internal int Appends { get; private set; }
    internal int GenerationReads { get; private set; }

    public bool IsOpen => Open;

    public long Generation
    {
      get
      {
        GenerationReads++;
        return 1;
      }
    }

    public bool Append(string door, string kind, object? payload)
    {
      Appends++;
      return true;
    }

    public void Fault(Exception error, string door, string kind) { }
  }

  /// <summary>A sink that claims to be open and throws on every append (and, when asked, from its fault path too).</summary>
  internal sealed class ThrowingSink(bool faultPathThrows) : ICapsuleSink
  {
    internal List<string> Faults { get; } = [];

    public bool IsOpen => true;

    public long Generation => 1;

    public bool Append(string door, string kind, object? payload) => throw new IOException("the sink is broken");

    public void Fault(Exception error, string door, string kind)
    {
      Faults.Add($"{door}/{kind}");
      if (faultPathThrows) throw new IOException("the fault path is broken too");
    }
  }

  /// <summary>A transport that answers every request with the one task it was handed.</summary>
  private sealed class FixedNetwork(Task<NetworkReply> reply) : INetwork
  {
    public Task<NetworkReply> GetAsync(string url, CancellationToken token) => reply;
  }

  /// <summary>A transport whose every request fails with the one exception it was handed.</summary>
  private sealed class FailingNetwork(Exception failure) : INetwork
  {
    public async Task<NetworkReply> GetAsync(string url, CancellationToken token)
    {
      await Task.Yield();
      throw failure;
    }
  }
}
