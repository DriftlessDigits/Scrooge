namespace Scrooge;

/// <summary>
/// Run-summary accounting: what one processed listing contributes to the
/// "gil on market" total. Pure - linked into Scrooge.Tests.
///
/// A held reprice (below floor, lane held, no data, banned) keeps the current
/// listing price on the market, so only an applied or newly listed price replaces it.
///
/// <para><see cref="StandingAsk"/> lives beside <see cref="ListedUnitValue"/> so panel
/// pre-fill suppression and market-value accounting share the same rule.</para>
/// </summary>
internal static class ListingAccounting
{
  /// <summary>
  /// Returns the item's existing standing ask, or <c>null</c> when listing from bags.
  /// RetainerSell opens with a pre-filled price box: on Pinch reprices that number is the
  /// standing ask, whereas on bag listings (Hawk or Recon) it is the game's suggested
  /// placeholder with no standing listing behind it.
  /// </summary>
  /// <param name="listingFromBags">
  /// True when opening the panel from a bag slot rather than an existing listing.
  /// </param>
  internal static int? StandingAsk(int panelAsk, bool listingFromBags)
    => listingFromBags || panelAsk <= 0 ? null : panelAsk;

  /// <summary>
  /// Per-unit value this item leaves listed on the market after the run.
  /// 0 = nothing listed (skipped, vendored, or no known price).
  /// </summary>
  /// <param name="postedNothing">
  /// True for Recon passes and refused cached posts where nothing was listed on the board
  /// despite a pre-filled sell panel price, ensuring listing accounting returns <c>0</c>.
  /// </param>
  internal static int ListedUnitValue(
    PricingResult result, int? finalPrice, int? currentListingPrice, bool postedNothing = false)
  {
    if (postedNothing)
      return 0;

    if (result is PricingResult.Skipped or PricingResult.VendorSell)
      return 0;

    var current = currentListingPrice is int c && c > 0 ? c : 0;
    if (IsHeld(result))
      return current;

    return finalPrice is int applied && applied > 0 ? applied : current;
  }

  /// <summary>
  /// Total stack value in 64-bit gil so high-value stacks cannot overflow 32-bit multiplication.
  /// </summary>
  internal static long ListedStackValue(int unitPrice, int quantity)
    => unitPrice > 0 && quantity > 0 ? (long)unitPrice * quantity : 0L;

  /// <summary>
  /// Results where the run did not apply a new price - the listing stays on
  /// the market at its old price. Mirrors RunData.IsStandingResult plus Banned
  /// (observed, never repriced).
  /// </summary>
  internal static bool IsHeld(PricingResult result) => result switch
  {
    PricingResult.BelowFloor => true,
    PricingResult.CapBlocked => true,
    PricingResult.LaneHeld => true,
    PricingResult.NoData => true,
    PricingResult.Banned => true,
    _ => false,
  };

  /// <summary>
  /// Whether this pass genuinely evaluated the item and may self-heal open standing flags
  /// whose rules did not re-fire.
  ///
  /// <para><see cref="PricingResult.Skipped"/>, <see cref="PricingResult.Banned"/>, refused
  /// cached posts, and passes that threw (<paramref name="crashed"/>) never completed an
  /// evaluation and therefore close no flags. Evaluated holds and rejections
  /// (<see cref="PricingResult.LaneHeld"/>, <see cref="PricingResult.BelowFloor"/>,
  /// <see cref="PricingResult.CapBlocked"/>) count as evaluated.</para>
  /// </summary>
  /// <param name="crashed">True if the pass threw.</param>
  internal static bool Evaluated(PricingResult result, bool cachedPostRefused, bool crashed)
    => !crashed
       && !cachedPostRefused
       && result != PricingResult.Skipped
       && result != PricingResult.Banned;

  /// <summary>Which leg owns the single processed-item count for one item step.</summary>
  internal enum ProcessedStepKind
  {
    /// <summary>Pinch, Recon, Hawk listing/hold, or Standing reprice - ran through <c>PricingPassEnding</c>.</summary>
    PricingPass,
    /// <summary>Hawk pricing pass that fell back to vendor sell - handed off to the vendor path.</summary>
    HawkVendorFallback,
    /// <summary>Direct vendor sell (AlwaysVendor, routed vendor, or standing vendor).</summary>
    VendorSale,
    /// <summary>Standing pull to inventory.</summary>
    StandingPull,
  }

  /// <summary>
  /// Whether <c>PricingPassEnding</c> owns the processed-item increment for
  /// <paramref name="result"/>. Every outcome except <see cref="PricingResult.VendorSell"/>
  /// counts once in the pass ending; Hawk <c>VendorSell</c> cedes its count to the
  /// vendor-sale leg, and standing reprices add no second increment in
  /// <c>StandingOrchestrator</c>.
  /// </summary>
  internal static bool EndingOwnsProcessedIncrement(PricingResult result)
    => result != PricingResult.VendorSell;

  /// <summary>
  /// Returns the <c>(Ending, Executor)</c> processed-item increments emitted for one step.
  /// </summary>
  internal static (int Ending, int Executor) ProcessedIncrements(
    ProcessedStepKind step, PricingResult passResult = PricingResult.Applied)
    => step switch
    {
      ProcessedStepKind.PricingPass => EndingOwnsProcessedIncrement(passResult) ? (1, 0) : (0, 1),
      ProcessedStepKind.HawkVendorFallback => (EndingOwnsProcessedIncrement(PricingResult.VendorSell) ? 1 : 0, 1),
      ProcessedStepKind.VendorSale => (0, 1),
      ProcessedStepKind.StandingPull => (0, 1),
      _ => (0, 0),
    };
}
