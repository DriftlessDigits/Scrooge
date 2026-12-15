using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// The full answer the pricing spine gives for one lane: the window that
/// voted, the lane it built, the pace it read, and the decision it reached.
/// Callers that only want the number read <see cref="Decision"/>; the receipt
/// writer reads the rest.
/// </summary>
internal readonly record struct LaneAnswer(
  IReadOnlyList<LaneSale> Window,
  LaneModel? Lane,
  double? Velocity,
  LaneDecision Decision);

/// <summary>
/// The lane knobs as they stand at one read: the five settings the pinch and the
/// banked composition both price under. <see cref="LaneEvaluation.Config"/> turns them
/// into the <see cref="LaneConfig"/> the spine reads, once, for both callers.
/// </summary>
/// <param name="UpwardRepriceMultiplier">The dreamer line, as the knob stores it.</param>
/// <param name="MinHistorySamples">The fewest sales a lane prices off.</param>
/// <param name="HalfLifeDays">The item's sale-age half-life, already resolved for the item.</param>
/// <param name="HqPremiumPercent">The HQ premium over the NQ going rate, in percent as the knob stores it (clamped to 0-100 here).</param>
/// <param name="SeatBudget">How many seats the walk may step past.</param>
internal readonly record struct LaneSettings(
  float UpwardRepriceMultiplier, int MinHistorySamples, double HalfLifeDays, int HqPremiumPercent, int SeatBudget);

/// <summary>What the lane's decision comes to at the write.</summary>
internal enum AnchorOutcome
{
  /// <summary>The decision named no anchor: nothing is written here (the own-sales fallback may still price the item).</summary>
  NoAnchor,
  /// <summary>No lane anywhere: the decision held for thin history.</summary>
  HeldThinHistory,
  /// <summary>The anchor's write clears the floor: list at <see cref="AnchorVerdict.Price"/>.</summary>
  Written,
  /// <summary>The honest write is under the effective floor: no legal listing; <see cref="AnchorVerdict.Price"/> is the operand that lost.</summary>
  BelowFloor,
}

/// <summary>The write for a decision's anchor: the outcome, and the price written or refused (0 when no price was made).</summary>
internal readonly record struct AnchorVerdict(AnchorOutcome Outcome, int Price);

