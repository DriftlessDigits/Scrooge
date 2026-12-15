namespace Scrooge;

/// <summary>
/// Determines the minimum price floor when listing items.
/// Items priced below the floor are skipped during auto-pinch.
/// </summary>
public enum PriceFloorMode
{
  /// <summary>No price floor - list at any price.</summary>
  None,
  /// <summary>Skip if undercut price falls below vendor sell price (Item.PriceLow).</summary>
  Vendor,
  /// <summary>Skip if undercut price falls below 2x vendor sell price (Doman Enclave rate).</summary>
  DomanEnclave
}

/// <summary>
/// Identifies which floor rule bound an ask when the effective floor is evaluated as
/// <c>max(MinimumListingPrice, For(mode, vendor))</c>.
/// </summary>
internal enum FloorBinding
{
  /// <summary>No floor at all - nothing to clear.</summary>
  None,
  /// <summary>The player's own <c>MinimumListingPrice</c> bound.</summary>
  PlayerMinimum,
  /// <summary>The vendor's counter price bound.</summary>
  Vendor,
  /// <summary>Twice the vendor's counter - the Doman Enclave rate - bound.</summary>
  DomanEnclave,
}

/// <summary>
/// The one number a legal ask has to clear, and the rule that set it.
/// <c>0</c> means "no floor", the convention every caller has always read.
/// </summary>
internal readonly record struct EffectiveFloor(long Floor, FloorBinding Binding)
{
  /// <summary>
  /// THE ONE VERDICT. An honest ask - priced off the full lane, never clamped - is
  /// legal iff it clears this. Fail-loud by omission: nothing here rounds, nudges or
  /// raises the ask, because a clamped ask is a price nobody decided.
  /// </summary>
  internal bool Refuses(long honestAsk) => Floor > 0 && honestAsk < Floor;
}

/// <summary>
/// Single pure source of truth for price floor calculations across pricing passes,
/// board-feed sentinels, cached-post re-checks, and relist previews.
///
/// <para>Arithmetic only: accepts the floor mode, Lumina <c>PriceLow</c>, and configured
/// minimum listing price, returning <c>0</c> to mean no active floor.</para>
/// </summary>
internal static class PriceFloor
{
  /// <summary>
  /// The floor in gil for one item under one mode. <c>0</c> = no floor.
  /// Doman Enclave pays twice vendor, so its floor is twice vendor.
  /// </summary>
  internal static long For(PriceFloorMode mode, long vendorPrice) => mode switch
  {
    PriceFloorMode.None => 0L,
    PriceFloorMode.DomanEnclave => vendorPrice * 2,
    _ => vendorPrice,
  };

  /// <summary>
  /// Evaluates the unified price floor <c>max(MinimumListingPrice, For(mode, vendorPrice))</c>
  /// and returns the effective gil threshold along with which rule bound.
  ///
  /// <para>Ties resolve in favor of the mode floor (Vendor or Doman Enclave) so narration
  /// names the factual vendor/enclave rate rather than the player preference knob.</para>
  /// </summary>
  /// <param name="vendorPrice">The item's Lumina <c>PriceLow</c>, or null when unknown.</param>
  /// <param name="minimumListingPrice">The configured minimum; <c>0</c> = disabled.</param>
  internal static EffectiveFloor Effective(PriceFloorMode mode, long? vendorPrice, int minimumListingPrice)
  {
    var modeFloor = vendorPrice is long v && v > 0 ? For(mode, v) : 0L;
    var minimum = minimumListingPrice > 0 ? minimumListingPrice : 0L;

    if (modeFloor <= 0 && minimum <= 0)
      return new EffectiveFloor(0L, FloorBinding.None);

    if (modeFloor >= minimum)
      return new EffectiveFloor(modeFloor, mode == PriceFloorMode.DomanEnclave
        ? FloorBinding.DomanEnclave
        : FloorBinding.Vendor);

    return new EffectiveFloor(minimum, FloorBinding.PlayerMinimum);
  }
}
