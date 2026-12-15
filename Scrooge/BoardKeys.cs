namespace Scrooge;

/// <summary>
/// Stable board keys identifying each bag slot or standing listing across refreshes and replays.
/// </summary>
internal static partial class BoardKeys
{
  /// <summary>A bag row keyed by container, slot, item ID, and HQ flag.</summary>
  internal static string Bag(string container, int slotIndex, uint itemId, bool isHq)
    => $"bag:{container}:{slotIndex}:{itemId}:{isHq}";

  /// <summary>A standing listing keyed by lane: item ID, HQ flag, and retainer name.</summary>
  internal static string Listed(uint itemId, bool isHq, string retainerName)
    => $"listed:{itemId}:{isHq}:{retainerName}";

  /// <summary>A standing item's lane key.</summary>
  internal static string Listed(PricingItem item) => Listed(item.ItemId, item.IsHq, item.RetainerName);
}
