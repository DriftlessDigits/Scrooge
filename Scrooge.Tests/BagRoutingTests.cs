using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE ROUTER'S BAG BATCH against a fake game (round capsule 3): a known bag goes in
/// through the Viewer - handed to <see cref="BagRouting.Variants"/>, the same function
/// <c>BoardCache.Refresh</c> hands <c>Plugin.Game</c> - and what comes out is exactly the
/// slots that enter the four-exit router, in walk order, each with its protections; chained
/// onto <see cref="RoutingRules.Evaluate"/>, a known bag reaches a routing verdict.
///
/// <para>The limit: the live path builds each slot's router inputs with
/// <c>RoutingInputService.Collect</c>, which reads the gil book and the board memory and is
/// not linked. The chain below hands the router inputs built by hand from each variant
/// (its item, quality, sheet shape and protections), so it pins the bag-to-verdict path,
/// not Collect's evidence gathering.</para>
/// </summary>
public class BagRoutingTests
{
  // The Item-sheet facts the batch is handed (sheets stay on Dalamud's data service in game).
  private const uint Sword = 34000;   // gear
  private const uint Ring = 34001;    // gear, in a gearset (HQ)
  private const uint Coat = 34002;    // gear
  private const uint Fish = 4869;     // a desynthable that is not gear (fish train CUL)
  private const uint Ore = 5111;      // a plain mat
  private const uint Token = 99999;   // not in the sheet (an event item)

  private static readonly Dictionary<uint, ItemShape> Sheet = new()
  {
    [Sword] = new ItemShape(IsEquipment: true, IsDesynthable: true),
    [Ring] = new ItemShape(IsEquipment: true, IsDesynthable: false),
    [Coat] = new ItemShape(IsEquipment: true, IsDesynthable: true),
    [Fish] = new ItemShape(IsEquipment: false, IsDesynthable: true),
    [Ore] = new ItemShape(IsEquipment: false, IsDesynthable: false),
  };

  private static ItemShape? ShapeOf(uint id) => Sheet.TryGetValue(id, out var s) ? s : null;

  private static FakeGame GameHolding()
    => new()
    {
      Bag = FakeGame.BagOf(
        new BagSlot(BagPages.Inventory1, 0, Sword, 1, false, 10000, false),
        new BagSlot(BagPages.Inventory1, 1, 0, 0, false, 0, false),
        new BagSlot(BagPages.Inventory1, 2, Ore, 99, false, 0, false),
        new BagSlot(BagPages.Inventory2, 0, Ring, 1, true, 4000, true),
        new BagSlot(BagPages.Inventory2, 1, Token, 1, false, 0, false),
        new BagSlot(BagPages.Inventory3, 5, Fish, 7, false, 0, false),
        new BagSlot(BagPages.Inventory4, 34, Coat, 1, false, 9999, false),
        new BagSlot(BagPages.Inventory4, 33, Ring, 1, false, 0, false)),
      // The NQ ring is not in a set; the HQ one is, under its +1,000,000 key.
      GearsetItemIds = new HashSet<uint> { ItemVariant.Encode(Ring, true) },
    };

  [Fact]
  public void AKnownBag_RoutesItsGearAndDesynthables_WithTheirProtections()
  {
    var batch = BagRouting.Variants(GameHolding(), ShapeOf)!;

    Assert.True(batch.GearsetsRead);
    Assert.Equal(
    [
      (Sword, BagPages.Inventory1, 0, new ItemProtections(InGearset: false, Spiritbond100: true, HasMateria: false)),
      (Ring, BagPages.Inventory2, 0, new ItemProtections(InGearset: true, Spiritbond100: false, HasMateria: true)),
      (Fish, BagPages.Inventory3, 5, new ItemProtections(InGearset: false, Spiritbond100: false, HasMateria: false)),
      (Coat, BagPages.Inventory4, 34, new ItemProtections(InGearset: false, Spiritbond100: false, HasMateria: false)),
      (Ring, BagPages.Inventory4, 33, new ItemProtections(InGearset: false, Spiritbond100: false, HasMateria: false)),
    ],
      batch.Routable.Select(r => (r.Slot.ItemId, r.Slot.Container, r.Slot.Index, r.Protections)));
  }

