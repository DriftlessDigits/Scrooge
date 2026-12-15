using System.Numerics;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE VIEWER (round capsule 3): today's game helpers, read through a fake game. Each
/// test hands a <see cref="FakeGame"/> a known whole state and checks what the lookup
/// answers - the values, and the null and unavailable answers the direct reads gave
/// before the Viewer existed.
/// </summary>
public class ViewerTests
{
  private static RetainerEntry Retainer(ulong id, string name, bool available = true,
    uint venture = 0, long complete = 0, long gil = 0)
    => new(id, name, available, venture, complete, gil);

  [Fact]
  public void PlayerGil_AnswersNullOnTheZeroReadAndTheUnreadableWallet()
  {
    Assert.Null(new FakeGame { Gil = null }.PlayerGil());
    // The phantom rule: the game's zero read on logout and zoning is no answer, never a wallet.
    Assert.Null(new FakeGame { Gil = 0 }.PlayerGil());
    Assert.Equal(13_440_000L, new FakeGame { Gil = 13_440_000 }.PlayerGil());
  }

  [Fact]
  public void CompanySeals_NeedsACompanyAndAReadableWallet()
  {
    Assert.Null(new FakeGame { Seals = null }.CompanySeals());
    Assert.Null(new FakeGame { Seals = new SealWallet(0, 0, 0) }.CompanySeals());
    Assert.Equal(((uint)41_000, (uint)90_000, (byte)2),
      new FakeGame { Seals = new SealWallet(2, 41_000, 90_000) }.CompanySeals());
  }

  [Fact]
  public void ActiveRetainerName_IsNullWhenNoneIsActiveOrItsNameIsEmpty()
  {
    var roster = new[] { Retainer(1, "Ada") };
    Assert.Null(new FakeGame { Retainers = null }.ActiveRetainerName());
    Assert.Null(new FakeGame { Retainers = new RetainerState(roster, null) }.ActiveRetainerName());
    Assert.Null(new FakeGame { Retainers = new RetainerState(roster, Retainer(9, "")) }.ActiveRetainerName());
    Assert.Equal("Ada", new FakeGame { Retainers = new RetainerState(roster, roster[0]) }.ActiveRetainerName());
  }

  [Fact]
  public void TheRosterLookups_ReadTheWholeRosterOnce()
  {
    var game = new FakeGame
    {
      Retainers = new RetainerState(
      [
        Retainer(11, "Ada", venture: 712, complete: 1_000_500, gil: 120),
        Retainer(12, "Bo", available: false, venture: 713, complete: 1_000_100, gil: 50),
        Retainer(13, "Cy", venture: 0, gil: 7),
        Retainer(14, "", venture: 714, complete: 1_000_200, gil: 99),
        Retainer(15, "Di", venture: 715, complete: 999_000, gil: 1),
      ], null),
    };

    // Ventures: available, a venture out, and a name to bank it under.
    Assert.Equal([("Ada", 712u), ("Di", 715u)], game.RetainerVentures());

    // Balances: every NAMED retainer, available or not.
    Assert.Equal([("Ada", 120L), ("Bo", 50L), ("Cy", 7L), ("Di", 1L)], game.RetainerBalances());

    // Own retainers: anyone on the roster, available or not.
    Assert.True(game.IsOwnRetainer(12));
    Assert.False(game.IsOwnRetainer(99));
  }

  [Fact]
  public void SoonestVentureReturn_RacesTheAvailableClocksAgainstNow()
  {
    const long now = 1_000_000;
    var game = new FakeGame
    {
      Retainers = new RetainerState(
      [
        Retainer(1, "Ada", venture: 1, complete: now + 600),
        Retainer(2, "Bo", available: false, venture: 2, complete: now + 60),
        Retainer(3, "Cy", venture: 3, complete: now + 300),
        Retainer(4, "Di", venture: 4, complete: 0),
      ], null),
    };
    Assert.Equal(300L, game.SoonestVentureReturnSeconds(now));

    // A venture already back reads as waiting (0), never negative.
    game.Retainers = new RetainerState([Retainer(1, "Ada", venture: 1, complete: now - 90)], null);
    Assert.Equal(0L, game.SoonestVentureReturnSeconds(now));

    // No venture out, and an unreadable manager: no clock at all.
    game.Retainers = new RetainerState([Retainer(1, "Ada")], null);
    Assert.Null(game.SoonestVentureReturnSeconds(now));
    Assert.Null(new FakeGame().SoonestVentureReturnSeconds(now));
  }

