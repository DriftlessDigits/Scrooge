using System.Collections.Generic;
using System.Text.RegularExpressions;
using ECommons;
using ECommons.UIHelpers.AddonMasterImplementations;
using ECommons.UIHelpers.AtkReaderImplementations;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Scrooge;

/// <summary>
/// Live-only retainer window readers (<c>RetainerList</c>, <c>RetainerSellList</c>,
/// <c>RetainerSell</c>, and <c>ContextMenu</c>). Corresponding clicks live in
/// <c>LiveActor.Retainer.cs</c>.
///
/// <para>Every native pointer traversal is null-guarded and returns null/false when an
/// addon is unavailable.</para>
/// </summary>
internal sealed unsafe partial class LiveGame
{
  // ==========================================================================
  // The bell's roster
  // ==========================================================================

  /// <summary>The roster's retainer rows, in display order (the index space its row click expects).</summary>
  internal static AddonMaster.RetainerList.Entry[] RetainerListEntries(AtkUnitBase* roster)
    => new AddonMaster.RetainerList(roster).Retainers;

  /// <summary>
  /// Reads the open <c>RetainerList</c> addon's retainer names in display order, or returns
  /// null when the roster addon is not open/ready or cannot be read.
  /// </summary>
  internal static string[]? TryReadRetainerListNames()
  {
    if (!TryGetReadyWindow("RetainerList", out var addon))
      return null;

    try
    {
      var entries = RetainerListEntries(addon);
      var names = new string[entries.Length];
      for (var i = 0; i < entries.Length; i++)
        names[i] = entries[i].Name;
      return names;
    }
    catch
    {
      return null;
    }
  }

  /// <summary>
  /// Reads the "Selling X items" count for a retainer from the RetainerList addon.
  /// Layout: base offset 3, 10 AtkValues per retainer, offset 6 = selling text.
  /// </summary>
  internal static int GetRetainerListingCount(AtkUnitBase* addon, int retainerIndex)
  {
    var atkIdx = 3 + (retainerIndex * 10) + 6;
    var sellingText = addon->AtkValues[atkIdx].GetValueAsString();
    var match = Regex.Match(sellingText, @"\d+");
    return match.Success ? int.Parse(match.Value) : 0;
  }

  // ==========================================================================
  // A retainer's sell list
  // ==========================================================================

  /// <summary>
  /// Every row of the open retainer's sell list (<see cref="SellListEntry"/>), raw and in display order - or null when
  /// the RetainerSellList addon isn't open and ready. The pinch's listing snapshot
  /// (<see cref="GilTracker.SnapshotListings"/>) banks it. Reads AtkValues directly:
  /// count at AtkValues[9], base 10, stride 13, slot index at offset 5.
  /// See: RetainerSellList Addon - AtkValue Map.md
  /// </summary>
  internal static List<SellListEntry>? ReadSellList()
  {
    if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("RetainerSellList", out var addon) || !GenericHelpers.IsAddonReady(addon))
      return null;

    var itemCount = addon->AtkValues[9].Int;
    var rows = new List<SellListEntry>();
    for (int i = 0; i < itemCount; i++)
    {
      var baseIdx = 10 + (i * 13);
      rows.Add(new SellListEntry(
        addon->AtkValues[baseIdx].Int,
        addon->AtkValues[baseIdx + 1].GetValueAsString(),
        addon->AtkValues[baseIdx + 2].Int,
        addon->AtkValues[baseIdx + 3].GetValueAsString(),
        addon->AtkValues[baseIdx + 5].Int));
    }
    return rows;
  }

  /// <summary>
  /// Visible sell-list row index of the first listing matching (itemId, isHq)
  /// on the open retainer, plus its stack quantity - or null when the item is
  /// no longer listed or the addon isn't ready. Reads the <c>RetainerSellList</c>
  /// addon rows directly (same AtkValue layout as <see cref="ReadSellList"/>) so the
  /// returned index matches the display order expected by row-click callbacks; the
  /// <c>RetainerMarket</c> container orders slots differently and must never be used
  /// for row targeting.
  /// </summary>
  internal static (int RowIndex, int Quantity)? SellListRow(uint itemId, bool isHq)
  {
    if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("RetainerSellList", out var addon)
        || !GenericHelpers.IsAddonReady(addon))
      return null;

    var itemCount = addon->AtkValues[9].Int;
    for (int i = 0; i < itemCount; i++)
    {
      var baseIdx = 10 + (i * 13);
      var iconId = addon->AtkValues[baseIdx].Int;
      var itemName = addon->AtkValues[baseIdx + 1].GetValueAsString();
      var payload = Communicator.RawItemNameToItemPayload(itemName);
      if (payload == null || payload.ItemId != itemId) continue;

      var rowHq = ItemVariant.IsHqIcon(iconId);
      if (rowHq != isHq) continue;

      var quantity = addon->AtkValues[baseIdx + 2].Int;
      return (i, quantity);
    }
    return null;
  }

  /// <summary>
  /// Row count of the RetainerSellList's list component, or null when the addon
  /// isn't open/ready or the node walk (NodeList[10] → list component) fails.
  /// </summary>
  internal static int? RetainerSellListLength()
  {
    if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("RetainerSellList", out var addon) || !GenericHelpers.IsAddonReady(addon))
      return null;
    if (addon->UldManager.NodeListCount <= 10) return null;

    var listNode = (AtkComponentNode*)addon->UldManager.NodeList[10];
    if (listNode == null) return null;
    var listComponent = (AtkComponentList*)listNode->Component;
    if (listComponent == null) return null;

    return listComponent->ListLength;
  }

  // ==========================================================================
  // The sell panel
  // ==========================================================================

  /// <summary>
  /// Finds the RetainerSell panel and reports whether it is ready to be read. The pricing
  /// pass and the board read read through this pointer, within their step; the writes go
  /// through the Actor, which finds the panel itself (<see cref="IActor.WriteAsk"/>,
  /// <see cref="IActor.ClosePanel"/>).
  /// </summary>
  internal static bool TryGetReadySellPanel(out AddonRetainerSell* panel)
  {
    if (GenericHelpers.TryGetAddonByName<AddonRetainerSell>("RetainerSell", out panel)
        && GenericHelpers.IsAddonReady(&panel->AtkUnitBase))
      return true;

    panel = null;
    return false;
  }

  /// <summary>Reads the panel's current asking price (the pre-filled or standing ask).</summary>
  internal static int ReadAskingPrice(AddonRetainerSell* retainerSell)
    => retainerSell->AskingPrice->Value;

  /// <summary>The panel's item name, raw (the SeString bytes, control characters and all).</summary>
  internal static string SellPanelItemName(AddonRetainerSell* retainerSell)
    => retainerSell->ItemName->NodeText.ToString();

  /// <summary>The panel's stack quantity (AtkValues[8]).</summary>
  internal static int SellPanelQuantity(AddonRetainerSell* retainerSell)
    => retainerSell->AtkValues[8].Int;

  // ==========================================================================
  // The context menu
  // ==========================================================================

  /// <summary>The context menu's entries, as ECommons reads them (the native rows, in their callback order).</summary>
  internal static ReaderContextMenu ContextMenu(AtkUnitBase* menu) => new ReaderContextMenu(menu);
}