/// <summary>
/// Pure pricing spine composition shared by live pricing passes (captured board + sale
/// tape) and banked relist previews (banked board snapshot + banked sale ring):
/// 20-sale same-quality window, local lane, community fallback when local history is thin,
/// window velocity (with fallback), optional cross-quality HQ conviction lane, optional
/// NQ-plus-premium fallback, <see cref="LanePricing.Decide"/>, and local-clearing clamp
/// for borrowed community anchors.
///
/// <para>Pure and Dalamud-free (linked into <c>Scrooge.Tests</c>); callers supply
/// data and lazy provider delegates.</para>
/// </summary>
internal static class LaneEvaluation
{
  /// <param name="localSales">The local ring for this item - both qualities, any order.</param>
  /// <param name="board">
  /// Decision queue including own rows (<see cref="LanePricing.Decide"/> filters own rows).
  /// Combined quality for NQ items because buyers walk one physical queue, or HQ-only for
  /// HQ items.
  /// </param>
  /// <param name="itemIsHq">
  /// Quality of the item being priced, used to flag cross-quality board rows and gate the
  /// HQ conviction lane. Distinct from <paramref name="hqPricing"/> so an HQ item priced off
  /// an NQ lane still treats HQ rows accurately.
  /// </param>
  /// <param name="communityProvider">
  /// Lazy DC-scope settled sales provider invoked only when the local lane is too thin,
  /// preserving on-demand fetch queuing. Null or null result keeps evaluation local.
  /// </param>
  /// <param name="fallbackVelocityProvider">
  /// Lazy pace provider (packet or community stats rate) consulted only when no local sale
  /// window supplies velocity.
  /// </param>
  internal static LaneAnswer Evaluate(
    IReadOnlyList<LaneSale> localSales,
    List<LaneListing> board,
    bool itemIsHq,
    bool hqPricing,
    LaneConfig cfg,
    long now,
    Func<IReadOnlyList<LaneSale>?>? communityProvider,
    Func<double?>? fallbackVelocityProvider,
    long? currentPrice)
  {
    // Build local lane from the last twenty same-quality settled sales.
    var window = LanePricing.Window(localSales, hqPricing);
    var lane = LanePricing.BuildLane(window, hqPricing, cfg, now);

    // Substitute DC-scope community sale history only when the local lane is too thin.
    if (lane == null || lane.SampleCount < cfg.MinHistorySamples)
    {
      var communitySales = communityProvider?.Invoke();
      if (communitySales != null)
      {
        var communityLane = LanePricing.BuildLane(
          LanePricing.Window(communitySales, hqPricing), hqPricing, cfg, now, LaneSource.Community);
        if (communityLane != null && communityLane.SampleCount >= cfg.MinHistorySamples)
          lane = communityLane;
      }
    }

    // Derive velocity from the same local sale window when present; otherwise use fallback.
    var velocity = lane?.Source == LaneSource.Local
      ? LanePricing.VelocityPerDay(window)
      : null;
    velocity ??= fallbackVelocityProvider?.Invoke();

    // Build local-only HQ conviction lane for NQ pricing so cross-quality HQ rows are
    // only stepped over when supported by local HQ settled sales (fail closed otherwise).
    LaneModel? hqLane = null;
    if (!itemIsHq)
      hqLane = LanePricing.BuildLane(LanePricing.Window(localSales, isHq: true), isHq: true, cfg, now);

    // When HQ pricing is active and HQ history is silent, supply local NQ band top for
    // NQ-plus-premium pricing.
    long? nqBandTop = null;
    if (hqPricing && !LanePricing.CanSpeak(lane, cfg))
    {
      var nqLane = LanePricing.BuildLane(LanePricing.Window(localSales, isHq: false), isHq: false, cfg, now);
      if (LanePricing.CanSpeak(nqLane, cfg))
        nqBandTop = (long)Math.Round(nqLane!.BandHigh);
    }

    var decision = LanePricing.Decide(board, lane, velocity, cfg,
      currentPrice, hqLane, nqBandTop, itemIsHq);

    // Clamp borrowed community anchors against the highest local settled sale of the target quality.
    long maxLocalSettled = 0;
    foreach (var s in localSales)
      if (s.IsHq == hqPricing && s.UnitPrice > maxLocalSettled)
        maxLocalSettled = s.UnitPrice;
    decision = LanePricing.ClampToLocalClearing(decision, lane?.Source, maxLocalSettled);

    return new LaneAnswer(window, lane, velocity, decision);
  }

  /// <summary>
  /// THE BANKED COMPOSITION'S PURE HALF: the spine over the banked ring and the banked
  /// board snapshot, judged at <paramref name="clock"/>'s wall time. Overload defaulting
  /// <c>hqPricing</c> to <paramref name="isHq"/> for callers that do not pass the HQ toggle.
  /// </summary>
  internal static LaneAnswer EvaluateBanked(
    IClock clock,
    IReadOnlyList<SaleHistorySchema.BankedSale> salesRaw,
    IReadOnlyList<MarketEvents.BoardListing> snapshot,
    bool isHq,
    LaneConfig cfg,
    Func<IReadOnlyList<LaneSale>?>? communityProvider,
    Func<double?>? fallbackVelocityProvider,
    long? currentAsk)
    => EvaluateBanked(clock, salesRaw, snapshot, isHq, hqPricing: isHq, cfg,
      communityProvider, fallbackVelocityProvider, currentAsk);

