using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Core lane pricing model: recency-weighted clearing price from settled sales sets the
/// reference lane, and live board listings determine queue positioning.
///
/// Pure decision core: no game reads, storage, or plugin statics. Inputs arrive as
/// snapshots and decisions return as immutable records. Linked into <c>Scrooge.Tests</c>.
/// </summary>

/// <summary>One settled sale feeding a lane (MB history packet or community history).</summary>
internal readonly record struct LaneSale(long UnitPrice, long Timestamp, bool IsHq);

/// <summary>
/// One live board listing at decision time. <see cref="IsHq"/> preserves raw listing
/// quality so <see cref="LanePricing.Decide"/> can flag cross-quality competition on NQ walks.
/// </summary>
internal readonly record struct LaneListing(long UnitPrice, bool IsOwn, bool IsHq = false)
{
  /// <summary>True when a listing of quality <paramref name="isHq"/> belongs in a lane configured for <paramref name="hqOnly"/>.</summary>
  internal static bool InLane(bool isHq, bool hqOnly) => !hqOnly || isHq;

  /// <summary>Projects listing rows into <see cref="LaneListing"/> entries filtered by <paramref name="hqOnly"/>.</summary>
  internal static List<LaneListing> From<T>(
    IEnumerable<T> source,
    bool hqOnly,
    Func<T, long> priceOf,
    Func<T, bool> isOwnOf,
    Func<T, bool> isHqOf)
  {
    var result = new List<LaneListing>();
    foreach (var item in source)
    {
      var isHq = isHqOf(item);
      if (!InLane(isHq, hqOnly)) continue;
      result.Add(new LaneListing(priceOf(item), isOwnOf(item), isHq));
    }
    return result;
  }

  /// <summary>Projects board snapshot listings into <see cref="LaneListing"/> entries filtered by <paramref name="hqOnly"/>.</summary>
  internal static List<LaneListing> From(IReadOnlyList<MarketEvents.BoardListing> snapshot, bool hqOnly)
    => From(snapshot, hqOnly, static l => l.UnitPrice, static l => l.IsOwn, static l => l.IsHq);
}

/// <summary>Where the lane's evidence came from. Community lanes are always labeled.</summary>
internal enum LaneSource { Local, Community }

/// <summary>Which named doubt a board walk acted through rather than pricing smoothly.</summary>
internal enum DoubtBranch
{
  /// <summary>The spine priced cleanly; no special doubt applied.</summary>
  None,
  /// <summary>Neither local nor community history had enough settled sales to speak.</summary>
  NoTape,
  /// <summary>Below-band cheapest sellers were not clearly outnumbered by competitors behind them.</summary>
  DeadHeat,
  /// <summary>A better-quality listing stood inside the lane's front cluster.</summary>
  UnconvictableHq,
}



/// <summary>
/// Lane decision outcomes across board positioning and sale-history evaluation.
/// </summary>
internal enum LaneOutcome
{
  /// <summary>Cut in front of the cheapest cluster on the board.</summary>
  Undercut,
  /// <summary>Stepped over lone or outnumbered below-band crashers, then undercut the next cluster.</summary>
  CrazySkipped,
  /// <summary>No foreign sellers in the queue: listed at the top of demonstrated clearing.</summary>
  EmptyBoard,
  /// <summary>Empty board and insufficient sale history: hold rather than guess a price.</summary>
  HeldThinHistory,
  /// <summary>Empty board and thin HQ history: priced from local NQ clearing plus the HQ premium.</summary>
  PremiumFromNq,
}

/// <summary>A built lane: the recency-weighted clearing price and its confidence.</summary>
internal sealed record LaneModel
{
  public required double Median { get; init; }
  public required int SampleCount { get; init; }
  /// <summary>Weighted mean age of the evidence in days.</summary>
  public required double WeightedAgeDays { get; init; }
  public required LaneSource Source { get; init; }
  /// <summary>
  /// Lower band edge (weighted p25 of settled sales). Measures dispersion within the sale
  /// window; equals <see cref="Median"/> when only one sale exists.
  /// </summary>
  public double BandLow { get; init; }
  /// <summary>Upper band edge (weighted p75 of settled sales).</summary>
  public double BandHigh { get; init; }
}

/// <summary>
/// Configuration parameters for <see cref="LanePricing.BuildLane"/> and
/// <see cref="LanePricing.Decide"/>.
/// </summary>
internal sealed record LaneConfig
{
  /// <summary>Multiplier above median at which foreign listings are flagged in census/narration while remaining in the walk queue.</summary>
  public double DreamerMult { get; init; } = 3.0;
  public int MinHistorySamples { get; init; } = 3;
  /// <summary>Recency weighting half-life in days (default 30d).</summary>
  public double HalfLifeDays { get; init; } = 30.0;
  /// <summary>
  /// Configured HQ markup percentage over local NQ clearing (<see cref="LaneModel.BandHigh"/>)
  /// used when pricing HQ on an empty board with insufficient HQ sale history.
  /// </summary>
  public double HqPremiumPct { get; init; } = 0.25;
  /// <summary>
  /// Maximum foreign listings the walk may step behind. Deeper steps exceed confidence
  /// bounds and fall back to the front of the queue.
  /// </summary>
  public int SeatBudget { get; init; } = 4;
}

