using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Scrooge.Windows;
using System;

namespace Scrooge;

/// <summary>
/// Context-menu steps and sell-panel identity/price readers for pricing runs. Direct
/// addon queries live on the Viewer (<c>LiveGame.Retainer.cs</c>) and clicks/writes/closes
/// live on the Actor (<c>LiveActor.Retainer.cs</c> and <see cref="IActor"/>); this class
/// coordinates step bookkeeping, skipped-item state, and read values.
///
/// <para><b>Game thread only.</b> Every step operates on live game windows inside
/// task-manager steps. No pricing decisions live here.</para>
///
/// <para>Stateless by design: panels are looked up by name when used and never cached
/// across task boundaries, matching <see cref="IActor.CancelPanelAfterThrow"/>.</para>
/// </summary>
internal static unsafe class RetainerPanelActions
{
  // --- Pinch run item interaction ---

  /// <summary>Clicks "Adjust Price" in the retainer sell list context menu. Detects mannequin items.</summary>
  internal static bool? ClickAdjustPrice()
  {
    if (LiveGame.TryGetReadyWindow("ContextMenu", out var addon))
    {
      var reader = LiveGame.ContextMenu(addon);
      if (!GameNavigation.IsItemMannequin(reader.Entries))
      {
        Svc.Log.Debug($"Clicking adjust price");
        LiveActor.ClickContextMenuRow(addon, 0);
      }
      else
      {
        Svc.Log.Debug("Current item is a mannequin item and will be skipped");
        var currentItem = Plugin.CurrentRun?.CurrentItem;
        if (currentItem != null) currentItem.Result = PricingResult.Skipped;
        LiveActor.CloseWindow(addon);
      }

      return true;
    }

    return false;
  }

  // --- Hawk run item interaction ---

  /// <summary>
  /// Right-clicks an item in the player's inventory to open the context menu.
  /// Uses AgentInventoryContext to open the context menu for a specific slot.
  /// </summary>
  internal static bool? ClickInventoryItem(ListableItem hawkItem)
  {
    // Safety check: verify the item is still in the expected slot. An unreadable bag or
    // page is no answer at all and steps on; a slot that no longer holds the item skips it.
    if (Plugin.Game.Bag is not { } bag || !bag.PageRead(hawkItem.Container)) return true;

    if (Bags.At(bag, hawkItem.Container, hawkItem.SlotIndex) is not { } slot
        || slot.ItemId != hawkItem.ItemId)
    {
      Svc.Log.Warning($"[HawkRun] {hawkItem.Name} no longer at expected slot — skipping");
      var currentItem = Plugin.CurrentRun?.CurrentItem;
      if (currentItem != null) currentItem.Result = PricingResult.Skipped;
      return true;
    }

    // The act (the Actor's): open the slot's context menu.
    if (!LiveActor.OpenItemMenu(hawkItem.Container, hawkItem.SlotIndex))
      Svc.Log.Warning($"[HawkRun] Inventory agent unavailable - can't open {hawkItem.Name}'s context menu");

    return true;
  }

  /// <summary>
  /// Clicks "Put Up for Sale" in the inventory context menu.
  /// If the option is missing, the sell list may be full or the item is bound.
  /// </summary>
  internal static bool? ClickPutUpForSale()
  {
    if (Plugin.CurrentRun?.CurrentItem?.Result == PricingResult.Skipped)
      return true;

    if (LiveGame.TryGetReadyWindow("ContextMenu", out var addon))
    {
      var reader = LiveGame.ContextMenu(addon);

      for (int i = 0; i < reader.Entries.Count; i++)
      {
        var name = reader.Entries[i].Name;
        if (name.Equals("Put Up for Sale", StringComparison.OrdinalIgnoreCase))
        {
          LiveActor.ClickContextMenuRow(addon, i);
          return true;
        }
      }

      // "Put Up for Sale" missing - sell list full or item is bound
      Svc.Log.Warning("[HawkRun] 'Put Up for Sale' not in context menu — sell list may be full or item is bound");
      var currentItem = Plugin.CurrentRun?.CurrentItem;
      if (currentItem != null) currentItem.Result = PricingResult.Skipped;
      LiveActor.CloseWindow(addon);
      return true;
    }
    return false;
  }

  /// <summary>
  /// Clicks "Have Retainer Sell Items" in the inventory context menu.
  /// Vendor-sells the item through the retainer at vendor price.
  /// </summary>
  internal static bool? ClickHaveRetainerSellItems()
  {
    if (Plugin.CurrentRun?.CurrentItem?.Result == PricingResult.Skipped)
      return true;

    if (LiveGame.TryGetReadyWindow("ContextMenu", out var addon))
    {
      var reader = LiveGame.ContextMenu(addon);

      for (int i = 0; i < reader.Entries.Count; i++)
      {
        var name = reader.Entries[i].Name;
        // English-only text match; non-English clients will not match and the item is skipped.
        if (name.Equals("Have Retainer Sell Items", StringComparison.OrdinalIgnoreCase))
        {
          LiveActor.ClickContextMenuRow(addon, i);
          return true;
        }
      }

      // Option missing - item may not be vendorable
      Svc.Log.Warning("[HawkRun] 'Have Retainer Sell Items' not in context menu");
      var currentItem = Plugin.CurrentRun?.CurrentItem;
      if (currentItem != null) currentItem.Result = PricingResult.Skipped;
      LiveActor.CloseWindow(addon);
      return true;
    }
    return false;
  }

  // --- The sell panel itself ---

  /// <summary>
  /// Reads the RetainerSell addon and populates PricingItem with identity + prices.
  /// Returns the raw item name (needed for chat messages with SeString control chars).
  /// </summary>
  /// <param name="listingFromBags">
  /// Whether this pass opened the panel over a BAG SLOT rather than a standing listing.
  /// The pinch is the one pass whose panel opens over a real ask; every other pass is
  /// looking at the game's pre-filled suggestion. Passed in rather than read off
  /// <c>Plugin.CurrentRun</c> here because this file does not ask what run it is in -
  /// see <see cref="ListingAccounting.StandingAsk"/> for what the answer decides.
  /// </param>
  internal static string PopulateItemFromAddon(
    AddonRetainerSell* retainerSell, PricingItem? currentItem, bool listingFromBags,
    out ItemPayload? itemPayload, out int listingQuantity)
  {
    var itemName = LiveGame.SellPanelItemName(retainerSell);
    var cleanName = Communicator.CleanItemName(itemName, out var isHq);
    itemPayload = Communicator.RawItemNameToItemPayload(itemName);
    if (itemPayload != null)
      GilTracker.GetItemCategory(itemPayload.ItemId);
    listingQuantity = LiveGame.SellPanelQuantity(retainerSell);

    if (currentItem != null)
    {
      currentItem.ItemName = cleanName;
      currentItem.IsHq = isHq;
      currentItem.ItemId = itemPayload?.ItemId ?? 0;
      currentItem.Quantity = listingQuantity;
      // Only the pinch opens the sell panel over a standing listing; every other pass
      // sees the game's pre-filled suggestion. Gating here via ListingAccounting.StandingAsk
      // keeps "current ask on the board" consistent across receipts, queue checks, and logs.
      currentItem.CurrentListingPrice =
        ListingAccounting.StandingAsk(LiveGame.ReadAskingPrice(retainerSell), listingFromBags: listingFromBags);
      currentItem.RetainerName = Plugin.CurrentRun?.CurrentRetainer ?? "";
      if (itemPayload != null)
        currentItem.VendorPrice = ItemCatalog.VendorPrice(itemPayload.ItemId);
    }

    return itemName;
  }
}
