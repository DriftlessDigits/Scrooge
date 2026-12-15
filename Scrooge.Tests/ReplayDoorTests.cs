using System.Text;
using Scrooge.Recording;
using Scrooge.Replaying;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The replay doors (round capsule 8b) on a small capsule made here by hand: fake game state,
/// fake acts, fake rolls and replies recorded through the REAL recording doors into a test
/// capsule, then read back through the replay twins. Never a real capsule: the repo is
/// quasi-public and a real one holds the player's characters (spec ruling 16).
/// </summary>
public sealed class ReplayDoorTests : IDisposable
{
  private readonly TestCapsule _capsule = new();

  public void Dispose() => _capsule.Dispose();

  private ReplaySession Replay() => ReplaySession.Open(_capsule.Folder);

  private void Later(int ms) => _capsule.Clock.Advance(TimeSpan.FromMilliseconds(ms));

  [Fact]
  public void TheViewer_AnswersTheLatestStateRecordedAtOrBeforeThePosition_HoweverOftenItIsAsked()
  {
    var world = new FakeGame { Gil = 100 };
    var viewer = new RecordingGame(world, _capsule.Slot);
    var actor = new RecordingActor(new FakeActor(), _capsule.Slot);
    _capsule.Begin(42);
    Later(10);
    _ = viewer.Gil;
    actor.StartPinch();
    Later(10);
    world.Gil = 250;
    _ = viewer.Gil;
    // A moment of its own: the read after it belongs to the next moment, not this one.
    actor.OpenSalvage();
    Later(10);
    world.Retainers = new RetainerState([new RetainerEntry(7, "Seller", true, 0, 0, 900)], null);
    _ = viewer.Retainers;

    var replay = Replay();
    var gilRecords = replay.Records.Where(r => r.Door == RecordingGame.Door && r.Kind == RecordingGame.GilKind).ToList();
    Assert.Equal(2, gilRecords.Count);

    // A replay opens on the capsule's own round-start; the first gil read, recorded just after it, is its answer.
    Assert.Equal(Capsule.RoundStartKind, replay.Current!.Kind);
    Assert.Equal(100, replay.Game.Gil);
    replay.MoveTo(gilRecords[0].Seq);
    Assert.Equal(100, replay.Game.Gil);
    Assert.Equal(100, replay.Game.Gil);

    // On the pinch's start, the 250 read just after it is that moment's answer.
    var pinch = replay.Records.Single(r => r.Kind == RecordingActor.StartPinchKind);
    replay.MoveTo(pinch.Seq);
    Assert.Equal(250, replay.Game.Gil);

    replay.MoveTo(replay.Records[^1].Seq);
    Assert.Equal(250, replay.Game.Gil);
    Assert.Equal("Seller", replay.Game.Retainers!.Roster.Single().Name);
    Assert.Equal(900, replay.Game.Retainers!.Roster.Single().Gil);

    // A domain recorded later is not seen yet: the capsule cannot say what the game held then,
    // and the replay stops there (a stop is final, so this asks a fresh replay).
    var early = Replay();
    early.MoveTo(pinch.Seq);
    var gap = Assert.Throws<ReplayGapException>(() => early.Game.Retainers);
    Assert.Equal(RecordingGame.Door, gap.Door);
    Assert.False(early.Step());
  }

  [Fact]
  public void TheViewer_ReadsBackEveryDomainsShape_AsTheRecorderWroteIt()
  {
    var world = new FakeGame
    {
      Bag = new BagState(15, [new BagSlot(0, 3, 5057, 12, true, 0, false)]),
      GearsetItemIds = new HashSet<uint> { 9, 4 },
      Conditions = ConditionState.With(8, 1, 5),
      Windows = new WindowState(WindowFacts.Shown, WindowFacts.Loading, default, default, default),
      Player = new PlayerFacts(73, new System.Numerics.Vector3(1.5f, 2, 3)),
      Character = new CharacterState(2, [10f, 20f]),
      EventObjects = [new WorldObject(1234, true, "Summoning Bell", new System.Numerics.Vector3(4, 5, 6))],
    };
    var viewer = new RecordingGame(world, _capsule.Slot);
    _capsule.Begin(42);
    _ = viewer.Bag;
    _ = viewer.GearsetItemIds;
    _ = viewer.Conditions;
    _ = viewer.Windows;
    _ = viewer.Player;
    _ = viewer.Character;
    _ = viewer.EventObjects;

    var replay = Replay();
    replay.MoveTo(replay.Records[^1].Seq);
    var game = replay.Game;
    Assert.Equal(world.Bag, game.Bag! with { Slots = world.Bag.Slots });
    Assert.Equal(world.Bag.Slots, game.Bag!.Slots);
    Assert.True(game.GearsetItemIds!.SetEquals([4u, 9u]));
    Assert.True(game.Conditions[1] && game.Conditions[5] && !game.Conditions[2]);
    Assert.Equal(8, game.Conditions.Count);
    Assert.Equal(world.Windows, game.Windows);
    Assert.Equal(world.Player, game.Player);
    Assert.Equal([10f, 20f], game.Character!.DesynthLevels);
    // The native address is never recorded, so the replayed bell has none.
    Assert.Equal(new WorldObject(0, true, "Summoning Bell", new System.Numerics.Vector3(4, 5, 6)), game.EventObjects.Single());
  }