/// <summary>
/// Queue and tape census derived from the price-sorted foreign queue and active lane.
///
/// <para>Seats are 1-based price ranks over foreign listings only (matching asks share the
/// same rank). <see cref="Seat"/> 0 indicates a hold (no ask written);
/// <see cref="PriorSeat"/> 0 indicates the item was not listed on the board.</para>
/// </summary>
internal readonly record struct LaneCensus(
  int Sellers,
  int Seat,
  int PriorSeat,
  /// <summary>Foreign rows from our seat up to the dreamer flag threshold, used by the self-crasher seat check (flagged rows remain in <see cref="Sellers"/>).</summary>
  int Competitors,
  long? CompetitorFloor,
  long? CompetitorCeiling,
  /// <summary>Foreign listings above <see cref="LaneConfig.DreamerMult"/> times median (counted and narrated, still walked normally).</summary>
  int Dreamers,
  double? BandLow,
  double? BandHigh,
  int SaleCount,
  double? PerDay,
  /// <summary>
  /// Lane median carried for spread calculation (<see cref="LanePricing.BandSpread"/>); null when no lane spoke.
  /// </summary>
  double? Median = null,
  /// <summary>
  /// Active <see cref="LaneConfig.DreamerMult"/> multiple so narration matches the configured flag threshold.
  /// </summary>
  double DreamerMult = 3.0);

/// <summary>Lane decision verdict: anchor, positioning classification, census, and plain-language evidence.</summary>
internal sealed record LaneDecision
{
  public required LaneOutcome Outcome { get; init; }
  /// <summary>Null = held (keep-price-and-flag at the pinch, don't-auto-price in a Hawk run).</summary>
  public long? Anchor { get; init; }
  /// <summary>True = anchor is a board listing to undercut; false = an absolute lane price, list as-is.</summary>
  public bool AnchorIsListing { get; init; }
  /// <summary>
  /// True when the anchor is a cross-quality (HQ) listing ahead of an NQ item, requiring
  /// <see cref="LanePricing.StrictlyUnder"/> rather than matching.
  /// </summary>
  public bool CrossQualityCapped { get; init; }
  /// <summary>How many below-band crashers the walk stepped over to reach the anchor.</summary>
  public int CraziesSkipped { get; init; }
  /// <summary>How many foreign rows agree with the anchor's neighborhood, itself included. 1 = a row with no company.</summary>
  public int ClusterSize { get; init; }
  /// <summary>
  /// Total foreign competitors standing behind a stepped-over pack (0 when no pack step fired).
  /// </summary>
  public int CrowdBehind { get; init; }
  /// <summary>
  /// Gil price spans for the stepped-over prefix (if any) and the target anchor cluster; null when absent.
  /// </summary>
  public long? CrasherFloor { get; init; }
  public long? CrasherCeiling { get; init; }
  public long? ClusterFloor { get; init; }
  public long? ClusterCeiling { get; init; }
  /// <summary>
  /// Named uncertainty condition encountered during evaluation, or <see cref="DoubtBranch.None"/>
  /// for confident decisions.
  /// </summary>
  public DoubtBranch Doubt { get; init; }
  /// <summary>
  /// Board and tape census at decision time; defaults to all zeros for synthetic decisions
  /// constructed outside <see cref="LanePricing.Decide"/>.
  /// </summary>
  public LaneCensus Census { get; init; }
  public required string Evidence { get; init; }
}

internal static class LanePricing
{
  /// <summary>
  /// Maximum number of recent same-quality sales included in the going-rate window.
  /// Count-based rather than age-based so fast and slow movers both weight by recency
  /// (<see cref="LaneConfig.HalfLifeDays"/>) without cutting shorter regimes.
  /// </summary>
  internal const int WindowSales = 20;

  /// <summary>
  /// Selects up to <see cref="WindowSales"/> newest quality-matched settled sales. Shared by
  /// local lanes, community fallback lanes, HQ conviction lanes, and NQ-premium lanes.
  /// </summary>
  internal static List<LaneSale> Window(IEnumerable<LaneSale> sales, bool isHq)
    => sales.Where(s => s.IsHq == isHq)
            .OrderByDescending(s => s.Timestamp)
            .Take(WindowSales)
            .ToList();

  /// <summary>
  /// Sales per day derived across the same <paramref name="window"/> that sets the lane,
  /// floored at 0.5 days to prevent burst timestamps from inflating the rate; null if empty.
  /// </summary>
  internal static double? VelocityPerDay(IReadOnlyList<LaneSale> window)
  {
    if (window.Count == 0)
      return null;

    long newest = long.MinValue, oldest = long.MaxValue;
    foreach (var s in window)
    {
      if (s.Timestamp > newest) newest = s.Timestamp;
      if (s.Timestamp < oldest) oldest = s.Timestamp;
    }

    var spanDays = Math.Max((newest - oldest) / (double)Durations.DaySeconds, 0.5);
    return window.Count / spanDays;
  }

