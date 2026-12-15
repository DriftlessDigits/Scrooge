using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Linq;
using static ECommons.UIHelpers.AtkReaderImplementations.ReaderContextMenu;

namespace Scrooge;

/// <summary>
/// Retainer navigation helpers carrying Round bookkeeping around window transitions, plus
/// the pure context-menu check. Window reads delegate to <c>LiveGame.Retainer.cs</c> and
/// clicks delegate to <c>LiveActor.Retainer.cs</c>.
/// All steps return bool? for TaskManager compatibility:
/// true = done, false = retry, null = not ready.
/// </summary>
internal static class GameNavigation
{
  /// <summary>
  /// Summons one retainer from the bell's roster: reads the row's name off the roster,
  /// names the retainer to the ledger, the chat and the gil tracker, then clicks the row.
  /// </summary>
  /// <param name="index">Retainer index in the RetainerList addon.</param>
  internal static unsafe bool? ClickRetainer(int index)
  {
    if (LiveGame.TryGetReadyWindow("RetainerList", out var addon))
    {
      var retainerName = LiveGame.RetainerListEntries(addon)[index].Name;

      Plugin.RunLog?.SetCurrentRetainer(retainerName);
      Communicator.PrintRetainerName(retainerName);
      GilTracker.SetRetainer(retainerName);

      LiveActor.ClickRetainerRow(addon, index);

      return true;
    }
    else
      return false;
  }

  /// <summary>
  /// Checks if an item is a mannequin item, by checking if there is
  /// the "adjust price" entry in the given <paramref name="contextMenuEntries"/>.
  /// </summary>
  /// <param name="contextMenuEntries">Context menu entries to check.</param>
  /// <returns>True if item is a mannequin item, false otherwise.</returns>
  internal static bool IsItemMannequin(List<ContextMenuEntry> contextMenuEntries)
  {
    return !contextMenuEntries.Any((e) => e.Name.Equals("adjust price", StringComparison.CurrentCultureIgnoreCase)
                                      || e.Name.Equals("preis ändern", StringComparison.CurrentCultureIgnoreCase)
                                      || e.Name.Equals("価格を変更する", StringComparison.CurrentCultureIgnoreCase)
                                      || e.Name.Equals("changer le prix", StringComparison.CurrentCultureIgnoreCase));
  }

  /// <summary>
  /// Right-clicks an item in the player's inventory by item ID.
  /// Scans all 4 inventory bags to find the first matching stack.
  /// Returns true when the item was found and its context menu opened,
  /// false when it isn't in the bags (yet) - the caller decides whether to
  /// retry (pulled items arrive on a server round-trip) or give up.
  /// Fail-closed: never reports success for an item it didn't find.
  /// </summary>
  internal static unsafe bool TryClickInventoryItemById(uint itemId, bool isHq)
  {
    // The read: the Viewer's whole bag, the first stack of this item at this quality.
    if (Plugin.Game.Bag is not { } bag || Bags.FirstOf(bag, itemId, isHq) is not { } slot)
      return false;

    // The act (the Actor's): open the slot's context menu.
    if (!LiveActor.OpenItemMenu(slot.Container, slot.Index))
    {
      Svc.Log.Warning("[Standing] Inventory agent unavailable — can't open context menu");
      return false;
    }
    return true;
  }
}
