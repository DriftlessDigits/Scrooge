using System;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.DalamudServices;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Scrooge;

/// <summary>
/// Live-only retainer window actions (<c>RetainerList</c>, <c>SelectString</c>,
/// <c>RetainerSellList</c>, <c>RetainerHistory</c>, <c>ContextMenu</c>, <c>RetainerSell</c>,
/// and <c>ItemSearchResult</c>). Corresponding reads live in <c>LiveGame.Retainer.cs</c>.
///
/// <para>Navigation helpers follow <c>TaskManager</c> tri-state conventions
/// (<c>true</c> = done, <c>false</c> = retry, <c>null</c> = abort/not selectable).</para>
/// </summary>
internal sealed partial class LiveActor
{
  // ==========================================================================
  // The roster and the retainer's menu
  // ==========================================================================

  /// <summary>Clicks one row of the bell's roster - summons that retainer.</summary>
  /// <param name="roster">The RetainerList addon, found ready through the Viewer this step.</param>
  /// <param name="index">Retainer index in the RetainerList addon.</param>
  internal static unsafe void ClickRetainerRow(AtkUnitBase* roster, int index)
    => ECommons.Automation.Callback.Fire(roster, true, 2, index);

  /// <summary>Clicks "Sell items in your inventory" (entry 2) in the retainer's SelectString menu.</summary>
  internal static unsafe bool? ClickSellItems()
  {
    if (LiveGame.TryGetReadyWindow("SelectString", out var addon))
    {
      new AddonMaster.SelectString(addon).Entries[2].Select();
      return true;
    }
    else
      return false;
  }

  /// <summary>Closes the retainer's sell list.</summary>
  internal static unsafe bool? CloseRetainerSellList()
  {
    if (LiveGame.TryGetReadyWindow("RetainerSellList", out var addon))
    {
      addon->Close(true);
      return true;
    }
    else
      return false;
  }

  /// <summary>Closes the retainer's SelectString menu - dismisses the retainer.</summary>
  internal static unsafe bool? CloseRetainer()
  {
    if (LiveGame.TryGetReadyWindow("SelectString", out var addon))
    {
      addon->Close(true);
      return true;
    }
    else
      return false;
  }

  /// <summary>
  /// Clicks "Sale History" in the retainer SelectString menu.
  /// Index may vary - validate text before clicking in production.
  /// </summary>
  internal static unsafe bool? ClickSaleHistory()
  {
    if (LiveGame.TryGetReadyWindow("SelectString", out var addon))
    {
      var selectString = new AddonMaster.SelectString(addon);
      var entries = selectString.Entries;
      // Validate entry text before clicking (guard against menu changes in patches)
      if (entries.Length > 4 && entries[4].Text.Contains("sale history", StringComparison.OrdinalIgnoreCase))
      {
        entries[4].Select();
        return true;
      }
      Svc.Log.Warning("[GilTrack] SelectString[4] is not Sale History — skipping");
      return true; // skip silently, don't block the run
    }
    return false;
  }