  /// <summary>
  /// Build the lane from settled sales: recency-weighted median, the p25-p75
  /// band around it, sample count, weighted evidence age. Quality-aware - an HQ
  /// lane is built from HQ sales only. Recency discounting inside the window,
  /// never a hard age cutoff. Returns null when no quality-matching sales exist.
  ///
  /// <para>A dumb function over whatever list it is handed: the caller draws
  /// the electorate (<see cref="Window"/>). Everything here reads the evidence
  /// it was given and nothing else.</para>
  /// </summary>
  public static LaneModel? BuildLane(IReadOnlyList<LaneSale> sales, bool isHq, LaneConfig cfg, long nowUnix, LaneSource source = LaneSource.Local)
  {
    var lane = new List<(double Price, double Weight, double AgeDays)>();
    foreach (var sale in sales)
    {
      if (sale.IsHq != isHq)
        continue;
      var ageDays = Math.Max(0, (nowUnix - sale.Timestamp) / (double)Durations.DaySeconds);
      var weight = Math.Pow(2, -ageDays / cfg.HalfLifeDays);
      lane.Add((sale.UnitPrice, weight, ageDays));
    }

    if (lane.Count == 0)
      return null;

    lane.Sort((a, b) => a.Price.CompareTo(b.Price));
    var totalWeight = lane.Sum(s => s.Weight);
    // One sorted walk, three crossings: the band is the median's own walk asked
    // two more questions, so it costs a comparison each and no second sort.
    var q = WeightedQuantiles(lane.Select(s => (s.Price, s.Weight)).ToList(), [0.25, 0.5, 0.75]);

    return new LaneModel
    {
      Median = q[1],
      BandLow = q[0],
      BandHigh = q[2],
      SampleCount = lane.Count,
      WeightedAgeDays = lane.Sum(s => s.Weight * s.AgeDays) / totalWeight,
      Source = source,
    };
  }

  /// <summary>
  /// Weighted quantiles off ONE cumulative-weight walk. <paramref name="ascending"/>
  /// must be sorted by price and <paramref name="quantiles"/> must be ascending
  /// too - the walk crosses each threshold in turn and never restarts.
  ///
  /// <para>The lane's median has always been "the price where half the weight
  /// sits below"; a quantile is the same sentence with a different fraction, so
  /// the band and the median are one measurement read at three depths.</para>
  ///
  /// <para>An empty list returns zeros - the caller has already decided whether
  /// no evidence is an answer.</para>
  /// </summary>
  internal static double[] WeightedQuantiles(IReadOnlyList<(double Price, double Weight)> ascending, double[] quantiles)
  {
    var results = new double[quantiles.Length];
    if (ascending.Count == 0)
      return results;

    var totalWeight = 0.0;
    foreach (var s in ascending)
      totalWeight += s.Weight;

    var top = ascending[^1].Price;
    for (var k = 0; k < results.Length; k++)
      results[k] = top; // never crossed = the whole distribution sat below it

    var cumulative = 0.0;
    var next = 0;
    foreach (var s in ascending)
    {
      cumulative += s.Weight;
      while (next < quantiles.Length && cumulative >= totalWeight * quantiles[next])
      {
        results[next] = s.Price;
        next++;
      }
      if (next >= quantiles.Length)
        break;
    }

    return results;
  }

  /// <summary>
  /// Maximum relative band width ((BandHigh - BandLow) / Median) for a 2-sale lane to speak
  /// via <see cref="CanSpeak"/> rather than holding as insufficient history.
  /// </summary>
  internal const double TightSpreadPct = 0.10;

  /// <summary>
  /// Threshold above which <see cref="BandSpread"/> characterizes a lane's sale dispersion
  /// as wide/disagreeing (50% of median). Kept constant rather than user-configurable so
  /// diagnostic descriptions of evidence stay consistent.
  /// </summary>
  internal const double ScatteredBandPct = 0.50;

  /// <summary>
  /// Normalized band spread (<c>(bandHigh - bandLow) / median</c>), returning <c>0.0</c>
  /// when no valid band exists so absent bands do not read as dispersed.
  /// </summary>
  internal static double BandSpread(double? bandLow, double? bandHigh, double? median)
    => bandLow is double low && bandHigh is double high && median is double mid
       && mid > 0 && high >= low
      ? (high - low) / mid
      : 0.0;

  /// <summary>
  /// Relative price proximity defining a cluster neighborhood (25%): used for lone-crazy
  /// company checks, own-ask vouching, pack-ceiling gap tests, and cluster span bounds.
  /// </summary>
  internal const double ClusterNearPct = 0.25;

  /// <summary>
  /// True when a held ask stands more than <see cref="ClusterNearPct"/> below the cheapest
  /// reachable competitor (<see cref="LaneCensus.CompetitorFloor"/>), signaling that our own
  /// listing reads as a lone crasher. Flagged rows above the dreamer line are excluded so
  /// extreme outliers never trigger this check.
  /// </summary>
  internal static bool HeldAskReadsAsCrasher(long ask, in LaneCensus census)
    => ask > 0
       && census.Competitors > 0
       && census.CompetitorFloor is long floor
       && ask * (1 + ClusterNearPct) < floor;

  /// <summary>
  /// Relative threshold (50%) below both the next queue row and the band floor (<see cref="LaneModel.BandLow"/>)
  /// required to classify a listing or prefix pack as a lowball crasher.
  /// </summary>
  internal const double FarBelowPct = 0.5;

