using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Snapshots the player's four bags into a list of <see cref="ListableItem"/> -
/// THE GATE'S ANSWER about what could be listed right now.
///
/// Read-only. No mutations to game state.
/// </summary>
internal static class ListableInventoryScanner
{
  /// <summary>
  /// Returns every market-listable item across the player's bags (has market search
  /// category, tradeable, not banned, and matching optional scope/pull filters), carrying
  /// its routing verdict and Always Vendor flag. Shared by both the Hawk checklist and the
  /// Accountant's bell-stage row source so both agree on eligible items.
  ///
  /// Costs one bag scan plus one routing DB batch; call on refresh rather than per frame.
  /// </summary>
  internal static List<ListableItem> Scan(
    RoundScope? scope = null,
    IReadOnlySet<(uint ItemId, bool IsHq)>? pullIntents = null)
  {
    var inventory = new List<ListableItem>();
    var items = Svc.Data.GetExcelSheet<Item>();

    // Route-tag evidence doubles as the Last Sale column - one DB pass.
    var batch = RoutingInputService.BeginBatch();
    var lastSales = batch.LastSales;
    var staleCutoff = Plugin.Configuration.StalePriceDays > 0
        ? Durations.DaysAgo(Plugin.Clock.UnixSeconds(), Plugin.Configuration.StalePriceDays)
        : 0L;

    if (Plugin.Game.Bag is not { } bag) return inventory;

    var inScopeSlots = RoundScope.FilterSlots(
      bag.Slots,
      static s => s.ItemId,
      static s => s.IsHq,
      scope,
      Plugin.Configuration.BannedItemIds,
      pullIntents);

    foreach (var slot in inScopeSlots)
    {
      var itemId = slot.ItemId;
      var item = items.GetRow(itemId);

      // Must have a market board search category
      if (item.ItemSearchCategory.RowId == 0) continue;

      // Must not be inherently untradeable
      if (item.IsUntradable) continue;

      // HQ-aware ID for vendor list check
      var isHq = slot.IsHq;
      var fullId = ItemVariant.Encode(itemId, isHq);

      var hasLastSale = lastSales.TryGetValue((itemId, isHq), out var lastSale);

      inventory.Add(new ListableItem
      {
        ItemId = itemId,
        Name = item.Name.ToString(),
        Quantity = slot.Quantity,
        IsHq = isHq,
        Selected = false,
        IsAlwaysVendor = Plugin.Configuration.AlwaysVendorItemIds.Contains(fullId),
        Container = slot.Container,
        SlotIndex = slot.Index,
        LastSalePrice = hasLastSale ? lastSale.Price : 0,
        LastSaleStale = hasLastSale && staleCutoff > 0 && lastSale.Timestamp < staleCutoff,
        RouteTag = RoutingInputService.Collect(batch, itemId, isHq) is { } inputs
          ? RouteTagMap.Evaluate(inputs, batch)
          : new RouteTagMap.Result(RouteTagMap.Verdict.None, ""),
      });
    }

    return inventory.OrderBy(i => i.Name).ToList();
  }
}
