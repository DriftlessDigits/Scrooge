using System.Collections.Generic;
using ECommons;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Scrooge;

/// <summary>
/// Live-only window actions for <see cref="OccupancyTransition"/> and opening the
/// player's inventory when none of the inventory addons are visible.
/// </summary>
internal sealed partial class LiveActor
{
  /// <summary>
  /// Closes the first of <paramref name="names"/> the game holds, in order - unless that
  /// one is still loading, in which case nothing is pressed this time (wait, don't poke
  /// it). One close per call; the clear's next tick asks again.
  /// </summary>
  internal static unsafe void CloseFirstOpenWindow(IReadOnlyList<string> names)
  {
    foreach (var name in names)
    {
      if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var addon)) continue;
      if (!GenericHelpers.IsAddonReady(addon)) return; // still loading - wait, don't poke it
      addon->Close(true);
      return;
    }
  }

  /// <summary>
  /// Opens the player's Inventory window when no Inventory addon is already visible
  /// (never toggling an open bag shut). Skipped during replay or while outside a zone.
  /// </summary>
  internal static unsafe void EnsureInventoryOpen()
  {
#if DEBUG
    if (Plugin.Replay is not null) return;
#endif
    if (Plugin.Game.Territory == 0) return;

    string[] inventoryAddons = ["Inventory", "InventoryLarge", "InventoryExpansion"];
    foreach (var name in inventoryAddons)
    {
      if (LiveGame.IsVisible(name))
        return;
    }

    OpenInventoryWindow();
  }
}