  private static readonly IComparer<MarketEvents.BoardListing> BuyerOrderNq = Comparer<MarketEvents.BoardListing>.Create(
    static (a, b) => CompareBuyerOrder(a.UnitPrice, IsCrossQuality(a.IsHq, false), b.UnitPrice, IsCrossQuality(b.IsHq, false)));

  private static readonly IComparer<MarketEvents.BoardListing> BuyerOrderHq = Comparer<MarketEvents.BoardListing>.Create(
    static (a, b) => CompareBuyerOrder(a.UnitPrice, IsCrossQuality(a.IsHq, true), b.UnitPrice, IsCrossQuality(b.IsHq, true)));

  /// <summary>True when an HQ listing stands ahead of an NQ item in the same physical buyer queue.</summary>
  internal static bool IsCrossQuality(bool listingIsHq, bool itemIsHq) => listingIsHq && !itemIsHq;

  /// <summary>Compares queue entries in buyer purchase order: ascending price, cross-quality first on ties.</summary>
  internal static int CompareBuyerOrder(long priceA, bool crossA, long priceB, bool crossB)
    => priceA != priceB ? priceA.CompareTo(priceB) : crossB.CompareTo(crossA);

  /// <summary>Comparer ordering board listings in buyer purchase order for an item of quality <paramref name="itemIsHq"/>.</summary>
  internal static IComparer<MarketEvents.BoardListing> BuyerOrder(bool itemIsHq)
    => itemIsHq ? BuyerOrderHq : BuyerOrderNq;