  /// <summary>
  /// Pure banked composition with explicit <paramref name="hqPricing"/> parity: the board
  /// stays combined unless <paramref name="hqPricing"/> is true, matching live pricing
  /// (<c>settings.HqPricing &amp;&amp; isHq</c>).
  /// </summary>
  internal static LaneAnswer EvaluateBanked(
    IClock clock,
    IReadOnlyList<SaleHistorySchema.BankedSale> salesRaw,
    IReadOnlyList<MarketEvents.BoardListing> snapshot,
    bool isHq,
    bool hqPricing,
    LaneConfig cfg,
    Func<IReadOnlyList<LaneSale>?>? communityProvider,
    Func<double?>? fallbackVelocityProvider,
    long? currentAsk)
  {
    var sales = salesRaw.Select(r => new LaneSale(r.UnitPrice, r.SaleTime, r.IsHq)).ToList();
    var board = LaneListing.From(snapshot, hqPricing);

    return Evaluate(
      sales, board, itemIsHq: isHq, hqPricing: hqPricing, cfg, clock.UnixSeconds(),
      communityProvider, fallbackVelocityProvider, currentAsk);
  }

  /// <summary>
  /// Honest relist preview price for the Listed tab's List cell, or null when the spine
  /// holds or the effective floor refuses the ask. Previews a listing anchor as 1 gil below
  /// the target row without applying live undercut randomization.
  /// </summary>
  /// <param name="floor">Pre-resolved effective floor (<c>max(minimum, mode floor)</c>) matching live pricing.</param>
  internal static long? HonestRelist(in LaneDecision decision, EffectiveFloor floor)
    => HonestAsk(decision) is long price && !floor.Refuses(price) ? price : null;

  /// <summary>
  /// The honest ask BEFORE the floor: one gil under a listing anchor (or a
  /// cross-quality row, floored at 1 gil), the lane's own line otherwise; null on
  /// a hold. The write (<see cref="ListWrite"/>) carries this so the router can ask
  /// the floor question itself, with the floor it already resolved - the relist
  /// preview above asks it here instead.
  /// </summary>
  internal static long? HonestAsk(in LaneDecision decision)
  {
    if (decision.Anchor is not long anchor || anchor <= 0)
      return null;
    return decision.AnchorIsListing || decision.CrossQualityCapped
      ? LanePricing.StepUnder(anchor)
      : anchor;
  }

  /// <summary>
  /// The <see cref="LaneConfig"/> the spine prices under, from the lane knobs as they
  /// stand. The pinch (<c>ItemPricingPipeline</c>) and the banked composition's caller
  /// (<c>BoardCache.EvaluateBanked</c>) both build theirs here, so the two can never
  /// read the knobs two ways.
  /// </summary>
  internal static LaneConfig Config(LaneSettings settings) => new()
  {
    DreamerMult = settings.UpwardRepriceMultiplier,
    MinHistorySamples = settings.MinHistorySamples,
    HalfLifeDays = settings.HalfLifeDays,
    HqPremiumPct = Math.Clamp(settings.HqPremiumPercent, 0, 100) / 100.0,
    SeatBudget = settings.SeatBudget,
  };

  /// <summary>
  /// Applies the undercut delegate (for listing anchors) and effective floor check to a
  /// <see cref="LaneDecision"/>. Returns <see cref="AnchorOutcome.HeldThinHistory"/> or
  /// <see cref="AnchorOutcome.NoAnchor"/> without calling <paramref name="floor"/>;
  /// cross-quality anchors force strictly-under pricing so NQ never matches a better HQ row.
  /// </summary>
  /// <param name="decision">The spine's decision.</param>
  /// <param name="undercutListing">The undercut write for a foreign listing: (anchor price, cross-quality) to the written price.</param>
  /// <param name="floor">The effective floor, read when the write needs it.</param>
  internal static AnchorVerdict WriteAnchor(LaneDecision decision, Func<int, bool, int> undercutListing, Func<EffectiveFloor> floor)
  {
    if (decision.Outcome == LaneOutcome.HeldThinHistory)
      return new AnchorVerdict(AnchorOutcome.HeldThinHistory, 0);
    if (decision.Anchor is not long anchor)
      return new AnchorVerdict(AnchorOutcome.NoAnchor, 0);

    var anchorInt = (int)Math.Min(anchor, int.MaxValue);
    var price = decision.AnchorIsListing
      ? undercutListing(anchorInt, decision.CrossQualityCapped)
      : anchorInt;

    return floor().Refuses(price)
      ? new AnchorVerdict(AnchorOutcome.BelowFloor, price)
      : new AnchorVerdict(AnchorOutcome.Written, price);
  }
}