  [Fact]
  public void TheClock_ReadsTheRoundsStartWhenItOpens_ThenEachRecordsTime()
  {
    var viewer = new RecordingGame(new FakeGame { Gil = 1 }, _capsule.Slot);
    _capsule.Begin(42);
    Later(5_000);
    _ = viewer.Gil;

    var replay = Replay();
    var start = replay.Records[0];
    Assert.Equal(Capsule.RoundStartKind, start.Kind);
    Assert.Equal(start.UtcMs, replay.Clock.UtcNow.ToUnixTimeMilliseconds());
    Assert.Equal(start.Ms, replay.Clock.NowMs);

    var gil = replay.Records.Single(r => r.Kind == RecordingGame.GilKind);
    replay.MoveTo(gil.Seq);
    Assert.Equal(gil.UtcMs, replay.Clock.UtcNow.ToUnixTimeMilliseconds());
    Assert.Equal(gil.Ms, replay.Clock.NowMs);
    Assert.Equal(replay.Label.BeganUtcMs + 5_000, gil.UtcMs);
  }

  [Fact]
  public void TheActor_AnswersEachActAsRecorded_AndEveryActsArgumentsReadBackTheSame()
  {
    var fake = new FakeActor { PanelReady = true, BellReachable = false, OccupancyRefusal = "a window is open" };
    fake.CofferGains.Add((5057, true));
    var actor = new RecordingActor(fake, _capsule.Slot);
    _capsule.Begin(42);
    var standing = new PricingItem { ItemId = 5057, IsHq = true, RetainerName = "Seller", ItemName = "Darksteel Ore" };

    void Play(IActor a, Action<string> refused, Action<IReadOnlyList<(uint, bool)>> gains)
    {
      a.StartPinch();
      a.StartRecon(bypassFreshness: true);
      Assert.False(a.ReachForBell());
      a.ClearOccupancyThen("the bell", () => throw new InvalidOperationException("recorded as refused"), refused);
      a.OpenCoffers(gains);
      a.StartStandingBatch(new Dictionary<PricingItem, StandingAction> { [standing] = StandingAction.Vendor });
      a.StartBellRun([new ListableItem { ItemId = 5063, Quantity = 3, Container = 0, SlotIndex = 4 }]);
      a.StartTurnIn([new GcTurnInItem(10_501, false, "Tunic", 120)], plannedFits: 7);
      a.StartMelt([new DesynthItem { ItemId = 5064 }], allEligibleSelected: true);
      a.Travel(new PortDestination(8, 128, "Limsa Lominsa"));
      Assert.True(a.WriteAsk(1_499));
      Assert.True(a.ClosePanel(confirm: true));
      a.StopStage(RoundStage.BellRun, meltStaged: true, "the round was abandoned");
    }

    Play(actor, _ => { }, _ => { });

    var replay = Replay();
    string? refusal = null;
    IReadOnlyList<(uint, bool)>? replayedGains = null;
    Play(replay.Actor, r => refusal = r, g => replayedGains = g);

    Assert.Equal("a window is open", refusal);
    Assert.Equal([(5057u, true)], replayedGains);
    Assert.Empty(replay.Divergences);
    Assert.Null(replay.Stopped);

    // Every recorded write was taken: one more is an act the Round never made.
    var gap = Assert.Throws<ReplayGapException>(() => replay.Actor.WriteAsk(1_499));
    Assert.Equal(RecordingActor.Door, gap.Door);
  }

