using FFXIVClientStructs.FFXIV.Client.Game;
using Scrooge.Board;

namespace Scrooge;

internal static partial class BoardKeys
{
  /// <summary>A routed bag item's stable key across refreshes and replays.</summary>
  internal static string Bag(RoutedItem item)
    => Bag(((InventoryType)item.Container).ToString(), item.SlotIndex, item.ItemId, item.IsHq);
}
