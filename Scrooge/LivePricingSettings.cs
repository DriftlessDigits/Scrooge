namespace Scrooge;

/// <summary>
/// Reads active pricing knobs from <c>Plugin.Configuration</c> into a single immutable
/// <see cref="PricingSettings"/> snapshot so pricing passes, board feed, cached-post
/// re-checks, and previews read identical values.
///
/// <para>Reads for non-pricing decisions (<c>RoutingInputs</c>, <c>ListableInventoryScanner</c>,
/// <c>VendorRiderExecutor</c>, <c>BoardCache.StandingEvidence</c>, narrations, and the ban
/// list) remain at their respective call sites. Not linked into tests.</para>
/// </summary>
internal static class LivePricingSettings
{
  /// <summary>The pricing knobs as they stand now, the half-life resolved for <paramref name="itemId"/>.</summary>
  internal static PricingSettings Read(uint itemId)
  {
    var cfg = Plugin.Configuration;
    return new PricingSettings
    {
      UpwardRepriceMultiplier = cfg.UpwardRepriceMultiplier,
      LaneMinHistorySamples = cfg.LaneMinHistorySamples,
      LaneHalfLifeDays = LaneHalfLife.Resolve(itemId),
      HqPremiumPercent = cfg.HqPremiumPercent,
      SeatBudget = cfg.SeatBudget,
      HqPricing = cfg.HQ,
      PriceFloorMode = cfg.PriceFloorMode,
      MinimumListingPrice = cfg.MinimumListingPrice,
      UndercutMode = cfg.UndercutMode,
      UndercutAmount = cfg.UndercutAmount,
      HumanizedMaxPinch = cfg.HumanizedMaxPinch,
      UndercutSelf = cfg.UndercutSelf,
      EnableMaxPriceIncreaseCap = cfg.EnableMaxPriceIncreaseCap,
      MaxPriceIncreasePercentage = cfg.MaxPriceIncreasePercentage,
      StalePriceDays = cfg.StalePriceDays,
      AutoVendorSellOnPriceCheckFail = cfg.AutoVendorSellOnPriceCheckFail,
    };
  }
}