  [Fact]
  public void TheActor_NamesAnActAskedWithOtherArguments_AndStillAnswersAsRecorded()
  {
    var actor = new RecordingActor(new FakeActor { PanelReady = true }, _capsule.Slot);
    _capsule.Begin(42);
    actor.WriteAsk(1_200);

    var replay = Replay();
    Assert.True(replay.Actor.WriteAsk(1_300));
    var divergence = Assert.Single(replay.Divergences);
    Assert.Contains("write-ask with price 1300; the Round asked 1200", divergence);
    Assert.Null(replay.Stopped);
  }

  [Fact]
  public void TheDiceAndTheNetwork_AnswerInRecordedOrder_AndAnUnrecordedOneStops()
  {
    var dice = new RecordingDice(new FakeDice(2, 3, 1), _capsule.Slot);
    var reply = new NetworkReply(200, "OK", "{\"items\":[]}");
    var network = new RecordingNetwork(new FakeNetwork().Serve("https://universalis/a", reply).Serve("https://universalis/b", reply), _capsule.Slot);
    _capsule.Begin(42);
    Assert.Equal(2, dice.Next(3));
    Assert.Equal(3, dice.Next(1, 4));
    Assert.Equal(reply, network.GetAsync("https://universalis/a", default).Result);
    Assert.Equal(1, dice.Next(3));

    var replay = Replay();
    Assert.Equal(2, replay.Dice.Next(3));
    Assert.Equal(3, replay.Dice.Next(1, 4));
    Assert.Equal(1, replay.Dice.Next(3));
    Assert.Equal(reply, replay.Network.GetAsync("https://universalis/a", default).Result);
    Assert.Empty(replay.Divergences);

    Assert.Throws<ReplayGapException>(() => replay.Dice.Next(3));
    // The stop is thrown at the ask, before any task exists: a gap is never a faulted task to forget.
    var gap = Assert.Throws<ReplayGapException>(() => { _ = replay.Network.GetAsync("https://universalis/b", default); });
    Assert.Equal(RecordingNetwork.Door, gap.Door);
    Assert.Contains("https://universalis/b", gap.Message);
  }

  [Fact]
  public void ADiceRollAskedInAnotherShape_IsNamed_AndOneThatCannotFitStops()
  {
    var dice = new RecordingDice(new FakeDice(2, 2), _capsule.Slot);
    _capsule.Begin(42);
    dice.Next(3);
    dice.Next(3);

    var replay = Replay();
    Assert.Equal(2, replay.Dice.Next(1, 5));
    Assert.Contains("the Round asked Next(3)", Assert.Single(replay.Divergences));
    Assert.Throws<ReplayGapException>(() => replay.Dice.Next(2));
  }

  [Fact]
  public void ARecordRemovedFromTheCapsule_StopsTheReplay_NamingTheDoorTheQuestionAndTheRoundTime()
  {
    var world = new FakeGame { Gil = 100, VentureTokens = 4 };
    var viewer = new RecordingGame(world, _capsule.Slot);
    _capsule.Begin(42);
    Later(1_500);
    _ = viewer.Gil;
    _ = viewer.VentureTokens;
    _capsule.Slot.Close();

    // Remove the gil record from the stream, as a capsule that never saw it would read.
    var stream = Path.Combine(_capsule.Folder, Capsule.StreamFile);
    var kept = File.ReadAllLines(stream).Where(l => !l.Contains($"\"kind\":\"{RecordingGame.GilKind}\"")).ToArray();
    Assert.Equal(File.ReadAllLines(stream).Length - 1, kept.Length);
    File.WriteAllText(stream, string.Join("\n", kept) + "\n", new UTF8Encoding(false));

    var replay = Replay();
    replay.MoveTo(replay.Records[^1].Seq);
    Assert.Equal(4, replay.Game.VentureTokens);
    var gap = Assert.Throws<ReplayGapException>(() => replay.Game.Gil);

    Assert.Equal("viewer", gap.Door);
    Assert.Contains("'gil'", gap.Question);
    var at = replay.Records[^1];
    Assert.Equal(ReplaySession.RoundTime(at.UtcMs), gap.RoundTime);
    Assert.Equal(
      $"The replay stopped at Round time {gap.RoundTime} (record {at.Seq}): the viewer door was asked for 'gil' before the Round had read it, which the capsule never recorded.",
      gap.Message);
    Assert.Same(gap, replay.Stopped);
    Assert.False(replay.Step());
  }