  /// <summary>
  /// Closes the RetainerHistory (Sale History) addon using tri-state presence:
  /// present and ready closes (<c>true</c>); present while still loading retries
  /// (<c>false</c>) so a premature close does not leave it blocking <c>SelectString</c>;
  /// absent skips cleanly (<c>true</c>). TaskManager's timeout guards against permanent
  /// not-ready stalls.
  /// </summary>
  internal static unsafe bool? CloseSaleHistory()
  {
    if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("RetainerHistory", out var addon))
    {
      if (GenericHelpers.IsAddonReady(addon))
      {
        addon->Close(true);
        return true;
      }
      return false; // present but still loading - retry until ready, then close
    }
    return true; // never opened - skip path, don't block
  }

  // ==========================================================================
  // The sell list's rows and the context menu
  // ==========================================================================

  /// <summary>Clicks one sell-list row, which opens its context menu.</summary>
  /// <param name="itemIndex">Item index in the RetainerSellList addon.</param>
  internal static unsafe bool? OpenItemContextMenu(int itemIndex)
  {
    if (LiveGame.TryGetReadyWindow("RetainerSellList", out var addon))
    {
      Svc.Log.Debug($"Clicking item {itemIndex}");
      ECommons.Automation.Callback.Fire(addon, true, 0, itemIndex, 1); // click item
      return true;
    }

    return false;
  }

  /// <summary>
  /// Clicks "Return Items to Inventory" in the retainer sell list context menu.
  /// Returns the item from the MB listing to the player's inventory.
  /// Tri-state: true = clicked; false = menu not open yet (retry);
  /// null = menu open but entry missing/unselectable (caller fails closed).
  /// </summary>
  internal static unsafe bool? ClickReturnToInventory()
    => ClickContextMenuEntry("Return Items to Inventory");

  /// <summary>
  /// Clicks "Have Retainer Sell Items" in the context menu for an inventory item.
  /// Standalone version for triage flow (no PricingItem state dependency).
  /// Tri-state: true = clicked; false = menu not open yet (retry);
  /// null = menu open but entry missing (caller fails closed - never book a
  /// vendor sale that didn't happen).
  /// </summary>
  internal static unsafe bool? ClickVendorSellItem()
    => ClickContextMenuEntry("Have Retainer Sell Items");

  /// <summary>
  /// Selects a native context-menu entry by text via the proven AddonMaster
  /// pattern (native + enabled checks, canonical callback args) instead of a
  /// raw Callback.Fire - Dalamud-injected entries (Scrooge's own Ban button
  /// lives in this menu) carry callback index -1 and must never be fired at.
  /// </summary>
  private static unsafe bool? ClickContextMenuEntry(string entryText)
  {
    if (!LiveGame.TryGetReadyWindow("ContextMenu", out var addon))
      return false;

    var menu = new AddonMaster.ContextMenu((nint)addon);
    foreach (var entry in menu.Entries)
    {
      if (!entry.Text.Equals(entryText, StringComparison.OrdinalIgnoreCase))
        continue;
      if (entry.Select())
        return true;
      Svc.Log.Warning($"[Standing] '{entryText}' found but not selectable (native={entry.IsNativeEntry}, enabled={entry.Enabled})");
      addon->Close(true);
      return null;
    }

    Svc.Log.Warning($"[Standing] '{entryText}' not in context menu — entries: {string.Join(" | ", menu.Entries.Select(e => e.Text))}");
    addon->Close(true);
    return null;
  }

  /// <summary>
  /// Clicks one row of the context menu by its callback index - the raw click the
  /// pricing path's menu steps make once they have read which row to press.
  /// </summary>
  /// <param name="menu">The ContextMenu addon, found ready through the Viewer this step.</param>
  /// <param name="row">The row's index in the menu's entries.</param>
  internal static unsafe void ClickContextMenuRow(AtkUnitBase* menu, int row)
    => ECommons.Automation.Callback.Fire(menu, true, 0, row, 0, 0, 0);

  /// <summary>Closes a window the caller found through the Viewer this step (its close button, as a press).</summary>
  internal static unsafe void CloseWindow(AtkUnitBase* addon) => addon->Close(true);

  // ==========================================================================
  // The sell panel and the board's results window
  // ==========================================================================

  /// <summary>
  /// Closes the market-board results window if it is standing open. The pricing pass
  /// opened it; the sell panel underneath is what gets written.
  /// </summary>
  internal static unsafe void CloseItemSearchResult()
  {
    if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("ItemSearchResult", out var searchAddon))
      searchAddon->Close(true);
  }

  /// <summary>Clicks the sell panel's "Compare Prices" - the board read's ask.</summary>
  /// <param name="panel">The RetainerSell panel, found ready through the Viewer this step.</param>
  internal static unsafe void OpenComparePrices(AddonRetainerSell* panel)
    => ECommons.Automation.Callback.Fire(&panel->AtkUnitBase, true, 4);

  /// <summary>
  /// Registers <paramref name="handler"/> specifically on <c>RetainerSell</c>
  /// <see cref="AddonEvent.PostSetup"/> for the Post'n'Pinch hotkey so unrelated addons
  /// never trigger pricing requests. Unregister with <see cref="StopWatchingSellPanel"/>.
  /// </summary>
  internal static void WatchSellPanel(IAddonLifecycle.AddonEventDelegate handler)
    => Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "RetainerSell", handler);

  /// <summary>Switches off the sell-panel watch <see cref="WatchSellPanel"/> switched on.</summary>
  internal static void StopWatchingSellPanel(IAddonLifecycle.AddonEventDelegate handler)
    => Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "RetainerSell", handler);
}