  /// <summary>
  /// Pure queue walk and pricing decision shared by live passes and banked previews.
  /// Uses live board listings for positioning (stepping over lone lowballs or outnumbered
  /// below-band packs within <see cref="LaneConfig.SeatBudget"/>) while keeping settled
  /// sales as the clearing witness and empty-board fallback. Holds only when both the
  /// board and the tape are silent.
  /// </summary>
  /// <param name="hqLane">
  /// Local HQ sale lane when pricing NQ against a combined board. Cross-quality HQ rows
  /// are only stepped over when convicted by local HQ sales; without an HQ lane they stay
  /// competitors so NQ undercuts them (<see cref="StrictlyUnder"/>). Null for HQ walks.
  /// </param>
  /// <param name="itemIsHq">
  /// Quality of the item being priced (distinct from lane quality so an HQ item priced
  /// off an NQ lane still treats HQ rows as same-tier).
  /// </param>
  /// <param name="nqBandTop">
  /// Local NQ <see cref="LaneModel.BandHigh"/> used only when pricing HQ on an empty board
  /// with insufficient HQ sales, applying <see cref="LaneConfig.HqPremiumPct"/>.
  /// </param>
  public static LaneDecision Decide(
    IReadOnlyList<LaneListing> board, LaneModel? lane, double? velocityPerDay, LaneConfig cfg,
    long? currentPrice = null, LaneModel? hqLane = null, long? nqBandTop = null, bool itemIsHq = false)
  {
    // Exclude own listings so stale own asks never anchor or block upward reprices.
    // Flag cross-quality HQ listings standing in an NQ queue.
    var queue = new List<(long Price, bool Cross)>();
    foreach (var listing in board)
      if (!listing.IsOwn)
        queue.Add((listing.UnitPrice, IsCrossQuality(listing.IsHq, itemIsHq)));
    // On price ties, order cross-quality listings first because buyers prefer HQ at equal price.
    queue.Sort((a, b) => CompareBuyerOrder(a.Price, a.Cross, b.Price, b.Cross));

    // HQ settled-sale floor for convicting cross-quality HQ rows on NQ walks.
    var hqSpeaks = !itemIsHq && CanSpeak(hqLane, cfg);
    double? hqMemoryLow = hqSpeaks ? hqLane!.BandLow : null;

    var n = lane?.SampleCount ?? 0;
    var tapeSpeaks = CanSpeak(lane, cfg);
    // Only local sale history satisfies the local-tape census check (community lanes flag NoTape).
    var localTapeSpoke = tapeSpeaks && lane!.Source == LaneSource.Local;

    // Lower clearing band used by lone-crazy and pack conviction checks; null if silent.
    double? memoryLow = tapeSpeaks ? lane!.BandLow : null;

    var band = BandLine(lane, tapeSpeaks, velocityPerDay);

    // Rows above DreamerMult * median stay in the walk queue and are counted/narrated in
    // Dreamers; without a speaking tape there is no dreamer threshold.
    double? dreamerLine = tapeSpeaks ? lane!.Median * cfg.DreamerMult : null;

    // Count all rows above the dreamer line across the sorted queue.
    var dreamerIndex = queue.Count;
    if (dreamerLine is double past)
      for (var i = 0; i < queue.Count; i++)
        if (queue[i].Price > past) { dreamerIndex = i; break; }
    var dreamers = queue.Count - dreamerIndex;

    // Compute existing listing's 1-based rank in the foreign queue.
    var priorSeat = SeatOf(queue, currentPrice);

    LaneCensus Census(int seat)
    {
      // A hold took no seat, so its census reports the WHOLE reachable line rather
      // than a slice of it - there is no "from here up" without a here.
      var from = seat > 0 ? Math.Min(seat - 1, dreamerIndex) : 0;
      var competitors = dreamerIndex - from;
      return new LaneCensus(
        Sellers: queue.Count,
        Seat: seat,
        PriorSeat: priorSeat,
        Competitors: competitors,
        CompetitorFloor: competitors > 0 ? queue[from].Price : null,
        CompetitorCeiling: competitors > 0 ? queue[dreamerIndex - 1].Price : null,
        Dreamers: dreamers,
        DreamerMult: cfg.DreamerMult,
        BandLow: tapeSpeaks ? lane!.BandLow : null,
        BandHigh: tapeSpeaks ? lane!.BandHigh : null,
        SaleCount: n,
        PerDay: velocityPerDay,
        Median: tapeSpeaks ? lane!.Median : null);
    }

    // --- Classify the queue prefix: below-band packs vs lone crashers -------
    // Contiguous prefix rows below FarBelowPct of their respective quality floor form a
    // pack when count >= 2; an unconvicted cross-quality HQ row terminates the pack so
    // NQ never steps over unproven HQ listings.
    var packSize = 0;
    var hqInPack = 0;
    if (memoryLow is double bandFloor)
      while (packSize < queue.Count
             && !AskVouchesFor(queue[packSize].Price, currentPrice, memoryLow)
             && (queue[packSize].Cross
               ? hqMemoryLow is double hqFloor && queue[packSize].Price < hqFloor * FarBelowPct
               : queue[packSize].Price < bandFloor * FarBelowPct))
      {
        if (queue[packSize].Cross) hqInPack++;
        packSize++;
      }

    var skipped = 0;
    var idx = -1;
    var crowdBehind = 0;
    var deadHeat = false;
    string? packStory = null;
    if (packSize >= 2)
    {
      var crowd = queue.Count - packSize;
      // Require a ClusterNearPct gap between the pack ceiling and the next row;
      // contiguous prices form one continuous queue anchored at the front.
      var packHasGap = packSize < queue.Count
        && queue[packSize].Price > queue[packSize - 1].Price * (1 + ClusterNearPct);
      if (crowd > packSize && !packHasGap)
      {
        idx = 0;
        packStory = $"the {packSize} cheap sellers from {MoneyText.Gil(queue[0].Price)} run straight into the line behind them — no gap to step over, one continuous queue; ";
      }
      else if (crowd > packSize)
      {
        // Outnumbered and separated by a gap: step over the pack and undercut the next cluster.
        skipped = packSize;
        idx = packSize;
        // Record total competitors behind the pack for queue narration.
        crowdBehind = crowd;
        var hqReceipt = hqInPack > 0
          ? $" ({hqInPack} of them HQ — HQ itself clears {MoneyText.Gil((long)Math.Round(hqMemoryLow!.Value))}+)"
          : "";
        packStory = $"stepped over {packSize} crashers from {MoneyText.Gil(queue[0].Price)}{hqReceipt} — outnumbered by the {crowd} sellers behind them; ";
      }
      else
      {
        idx = 0;
        if (crowd == packSize)
        {
          // Tied headcount: price at the front of the queue and flag DeadHeat doubt.
          deadHeat = true;
          packStory = $"a dead heat — {packSize} sellers far below what clears, {crowd} behind them; a sale settles the argument: ";
        }
        else if (crowd > 0)
          packStory = $"the {packSize} cheap sellers from {MoneyText.Gil(queue[0].Price)} outnumber the {crowd} behind them — the wall IS the market; ";
        // crowd == 0: the pack is the whole queue; join the front.
      }
    }
    else
    {
      // Single below-band rows are tested individually via IsLoneCrazy across the whole queue.
      for (var i = 0; i < queue.Count; i++)
      {
        if (IsLoneCrazy(queue, i, memoryLow, hqMemoryLow, currentPrice))
        {
          skipped++;
          continue;
        }
        idx = i;
        break;
      }
    }

    // Seat budget rail: never step behind more than SeatBudget foreign listings;
    // deeper steps revert to the front of the queue and clear pack/tie attributions.
    string? railStory = null;
    var railPile = 0;
    long railRealFloor = 0;
    if (idx > cfg.SeatBudget)
    {
      railPile = idx;
      railRealFloor = queue[idx].Price;
      railStory = $"the crashers have friends — {railPile} cheap row{(railPile == 1 ? "" : "s")} {SteppedFrom(railPile, queue[0].Price)}, and a seat behind all of them is no seat (budget {cfg.SeatBudget}); the pile is the line now: ";
      idx = 0;
      skipped = 0;
      crowdBehind = 0; // the step never happened, so no crowd won anything
      packStory = null;
      deadHeat = false; // and the tie it broke was never the reason for this price
    }

    if (idx >= 0)
    {
      var anchor = queue[idx].Price;
      // Cross-quality anchors require StrictlyUnder downstream so NQ never matches a better HQ row.
      var anchorCross = queue[idx].Cross;
      // Measure cluster span from the anchor price (not neighbor chaining) so clusters stay within ClusterNearPct of anchor.
      var cluster = 1;
      for (var j = idx; j + 1 < queue.Count && queue[j + 1].Price <= queue[idx].Price * (1 + ClusterNearPct); j++)
        cluster++;

      // Always name the target anchor price in evidence narration for clarity.
      var story = cluster > 1
        ? $"undercut the cheapest {(packStory == null ? "cluster on the board" : "competitors")} — {cluster} sellers {SpanFromTo(anchor, queue[idx + cluster - 1].Price)}"
        : packStory != null
          ? $"undercut the cheapest competitor ({MoneyText.Gil(anchor)})"
          : $"undercut the cheapest listing ({MoneyText.Gil(anchor)}) — no company on the board, but not far enough below the rest of it to be nonsense";
      if (anchorCross)
        story += " — the better quality, standing in our line; nobody pays more for the worse item";
      if (packStory != null)
        story = packStory + story;
      else if (railStory != null)
        story = railStory + story + $"; the real line ({MoneyText.Gil(railRealFloor)}+) sits {railPile} row{(railPile == 1 ? "" : "s")} back";
      else if (skipped > 0)
        story = $"stepped over {skipped} lone lowball{(skipped == 1 ? "" : "s")} {SteppedFrom(skipped, queue[0].Price)} with nobody near {(skipped == 1 ? "it" : "them")}; " + story;
      if (dreamers > 0)
        story += DreamerClause(dreamers, queue[queue.Count - dreamers].Price, cfg.DreamerMult);

      return new LaneDecision
      {
        Outcome = skipped > 0 ? LaneOutcome.CrazySkipped : LaneOutcome.Undercut,
        Anchor = anchor,
        AnchorIsListing = true,
        CrossQualityCapped = anchorCross,
        CraziesSkipped = skipped,
        ClusterSize = cluster,
        CrowdBehind = crowdBehind,
        // Skipped rows form the queue prefix queue[0..skipped-1].
        CrasherFloor = skipped > 0 ? queue[0].Price : null,
        CrasherCeiling = skipped > 0 ? queue[skipped - 1].Price : null,
        ClusterFloor = anchor,
        ClusterCeiling = queue[idx + cluster - 1].Price,
        // Narrowest doubt wins: tied pack outranks cross-quality cap, which outranks missing local tape.
        Doubt = deadHeat ? DoubtBranch.DeadHeat
          : anchorCross ? DoubtBranch.UnconvictableHq
          : !localTapeSpoke ? DoubtBranch.NoTape
          : DoubtBranch.None,
        // Compute census rank at the written ask (anchor - 1) rather than the anchor index.
        Census = Census(SeatOf(queue, anchor - 1)),
        Evidence = $"{story}. {band}",
      };
    }

    // --- Single lone lowball was the entire queue (speaking tape required) ----
    // Step over it and price at BandHigh, reporting CrazySkipped (never EmptyBoard) and
    // computing census rank against the stepped-over row.
    if (idx < 0 && queue.Count > 0 && tapeSpeaks)
    {
      var line = (long)Math.Round(lane!.BandHigh);
      return new LaneDecision
      {
        Outcome = LaneOutcome.CrazySkipped,
        Anchor = line,
        AnchorIsListing = false,
        Doubt = localTapeSpoke ? DoubtBranch.None : DoubtBranch.NoTape,
        CraziesSkipped = skipped,
        CrasherFloor = queue[0].Price,
        CrasherCeiling = queue[skipped - 1].Price,
        // An absolute price takes whatever seat it buys - the rows it stepped over
        // are still standing, so this listing is not automatically 1st.
        Census = Census(SeatOf(queue, line)),
        Evidence = $"stepped over {skipped} lone lowball{(skipped == 1 ? "" : "s")} {SteppedFrom(skipped, queue[0].Price)} - nothing else on the board"
          + (dreamers > 0 ? DreamerClause(dreamers, queue[queue.Count - dreamers].Price, cfg.DreamerMult) : "")
          + $". Listed at the top of what it sells for, {MoneyText.Gil(line)}. {band}",
      };
    }

    // --- Empty board with speaking tape ------------------------------------
    // No foreign listings in queue; list at the top of demonstrated clearing (BandHigh).
    if (queue.Count == 0 && tapeSpeaks)
    {
      var line = (long)Math.Round(lane!.BandHigh);
      return new LaneDecision
      {
        Outcome = LaneOutcome.EmptyBoard,
        Anchor = line,
        AnchorIsListing = false,
        Doubt = localTapeSpoke ? DoubtBranch.None : DoubtBranch.NoTape,
        Census = Census(1),
        Evidence = $"an empty board — nobody in the queue. Listed at the top of what it sells for, {MoneyText.Gil(line)}. {band}",
      };
    }

    // --- HQ-from-NQ premium fallback (empty queue, silent HQ tape) ---------
    // Reached only when the board is empty and HQ history cannot speak, while local NQ
    // history speaks; applies HqPremiumPct directly to nqBandTop.
    if (nqBandTop is long nqTop && nqTop > 0)
    {
      var premiumPrice = (long)Math.Round(nqTop * (1 + cfg.HqPremiumPct));
      var pct = Math.Round(cfg.HqPremiumPct * 100);
      // Only an empty queue reaches this rung: a row on the board with no HQ
      // tape to convict it is a competitor, and the walk returned on it above.
      const string boardClause = "nothing on the board";
      var premiumClause = pct <= 0
        ? $"with no premium set — the same money: {MoneyText.Gil(premiumPrice)}"
        : $"plus your {pct:0}% premium: {MoneyText.Gil(premiumPrice)}";
      return new LaneDecision
      {
        Outcome = LaneOutcome.PremiumFromNq,
        Anchor = premiumPrice,
        AnchorIsListing = false,
        // Rung 2 exists BECAUSE this quality has no tape of its own - the
        // branch is the rung's own premise, said in the vocabulary the board
        // can count.
        Doubt = DoubtBranch.NoTape,
        Census = Census(1),
        Evidence = $"{boardClause}, and no HQ sales on record — priced off its own NQ sales history, "
          + $"which clears up to {MoneyText.Gil(nqTop)}, {premiumClause}.",
      };
    }

    // --- Genuine silence: no queue to read AND no tape to read it with ------
    return new LaneDecision
    {
      Outcome = LaneOutcome.HeldThinHistory,
      Anchor = null,
      // Genuine silence IS the no-tape branch at its purest. The hold itself
      // does not change (the pinch keeps the standing ask, the Hawk still
      // refuses to invent a number) - the branch only lets the row say why.
      Doubt = DoubtBranch.NoTape,
      CraziesSkipped = skipped,
      // Seat 0: the walk wrote nothing, so it took nowhere. The voice reads that
      // as "position unknown" and says nothing about the line at all.
      Census = Census(0),
      // Only an empty queue reaches this hold: without a tape the walk cannot
      // convict the last row, so a board with rows always returned above.
      Evidence = "nothing on the board"
        // Distinguish zero sales from nonzero thin counts in the evidence sentence.
        + $" and {(n == 0 ? "no sales in window" : $"only {n} sale{(n == 1 ? "" : "s")} on record")}"
        + $", need {cfg.MinHistorySamples} to judge the board. Flagged for a ruling.",
    };
  }