  [Fact]
  public void TheBoardFeed_FedTheRecordedBoard_RebuildsTheBoardTheRoundRead()
  {
    var settings = new BoardSettings(HqPricing: true, UndercutSelf: false, Undercut: new UndercutStyle(UndercutMode.FixedAmount, 1, 3), FloorMode: PriceFloorMode.None, MinimumListingPrice: 1);
    BoardFeed Feed(IGame game, IDice dice, ICapsuleSink? recorder, List<int> answers) => new(
      game, _capsule.Clock, dice, new Items(), () => settings,
      answer: answers.Add, debug: _ => { }, warning: (_, _) => { }, recorder: recorder);

    var live = new List<int>();
    var world = new FakeGame { Retainers = new RetainerState([new RetainerEntry(99, "Mine", true, 0, 0, 0)], null) };
    var recorded = Feed(new RecordingGame(world, _capsule.Slot), new RecordingDice(new FakeDice(), _capsule.Slot), _capsule.Slot, live);
    _capsule.Begin(42);
    recorded.SellWindowOpened(itemIsHq: false);
    recorded.SearchWindowOpened();
    recorded.ReceiveHistory(new SaleHistory(5057, [new BoardSale(900, 1_799_999_000, false, 2, "Buyer")]));
    recorded.ReceiveOfferings(new OfferingsBatch(1, [new BoardOffering(5057, 11, 1_000, 99, false, "Other", 3)]));

    var replay = Replay();
    var replayed = new List<int>();
    var feed = Feed(replay.Game, replay.Dice, null, replayed);
    SaleHistory? banked = null;
    while (replay.Step())
      if (replay.Current!.Door == BoardFeed.Door)
        banked = ReplayBoard.Feed(feed, replay.Current) ?? banked;

    Assert.Equal(live, replayed);
    Assert.Equal(recorded.GetBoard(5057, false), feed.GetBoard(5057, false));
    Assert.Equal(900u, banked!.Sales.Single().SalePrice);
  }

  /// <summary>The item sheet, stubbed: every item can be HQ, one vendor price.</summary>
  private sealed class Items : IItemFacts
  {
    public bool CanBeHq(uint itemId) => true;
    public long VendorPrice(uint itemId) => 40;
  }

  [Fact]
  public void WithNoSwitchSet_ThereIsNoReplay()
  {
    Assert.Null(AppContext.GetData(ReplaySwitch.Key));
    Assert.Null(ReplaySwitch.Open());
  }

  [Fact]
  public void ADomainsSecondChange_AfterAMoment_IsALaterFramesAnswer_NotThatMoments()
  {
    // A port cast, then a stretch of reads with no moment (a teleport): the player's state changes
    // twice, the gil once. The moment's own reads are the first of each domain; the second change
    // of the player was read on a later frame, so standing on the cast the Viewer must not see it.
    var world = new FakeGame { Gil = 100, Player = new PlayerFacts(1, default) };
    var viewer = new RecordingGame(world, _capsule.Slot);
    var actor = new RecordingActor(new FakeActor(), _capsule.Slot);
    _capsule.Begin(42);
    _ = viewer.Gil;
    _ = viewer.Player;
    actor.Travel(new PortDestination(8, 129, "Limsa Lominsa Lower Decks"));
    Later(10);
    world.Player = new PlayerFacts(2, default);
    _ = viewer.Player; // read while handling the cast: this moment's answer
    Later(30_000);
    world.Player = new PlayerFacts(3, default);
    world.Gil = 250;
    _ = viewer.Player; // a later frame: the arrival
    _ = viewer.Gil;

    var replay = Replay();
    var cast = replay.Records.Single(r => r.Kind == RecordingActor.TravelKind);
    replay.MoveTo(cast.Seq);
    Assert.Equal(2u, replay.Game.Player!.Value.HomeWorld);
    Assert.Equal(100, replay.Game.Gil);

    // Stepping onto the arrival's own record answers it, and the gil read beside it.
    var arrival = replay.Records.Last(r => r.Kind == RecordingGame.PlayerKind);
    replay.MoveTo(arrival.Seq);
    Assert.Equal(3u, replay.Game.Player!.Value.HomeWorld);
    Assert.Equal(250, replay.Game.Gil);
  }
}
