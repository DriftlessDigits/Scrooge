namespace Scrooge;

/// <summary>
/// Canonical encoding for HQ item variants and HQ icon IDs using FFXIV's +1,000,000 offset.
/// Base item IDs and base icon IDs sit strictly below 1,000,000, so values at or above
/// <see cref="HqOffset"/> / <see cref="HqIconOffset"/> unambiguously denote HQ. Pure and Dalamud-free.
/// </summary>
internal static class ItemVariant
{
  /// <summary>Offset added to a base item ID to form its HQ variant ID.</summary>
  internal const uint HqOffset = 1_000_000u;

  /// <summary>Offset added to a base icon ID to form its HQ icon ID.</summary>
  internal const int HqIconOffset = 1_000_000;

  /// <summary>Encodes a base item ID and quality flag into the variant ID convention.</summary>
  internal static uint Encode(uint itemId, bool isHq) => isHq ? itemId + HqOffset : itemId;

  /// <summary>Decodes an encoded uint variant ID into its base item ID and HQ flag.</summary>
  internal static (uint ItemId, bool IsHq) Decode(uint variantId)
    => variantId >= HqOffset ? (variantId - HqOffset, true) : (variantId, false);

  /// <summary>Decodes an encoded long variant code into its base item ID and HQ flag.</summary>
  internal static (uint ItemId, bool IsHq) Decode(long code)
    => code >= HqOffset ? ((uint)(code - HqOffset), true) : ((uint)code, false);

  /// <summary>Decodes an encoded ulong variant code into its base item ID and HQ flag.</summary>
  internal static (uint ItemId, bool IsHq) Decode(ulong code)
    => code >= HqOffset ? ((uint)(code - HqOffset), true) : ((uint)code, false);

  /// <summary>True when a uint variant ID carries the HQ offset.</summary>
  internal static bool IsHqId(uint variantId) => variantId >= HqOffset;

  /// <summary>True when a long variant code carries the HQ offset.</summary>
  internal static bool IsHqId(long code) => code >= HqOffset;

  /// <summary>True when a ulong variant code carries the HQ offset.</summary>
  internal static bool IsHqId(ulong code) => code >= HqOffset;

  /// <summary>Encodes a base icon ID and quality flag into the HQ icon ID convention.</summary>
  internal static int EncodeIcon(int baseIconId, bool isHq) => isHq ? baseIconId + HqIconOffset : baseIconId;

  /// <summary>True when an icon ID carries the HQ icon offset.</summary>
  internal static bool IsHqIcon(int iconId) => iconId >= HqIconOffset;
}