  /// <summary>Steps one gil below <paramref name="anchor"/>, floored at 1 gil.</summary>
  internal static long StepUnder(long anchor) => Math.Max(1, anchor - 1);

  /// <summary>
  /// Enforces strictly-under pricing against a cross-quality (HQ) anchor so an NQ item
  /// never matches a superior HQ listing (e.g., under Gentleman's Match or rounding).
  /// Floored at 1 gil; vendor and minimum-listing floors apply downstream.
  /// </summary>
  internal static long StrictlyUnder(long price, long anchor)
    => price >= anchor ? StepUnder(anchor) : price;

  /// <summary>
  /// Clamps an absolute community-lane anchor to <paramref name="maxLocalSettled"/> so a
  /// borrowed DC price never exceeds the highest locally settled sale. Board-listing anchors
  /// and local-lane decisions are untouched; clears <see cref="LaneCensus.Seat"/> to 0 when
  /// clamped because the board is not re-walked here.
  /// </summary>
  internal static LaneDecision ClampToLocalClearing(LaneDecision decision, LaneSource? source, long maxLocalSettled)
  {
    if (source != LaneSource.Community || maxLocalSettled <= 0)
      return decision;
    if (decision.AnchorIsListing || decision.Anchor is not long priced || priced <= maxLocalSettled)
      return decision;

    // Rewrite the embedded band-top price in Evidence so the narration stays consistent after clamping.
    return decision with
    {
      Anchor = maxLocalSettled,
      // Drop seat claim rather than quoting an unverified rank after downward clamping.
      Census = decision.Census with { Seat = 0 },
      Evidence = decision.Evidence
        .Replace($"Listed at the top of what it sells for, {MoneyText.Gil(priced)}",
                 $"Listed at the top of what it sells for, {MoneyText.Gil(maxLocalSettled)}")
        + $" Community history says {MoneyText.Gil(priced)}, but it has never locally cleared above "
        + $"{MoneyText.Gil(maxLocalSettled)} — clamped to that.",
    };
  }