  [Fact]
  public void TheBatch_SkipsEmptiesPlainMatsAndItemsTheSheetDoesNotHold()
  {
    var game = GameHolding();
    game.GearsetItemIds = new HashSet<uint>();
    var routed = BagRouting.Variants(game, ShapeOf)!.Routable;

    Assert.DoesNotContain(routed, r => r.Slot.ItemId is 0 or Ore or Token);
    // The quantity and quality ride through untouched for the row the router builds.
    var fish = Assert.Single(routed, r => r.Slot.ItemId == Fish);
    Assert.Equal(7, fish.Slot.Quantity);
    Assert.False(fish.Slot.IsHq);
  }

  [Fact]
  public void AnEmptyBag_RoutesNothing()
  {
    var game = new FakeGame { Bag = FakeGame.BagOf(), GearsetItemIds = new HashSet<uint>() };
    Assert.Empty(BagRouting.Variants(game, ShapeOf)!.Routable);
  }

  [Fact]
  public void AnUnreadableBag_IsNoBatch()
    => Assert.Null(BagRouting.Variants(new FakeGame { GearsetItemIds = new HashSet<uint>() }, ShapeOf));

  [Fact]
  public void AnUnreadableGearsetModule_ProtectsNothingByGearset_AndSaysSo()
  {
    // The old fallback (an empty set) stands; the batch carries the fact so the cache warns.
    var game = GameHolding();
    game.GearsetItemIds = null;

    var batch = BagRouting.Variants(game, ShapeOf)!;

    Assert.False(batch.GearsetsRead);
    Assert.DoesNotContain(batch.Routable, r => r.Protections.InGearset);
    // The other protections still read off the slot.
    Assert.True(Assert.Single(batch.Routable, r => r.Slot.ItemId == Sword).Protections.Spiritbond100);
  }

  [Fact]
  public void AKnownBag_ReachesARoutingVerdict()
  {
    var routed = BagRouting.Variants(GameHolding(), ShapeOf)!.Routable;

    // Each variant's router inputs, built by hand the way Collect builds the slot's half:
    // item, quality, sheet shape, and the protections the batch carried in.
    var verdicts = routed.Select(r =>
    {
      var shape = ShapeOf(r.Slot.ItemId)!.Value;
      var inputs = T.Gear(vendor: 120, equipment: shape.IsEquipment, desynthable: shape.IsDesynthable,
        isProtected: r.Protections.Any, protection: r.Protections.Describe()) with
      {
        ItemId = r.Slot.ItemId,
        IsHq = r.Slot.IsHq,
      };
      return (r.Slot.ItemId, r.Slot.Container, r.Slot.Index, Verdict: RoutingRules.Evaluate(inputs, T.Batch()));
    }).ToList();

    // The spiritbonded sword and the HQ ring in a set (with materia) are held, and say why.
    var sword = verdicts.Single(v => v.ItemId == Sword).Verdict;
    Assert.Equal(RoutingExit.Hold, sword.Exit);
    Assert.Equal("Protected: spiritbond 100%.", sword.Reason);
    var setRing = verdicts.Single(v => v.ItemId == Ring && v.Container == BagPages.Inventory2).Verdict;
    Assert.Equal(RoutingExit.Hold, setRing.Exit);
    Assert.Equal("Protected: in a gearset, has materia.", setRing.Reason);

    // Everything unprotected goes on to a real exit decision - never the Hold pile.
    foreach (var v in verdicts.Where(v => v.ItemId is Fish or Coat
      || (v.ItemId == Ring && v.Container == BagPages.Inventory4)))
      Assert.NotEqual(RoutingExit.Hold, v.Verdict.Exit);
  }
}
