namespace Scrooge;

/// <summary>
/// Out-of-the-box settings for brand-new installs (no saved config file on disk).
/// Referenced by <c>Configuration</c> property initializers so existing saved
/// <c>Scrooge.json</c> files keep their saved values untouched during deserialization.
/// </summary>
internal static class FreshConfigDefaults
{
  internal const PriceFloorMode PriceFloorMode = Scrooge.PriceFloorMode.Vendor;
  internal const int MinimumListingPrice = 75;
  internal const UndercutMode UndercutMode = Scrooge.UndercutMode.Humanized;
  internal const int GetMbPricesDelayMs = 3000;
  internal const bool EnableJitter = true;
  internal const bool ShowPriceAdjustmentsMessages = false;
  internal const bool ShowRetainerNames = false;
  internal const bool ShowErrorsInChat = true;
  internal const int SealToGilRate = 8;
}