  /// <summary>
  /// 1-based price rank of <paramref name="price"/> in the sorted foreign queue (ties share the
  /// frontmost tied rank); returns 0 when <paramref name="price"/> is null or non-positive.
  /// </summary>
  private static int SeatOf(IReadOnlyList<(long Price, bool Cross)> ascendingQueue, long? price)
  {
    if (price is not long asked || asked <= 0)
      return 0;
    var ahead = 0;
    foreach (var row in ascendingQueue)
      if (row.Price < asked)
        ahead++;
    return ahead + 1;
  }

  /// <summary>
  /// Prevents stepping over a below-band listing when our own credible standing ask
  /// (at or above <see cref="FarBelowPct"/> of <paramref name="memoryLow"/>) sits within
  /// <see cref="ClusterNearPct"/> of that row.
  /// </summary>
  private static bool AskVouchesFor(long rowPrice, long? currentPrice, double? memoryLow)
    => currentPrice is long ask && ask > 0
       && memoryLow is double floor && ask >= floor * FarBelowPct
       && ask <= rowPrice * (1 + ClusterNearPct);

  /// <summary>
  /// Single-row crasher check: true only when the row has no neighbor within
  /// <see cref="ClusterNearPct"/> (nor our own credible standing ask), sits below
  /// <see cref="FarBelowPct"/> of the next queue row (if any), and sits below
  /// <see cref="FarBelowPct"/> of its quality-appropriate clearing floor. Cross-quality
  /// rows require <paramref name="hqMemoryLow"/> to be convicted.
  /// </summary>
  private static bool IsLoneCrazy(IReadOnlyList<(long Price, bool Cross)> ascendingQueue, int i,
    double? memoryLow, double? hqMemoryLow, long? currentPrice)
  {
    var price = ascendingQueue[i].Price;
    var companyBelow = i > 0 && price <= ascendingQueue[i - 1].Price * (1 + ClusterNearPct);
    var companyAbove = i + 1 < ascendingQueue.Count && ascendingQueue[i + 1].Price <= price * (1 + ClusterNearPct);
    if (companyBelow || companyAbove)
      return false; // a crowd is never bait

    // A lone row vouched for by our own credible ask counts as a competitor.
    if (AskVouchesFor(price, currentPrice, memoryLow))
      return false;

    var hasQueueBehind = i + 1 < ascendingQueue.Count;
    var farBelowBoard = !hasQueueBehind || price < ascendingQueue[i + 1].Price * FarBelowPct;

    // Cross-quality rows can only be convicted by local HQ sale history.
    if (ascendingQueue[i].Cross)
      return hqMemoryLow is double hqFloor && farBelowBoard && price < hqFloor * FarBelowPct;

    if (memoryLow is double floor)
      return farBelowBoard && price < floor * FarBelowPct;
    return hasQueueBehind && farBelowBoard;
  }

