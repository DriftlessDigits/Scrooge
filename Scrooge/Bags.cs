using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Pure lookups over the four main carryable inventory pages (<see cref="IGame.Bag"/>),
/// linked into tests without Dalamud dependencies.
///
/// <para>A null bag means the inventory could not be read, which differs from an empty bag:
/// callers whose decisions depend on absence (<see cref="ItemIds"/>, <see cref="WholeQuantityOf"/>)
/// return null when any main page failed to read, whereas count helpers return 0 so guards
/// fail closed without starting.</para>
///
/// <para>Uses index loops over slots to avoid allocations on per-frame polling.</para>
/// </summary>
internal static class Bags
{
  /// <summary>Empty slots across the four main pages; 0 when the bag is unreadable.</summary>
  internal static int FreeSlots(BagState? bag)
  {
    if (bag is null) return 0;
    var free = 0;
    var slots = bag.Slots;
    for (var i = 0; i < slots.Count; i++)
      if (slots[i].ItemId == 0) free++;
    return free;
  }

  /// <summary>Total quantity of every item <paramref name="match"/> accepts; 0 when the bag is unreadable.</summary>
  internal static int TotalQuantityWhere(BagState? bag, Func<uint, bool> match)
  {
    if (bag is null) return 0;
    var total = 0;
    var slots = bag.Slots;
    for (var i = 0; i < slots.Count; i++)
      if (slots[i].ItemId != 0 && match(slots[i].ItemId)) total += slots[i].Quantity;
    return total;
  }

  /// <summary>Total quantity of one item across the pages the bag read, every quality.</summary>
  internal static int QuantityOf(BagState bag, uint itemId)
  {
    var total = 0;
    var slots = bag.Slots;
    for (var i = 0; i < slots.Count; i++)
      if (slots[i].ItemId == itemId) total += slots[i].Quantity;
    return total;
  }

  /// <summary>
  /// Total quantity of one item across ALL FOUR main pages, or null unless every one of
  /// them read - the coffer watcher's per-frame count. A page that did not read is not a
  /// page with none on it: counting the pages that did would drop the count, and a dropped
  /// count is what the watcher reads as a box opened. Null is its "no answer this tick",
  /// the unreadable bag's, which forgets the baseline and never arms.
  /// </summary>
  internal static int? WholeQuantityOf(BagState? bag, uint itemId)
    => bag is { AllMainPagesRead: true } ? QuantityOf(bag, itemId) : null;

  /// <summary>The bags as (item, HQ) -&gt; total quantity, empty slots left out; empty when the bag is unreadable.</summary>
  internal static Dictionary<(uint ItemId, bool Hq), int> Totals(BagState? bag)
  {
    var map = new Dictionary<(uint, bool), int>();
    if (bag is null) return map;
    foreach (var s in bag.Slots)
    {
      if (s.ItemId == 0) continue;
      var key = (s.ItemId, s.IsHq);
      map.TryGetValue(key, out var have);
      map[key] = have + s.Quantity;
    }
    return map;
  }

  /// <summary>
  /// The base item ids present across ALL FOUR main pages (HQ is a slot flag, so one id
  /// covers both), or null unless every one of them read - observation incomplete, never
  /// an honest-looking set. The hawk's bag observation closes lane_held flags on ABSENCE,
  /// and a page that did not read is not a page with nothing on it: answering the pages
  /// that did would make that page's items look gone and close their flags. The same
  /// rule as <see cref="WholeQuantityOf"/>, for the same reason.
  /// </summary>
  internal static HashSet<uint>? ItemIds(BagState? bag)
  {
    if (bag is not { AllMainPagesRead: true }) return null;
    var ids = new HashSet<uint>();
    foreach (var s in bag.Slots)
      if (s.ItemId != 0) ids.Add(s.ItemId);
    return ids;
  }

  /// <summary>The slot at this page and index, or null when the bag has no such slot (page unread, index past the end, or the game handed no slot over).</summary>
  internal static BagSlot? At(BagState bag, uint container, int index)
  {
    var slots = bag.Slots;
    for (var i = 0; i < slots.Count; i++)
      if (slots[i].Container == container && slots[i].Index == index) return slots[i];
    return null;
  }

  /// <summary>The first slot, in walk order, holding this item at this quality, or null.</summary>
  internal static BagSlot? FirstOf(BagState bag, uint itemId, bool isHq)
  {
    var slots = bag.Slots;
    for (var i = 0; i < slots.Count; i++)
      if (slots[i].ItemId == itemId && slots[i].ItemId != 0 && slots[i].IsHq == isHq) return slots[i];
    return null;
  }
}

/// <summary>The two Item-sheet facts the router's bag batch needs about an item: it equips (an EquipSlotCategory), and it desynthesizes (Desynth &gt; 0).</summary>
internal readonly record struct ItemShape(bool IsEquipment, bool IsDesynthable);

/// <summary>One bag slot that enters the router, with the protections it carries in.</summary>
internal readonly record struct RoutableSlot(BagSlot Slot, ItemProtections Protections);

/// <summary>
/// The router's bag batch: the slots that enter the four-exit router, in walk order, and
/// whether the gearset ids could be read (false = the batch ran with no gearset
/// protection, which the caller says out loud).
/// </summary>
internal sealed record BagBatch(IReadOnlyList<RoutableSlot> Routable, bool GearsetsRead);

/// <summary>
/// Pure bag-batch builder for the four-exit router, separating inventory/protection checks
/// from Lumina sheet lookups so tests can pass a fake <see cref="IGame"/> (parallel to
/// <see cref="LaneEvaluation.EvaluateBanked"/>).
/// </summary>
internal static class BagRouting
{
  /// <summary>
  /// Collects every non-empty bag slot in walk order whose item is equipment or desynthable
  /// (including fish; plain materials are excluded), annotated with gearset, spiritbond, and
  /// materia protections. Returns null when the bag is unreadable. When the gearset module
  /// is unreadable, gearset protection is omitted and <see cref="BagBatch.GearsetsRead"/> is false.
  /// </summary>
  /// <param name="game">The Viewer: its bag, then its gearset ids.</param>
  /// <param name="shapeOf">The item's sheet facts, or null when the sheet has no such row (event items, special tokens).</param>
  internal static BagBatch? Variants(
    IGame game,
    Func<uint, ItemShape?> shapeOf,
    RoundScope? scope = null,
    Func<uint, bool, bool>? isPullIntent = null)
  {
    if (game.Bag is not { } bag) return null;
    var gearsetIds = game.GearsetItemIds;

    var routable = new List<RoutableSlot>();
    foreach (var slot in bag.Slots)
    {
      if (slot.ItemId == 0) continue;
      if (scope is not null
          && !scope.IsIncluded(slot.ItemId, slot.IsHq, isPullIntent?.Invoke(slot.ItemId, slot.IsHq) ?? false))
        continue;
      if (shapeOf(slot.ItemId) is not { } shape) continue;
      if (!shape.IsEquipment && !shape.IsDesynthable) continue;

      var gearsetKey = ItemVariant.Encode(slot.ItemId, slot.IsHq);
      routable.Add(new RoutableSlot(slot, new ItemProtections(
        InGearset: gearsetIds is not null && gearsetIds.Contains(gearsetKey),
        Spiritbond100: slot.Spiritbond >= 10000,
        HasMateria: slot.HasMateria)));
    }
    return new BagBatch(routable, gearsetIds is not null);
  }
}