  [Fact]
  public void TheBagLookups_ReadTheWholeBag()
  {
    var bag = FakeGame.BagOf(
      new BagSlot(BagPages.Inventory1, 0, 5057, 3, false, 0, false),
      new BagSlot(BagPages.Inventory1, 1, 0, 0, false, 0, false),
      new BagSlot(BagPages.Inventory2, 0, 5057, 2, true, 0, false),
      new BagSlot(BagPages.Inventory3, 4, 36635, 1, false, 0, false),
      new BagSlot(BagPages.Inventory4, 9, 0, 0, false, 0, false));

    Assert.Equal(2, Bags.FreeSlots(bag));
    Assert.Equal(5, Bags.QuantityOf(bag, 5057));
    Assert.Equal(1, Bags.TotalQuantityWhere(bag, id => id == 36635));
    Assert.Equal(new Dictionary<(uint, bool), int> { [(5057, false)] = 3, [(5057, true)] = 2, [(36635, false)] = 1 },
      Bags.Totals(bag));
    Assert.Equal(new HashSet<uint> { 5057, 36635 }, Bags.ItemIds(bag));
    Assert.Equal(4, Bags.At(bag, BagPages.Inventory3, 4)?.Index);
    Assert.Null(Bags.At(bag, BagPages.Inventory3, 5));
    Assert.Equal(BagPages.Inventory2, Bags.FirstOf(bag, 5057, isHq: true)?.Container);
    Assert.Null(Bags.FirstOf(bag, 36635, isHq: true));
  }

  [Fact]
  public void AnUnreadableBag_IsNoAnswer_NotAnEmptyOne()
  {
    // The fail-closed numbers the guards want, and the null the hawk's observation needs.
    Assert.Equal(0, Bags.FreeSlots(null));
    Assert.Equal(0, Bags.TotalQuantityWhere(null, _ => true));
    Assert.Empty(Bags.Totals(null));
    Assert.Null(Bags.ItemIds(null));
    Assert.Empty(Bags.ItemIds(FakeGame.BagOf())!);

    var partial = new BagState(0b0001u, [new BagSlot(BagPages.Inventory1, 0, 1, 1, false, 0, false)]);
    Assert.True(partial.PageRead(BagPages.Inventory1));
    Assert.False(partial.PageRead(BagPages.Inventory2));
  }

  /// <summary>
  /// A PART-READ BAG CLOSES NO HELD FLAG. The hawk observes the bag at run start, and the
  /// zombie round closes an inventory-scope lane_held flag whose item is absent from that
  /// observation. A page that failed to read is not a page with nothing on it: answered
  /// as a set over the pages that did read, its items look gone and their flags close.
  /// So the observation is null (no observation, close nothing) unless all four main
  /// pages read - the coffer watcher's rule (<c>Bags.WholeQuantityOf</c>), copied.
  /// </summary>
  [Fact]
  public void APartReadBag_IsNoObservation_SoItClosesNoHeldFlag()
  {
    var onPageOne = new BagSlot(BagPages.Inventory1, 0, 5057, 3, false, 0, false);
    var onPageThree = new BagSlot(BagPages.Inventory3, 4, 36635, 1, false, 0, false);
    var heldFlags = new[]
    {
      new StandingMemory.ZombieFlagRow(1, 5057, StandingMemory.FlagScope.Inventory),
      new StandingMemory.ZombieFlagRow(2, 36635, StandingMemory.FlagScope.Inventory),
    };

    // Page three did not read: the held item on it is unseen, not gone.
    var game = new FakeGame { Bag = new BagState(0b1011u, [onPageOne]) };
    Assert.False(game.Bag.AllMainPagesRead);
    Assert.Null(Bags.ItemIds(game.Bag));

    // The whole bag reads exactly as before: both items present, no flag closes...
    game.Bag = FakeGame.BagOf(onPageOne, onPageThree);
    var whole = Bags.ItemIds(game.Bag)!;
    Assert.Equal(new HashSet<uint> { 5057, 36635 }, whole);
    Assert.Empty(StandingMemory.ZombieFlagsToClose(StandingMemory.FlagScope.Inventory, whole, heldFlags));

    // ...and an item that really left a whole bag still closes its flag.
    game.Bag = FakeGame.BagOf(onPageOne);
    Assert.Equal([2L], StandingMemory.ZombieFlagsToClose(
      StandingMemory.FlagScope.Inventory, Bags.ItemIds(game.Bag)!, heldFlags));
  }