  /// <summary>Formats a price span, collapsing identical bounds to <c>"at X"</c>.</summary>
  private static string SpanFromTo(long low, long high)
    => low == high ? $"at {MoneyText.Gil(low)}" : $"from {MoneyText.Gil(low)} to {MoneyText.Gil(high)}";

  /// <summary>Formats the narration clause counting listings above <see cref="LaneConfig.DreamerMult"/> times median.</summary>
  private static string DreamerClause(int count, long floor, double mult)
    => $"; {count} listing{(count == 1 ? "" : "s")} at {MoneyText.Gil(floor)}+ ask{(count == 1 ? "s" : "")} past {mult:0.#}x what it sells for lately";

  /// <summary>Formats the stepped-over prefix start (<c>"at X"</c> for one row, <c>"from X"</c> for multiple).</summary>
  private static string SteppedFrom(int count, long floor)
    => count == 1 ? $"at {MoneyText.Gil(floor)}" : $"from {MoneyText.Gil(floor)}";

  /// <summary>
  /// Formats the sale-history context clause appended to every lane decision evidence string.
  /// </summary>
  private static string BandLine(LaneModel? lane, bool tapeSpeaks, double? velocityPerDay)
  {
    // "here" refers to the home world because velocity resolves local-first before fallback stats.
    var pace = velocityPerDay is double v ? $" Selling about {v:0.##}/day here." : "";
    if (!tapeSpeaks)
    {
      var thin = lane?.SampleCount ?? 0;
      return thin == 0
        ? "No settled sales on record — the queue is the only evidence." + pace
        : $"Only {thin} sale{(thin == 1 ? "" : "s")} on record, too thin to check a price against — the queue is the evidence." + pace;
    }

    var n = lane!.SampleCount;
    // Compare rounded band bounds so identical rendered endpoints collapse to "Sells at X" without an agreement clause.
    var bandLow = (long)Math.Round(lane.BandLow);
    var bandHigh = (long)Math.Round(lane.BandHigh);
    var agree = BandSpread(lane.BandLow, lane.BandHigh, lane.Median)
      <= 0.50;
    var line = bandHigh == bandLow
      ? $"Sells at {MoneyText.Gil(bandLow)}, {n} sale{(n == 1 ? "" : "s")}."
      : $"Sells {MoneyText.Gil(bandLow)}-{MoneyText.Gil(bandHigh)}, {n} sale{(n == 1 ? "" : "s")}, "
        + $"{(agree ? "they agree" : "they disagree")}.";
    if (lane.Source == LaneSource.Community)
      line += " Based on community sales history.";
    return line + pace;
  }

  /// <summary>
  /// Returns true when <paramref name="lane"/> has at least <see cref="LaneConfig.MinHistorySamples"/>
  /// sales, or exactly two sales whose band spread is within <see cref="TightSpreadPct"/>.
  /// Internal so <see cref="LaneEvaluation"/> can apply the identical gate to NQ/HQ checks.
  /// </summary>
  internal static bool CanSpeak(LaneModel? lane, LaneConfig cfg)
  {
    if (lane == null)
      return false;
    if (lane.SampleCount >= cfg.MinHistorySamples)
      return true;
    // Require positive finite quantile bounds so absent band data never reads as two agreeing sales.
    if (lane.SampleCount != 2 || lane.Median <= 0 || lane.BandLow <= 0 || lane.BandHigh < lane.BandLow)
      return false;
    return (lane.BandHigh - lane.BandLow) / lane.Median <= TightSpreadPct;
  }
}