  [Fact]
  public void DesynthLevel_ReadsTheEightCraftersAndNothingElse()
  {
    var game = new FakeGame
    {
      Character = new CharacterState(1, [10f, 20f, 30f, 40f, 50f, 60f, 70f, 118.37f]),
    };
    Assert.Equal(10f, game.DesynthLevel(8));
    Assert.Equal(118.37f, game.DesynthLevel(15));
    // A non-crafter repair class, and no repair class at all, read 0 - Red, gating nothing.
    Assert.Equal(0f, game.DesynthLevel(0));
    Assert.Equal(0f, game.DesynthLevel(16));
    Assert.Equal(0f, new FakeGame().DesynthLevel(8));
  }

  [Fact]
  public void NearestBell_MeasuresRawDistanceAndHonoursEachKindsReach()
  {
    var game = new FakeGame
    {
      Player = new PlayerFacts(73, new Vector3(0, 0, 0)),
      EventObjects =
      [
        new WorldObject(1, false, "Summoning Bell", new Vector3(9, 0, 0)),
        new WorldObject(2, false, "Aetheryte", new Vector3(1, 0, 0)),
        new WorldObject(3, true, "summoning bell", new Vector3(0, 0, 5)),
        new WorldObject(4, false, "リテイナーベル", new Vector3(0, 7, 0)),
      ],
    };

    var bell = game.NearestBell("Summoning Bell", "リテイナーベル");
    Assert.NotNull(bell);
    Assert.Equal((nint)3, bell!.Value.Object.Address); // case-insensitive, the housing bell
    Assert.Equal(5f, bell.Value.Yalms);
    Assert.Equal(BellReach.ValidRangeFor(true), bell.Value.ValidRange);
    Assert.True(bell.Value.InRange);

    // Not loaded: no sighting, whatever the table holds.
    game.Player = null;
    Assert.Null(game.NearestBell("Summoning Bell", "リテイナーベル"));
  }

  [Fact]
  public void SalvageIndexOf_FindsTheRowPointingAtTheSlot()
  {
    var game = new FakeGame
    {
      Salvage = new SalvageState(0,
      [
        new SalvageRow(BagPages.Inventory1, 3, null),
        new SalvageRow(BagPages.Inventory2, 7, new BagSlot(BagPages.Inventory2, 7, 5057, 1, false, 0, false)),
      ]),
    };
    Assert.Equal(1, game.SalvageIndexOf(BagPages.Inventory2, 7));
    Assert.Equal(-1, game.SalvageIndexOf(BagPages.Inventory2, 8));
    Assert.Equal(-1, new FakeGame().SalvageIndexOf(BagPages.Inventory2, 7));
  }

  [Fact]
  public void ConditionState_ReadsUnsetPastTheEnd_AsTheGamesIndexerDoes()
  {
    var conditions = ConditionState.With(100, 50);
    Assert.True(conditions[50]);
    Assert.False(conditions[49]);
    Assert.False(conditions[100]);
    Assert.False(conditions[-1]);
    Assert.False(ConditionState.None[50]);
  }

  [Fact]
  public void TheSessionEvents_ReachEverySubscriberInOrder()
  {
    var game = new FakeGame();
    var heard = new List<string>();
    game.Logout += (type, code) => heard.Add($"first {type}/{code}");
    game.Logout += (_, _) => heard.Add("second");
    game.TerritoryChanged += t => heard.Add($"territory {t}");

    game.RaiseLogout(1, 2);
    game.RaiseTerritoryChanged(129);

    Assert.Equal(["first 1/2", "second", "territory 129"], heard);
  }
}
