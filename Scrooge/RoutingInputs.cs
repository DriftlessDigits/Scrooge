using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using Scrooge.Board;
using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// The routing brain's input aggregation layer. Assembles per-item evidence
/// from storage, game sheets, and player state - the rules engine and the
/// listing gate consume this instead of gathering their own inputs. The pure
/// data types live in RoutingModels.cs (shared with the test project).
/// </summary>
internal static class RoutingInputService
{
  /// <summary>
  /// Loads the batch context. Storage failures degrade to empty evidence
  /// (items read as Unknown downstream), never throw.
  /// </summary>
  internal static RoutingBatch BeginBatch()
  {
    Dictionary<(uint, bool), (int, long, int?)> sales = [];
    Dictionary<(uint, bool), long> melts = [];
    var meltPriors = MeltPriorTable.Empty;

    try { sales = GilStorage.GetLastSalePrices(); }
    catch { /* storage unavailable - no sale evidence this batch */ }

    try
    {
      if (Plugin.DesynthYieldStore is { } store)
      {
        // Fill any missing mat weights BEFORE the rollup reads them, so a batch
        // that lands a price scores against it immediately.
        FillCommunityMatPrices(store);
        FillVendorMatPrices(store);

        // ONE read of the yield rollup feeds both the per-item value and the
        // banded prior - same rows, same mat prices, so the estimate and the
        // measurement can never be computed off different evidence.
        var summaries = store.ReadSourceSummary(0);
        melts = BuildMeltValues(summaries);
        meltPriors = BuildMeltPriors(summaries);
        Svc.Log.Debug($"[Routing] melt prior: {meltPriors.SolidBandCount} ilvl band(s) with enough melts to speak");
      }
    }
    catch { /* storage unavailable - no melt evidence this batch */ }

    var ventures = Plugin.Game.VentureTokens;
    if (ventures is int v)
      Svc.Log.Debug($"[Routing] venture stock: {v}");

    // Empirical seals-to-gil replaces the placeholder once venture returns
    // have enough data (fail-soft to the config rate).
    int? empirical = null;
    try { empirical = VentureReturns.EmpiricalSealToGilRate(); }
    catch { /* storage unavailable - placeholder rate */ }

    var cfg = Plugin.Configuration;
    return new RoutingBatch
    {
      LastSales = sales,
      MeltValues = melts,
      MeltPriors = meltPriors,
      VentureStock = ventures,
      SealToGilRate = empirical ?? cfg.SealToGilRate,
      SealRateEmpirical = empirical is not null,
      NowUnix = Plugin.Clock.UnixSeconds(),
      Rules = new RoutingConfig
      {
        RoutingReviewBandPct = cfg.RoutingReviewBandPct,
        CommunityMinSamples = cfg.LaneMinHistorySamples,
        VentureBandFull = cfg.SealCurveFullBelow,
        SealCurveFullBelow = cfg.SealCurveFullBelow,
        SealCurveZeroAbove = cfg.SealCurveZeroAbove,
        SkillupWorthYellow = cfg.SkillupWorthYellow,
        SkillupWorthRed = cfg.SkillupWorthRed,
        FloorMode = cfg.PriceFloorMode,
        MinimumListingPrice = cfg.MinimumListingPrice,
      },
    };
  }

  /// <summary>
  /// Tops up <c>community_mat_prices</c> for yield materials our own boards have
  /// never priced - the melt scale's missing weights (see <see cref="MeltYieldPrices"/>).
  ///
  /// <para>Rides <see cref="UniversalisHistory"/>, the DC-scope settled-sale queue
  /// used by the community lane: a TryGet miss enqueues the item on that worker's
  /// debounce, batch size, single-in-flight rule, and back-off, while a hit hands
  /// back sales this pass.</para>
  ///
  /// <para>Elemental catalysts never reach here - the worklist excludes them so their
  /// zero value is deliberate rather than a missing lookup.</para>
  ///
  /// <para>A material with no Universalis sales gets no row and continues reading 0.</para>
  /// </summary>
  private static void FillCommunityMatPrices(DesynthYieldStore store)
  {
    var now = Plugin.Clock.UnixSeconds();
    var wanted = store.MaterialsNeedingCommunityPrice(now);
    if (wanted.Count == 0) return;

    var landed = 0;
    foreach (var (itemId, isHq) in wanted)
    {
      // Miss queues the fetch and returns null - the standing lazy contract.
      if (UniversalisHistory.TryGet(itemId) is not { } sales) continue;

      // Median, not the last settle: one crazy sale must not become a
      // material's standing weight. Same derivation the list score reads, so the
      // two scales can never weigh one market differently.
      if (CommunityHistorySchema.Evidence(sales, isHq).Median is not long median || median <= 0) continue;

      store.UpsertCommunityPrice(itemId, isHq, median, now);
      landed++;
    }

    if (landed > 0)
      Svc.Log.Info($"[Melt] {landed} yield {(landed == 1 ? "material" : "materials")} priced from community sales — the melt scale weighs {(landed == 1 ? "it" : "them")} now");
  }

  /// <summary>
  /// Stamps <c>vendor_mat_prices</c> with each yield material's counter price - the
  /// melt scale's floor rung (see <see cref="MeltYieldPrices"/>).
  ///
  /// <para><b>Nothing is fetched.</b> <c>Item.PriceLow</c> is Lumina sheet data -
  /// already in memory, never stale, never rate-limited. Living here beside the
  /// community fill keeps SQL valuation and Dalamud Lumina access at one seam.</para>
  ///
  /// <para>A PriceLow of 0 writes nothing: elemental catalysts (excluded from the
  /// worklist) and current-tier gear without a sell value leave the row absent,
  /// meaning the vendor counter pays nothing.</para>
  /// </summary>
  private static void FillVendorMatPrices(DesynthYieldStore store)
  {
    var wanted = store.MaterialsNeedingVendorPrice();
    if (wanted.Count == 0) return;

    var now = Plugin.Clock.UnixSeconds();
    var landed = 0;
    foreach (var itemId in wanted)
    {
      var price = ItemCatalog.VendorPrice(itemId);
      if (price <= 0) continue;
      store.UpsertVendorPrice(itemId, price, now);
      landed++;
    }

    if (landed > 0)
      Svc.Log.Info($"[Melt] {landed} yield {(landed == 1 ? "material" : "materials")} floored at the vendor counter — gil the melt realizes whether or not anyone lists {(landed == 1 ? "it" : "them")}");
  }

  /// <summary>Per-quality melt values aggregated from the desynth ledger, keyed by source item.</summary>
  internal static Dictionary<(uint ItemId, bool IsHq), long> BuildMeltValues(List<DesynthSourceSummary> summaries)
  {
    var melts = new Dictionary<(uint, bool), long>();
    foreach (var s in summaries)
      if (s.Attempts > 0)
        melts[(s.SourceItemId, s.SourceIsHq)] = s.YieldValue / s.Attempts;
    return melts;
  }

  /// <summary>
  /// The ilvl-banded melt prior, built ONCE per batch from the same rollup. The
  /// only thing the shell adds is the source item's ilvl, which lives in the game
  /// sheet and not in the yields table; the banding and the evidence floor are
  /// <see cref="MeltPriorTable"/>'s, and are pure.
  ///
  /// <para>An item the sheet no longer has a row for (or that carries no gear
  /// level) contributes nothing rather than landing in the bottom band - see the
  /// note there.</para>
  /// </summary>
  internal static MeltPriorTable BuildMeltPriors(List<DesynthSourceSummary> summaries)
  {
    var sheet = Svc.Data.GetExcelSheet<Item>();
    var observations = new List<MeltObservation>(summaries.Count);
    foreach (var s in summaries)
    {
      if (s.Attempts <= 0) continue;
      if (!sheet.TryGetRow(s.SourceItemId, out var row)) continue;
      // Gear only: fish yields are trash and must not distort the gear band average.
      if (row.EquipSlotCategory.RowId == 0) continue;
      observations.Add(new MeltObservation((int)row.LevelItem.RowId, s.Attempts, s.YieldValue));
    }
    return MeltPriorTable.Build(observations);
  }

  /// <summary>
  /// Assembles the inputs for one item variant. Returns null when the item
  /// has no sheet row (event items, tokens) - nothing to route. Protections
  /// are slot-level facts only the caller's scan can see; omit for contexts
  /// (like the Hawk listing gate) that don't route protected items anyway.
  /// </summary>
  internal static RoutingItemInputs? Collect(RoutingBatch batch, uint itemId, bool isHq,
    ItemProtections protections = default)
  {
    // Every live batch is stamped once by BeginBatch. An unstamped one would make the
    // write below read the clock a second time behind the batch's back, so it is a
    // caller's bug, said out loud rather than papered over.
    if (batch.NowUnix <= 0)
      throw new InvalidOperationException(
        "RoutingInputService.Collect was handed an unstamped batch (NowUnix 0) - batches come from BeginBatch");

    if (!Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item))
      return null;

    var isEquipment = item.EquipSlotCategory.RowId != 0;
    var fullId = ItemVariant.Encode(itemId, isHq);

    // Desynth skill state - the sheet's Desynth flag is the authoritative
    // desynthesizable test; repair class alone is insufficient because some gear
    // carries a repair class with Desynth=0. Patch updates flip this flag
    // automatically on the next scan.
    DesynthSkillupColor? color = null;
    var isDesynthable = item.Desynth != 0;
    var repairClass = (byte)item.ClassJobRepair.RowId;
    // Any desynthable with a repair class grades - fish carry CUL and grant
    // skillups the same as gear.
    if (repairClass != 0 && isDesynthable)
      color = DesynthSkillup.Classify(
        Plugin.Game.DesynthLevel(repairClass),
        (int)item.LevelItem.RowId,
        GameSafe.MaxDesynthLevel());

    // Universalis almanac - marketable items only (untradable gear has no
    // market to ask about). A cache miss queues an async fetch; this batch
    // evaluates on local evidence and the UI re-runs when the answer lands.
    var isMarketable = item.ItemSearchCategory.RowId != 0;
    (double Velocity, int? LastSaleDaysAgo)? market = null;
    if (isMarketable)
      market = UniversalisStats.TryGet(itemId, isHq);

    // DC-scope settled sales (community history) - feeds the community substitute
    // lane inside BoardCache.EvaluateBanked and the detail pane's DC line. Shares
    // the miss-queues-a-fetch lifecycle above and persists across reloads.
    long? communityMedian = null;
    var communityCount = 0;
    if (isMarketable && UniversalisHistory.TryGet(itemId) is { } dcSales)
      (communityMedian, communityCount) = CommunityHistorySchema.Evidence(dcSales, isHq);

    // The List operand: what the pricing spine would list this variant at today from
    // the banked board read and going rate (BoardCache.EvaluateBanked), matching
    // Review's List cell and the relist preview. One snapshot read and one ring read
    // per marketable bag item; storage unavailable yields no write.
    ListWrite? write = null;
    if (isMarketable && BoardCache.EvaluateBanked(itemId, isHq, currentAsk: null) is { } banked)
      write = ListWrite.From(banked.Answer, banked.ScanAt, batch.NowUnix);

    return new RoutingItemInputs
    {
      ItemId = itemId,
      IsHq = isHq,
      Name = item.Name.ToString(),
      Ilvl = (int)item.LevelItem.RowId,
      IsEquipment = isEquipment,
      IsMarketable = isMarketable,
      IsDesynthable = isDesynthable,
      VendorPrice = ItemCatalog.VendorPrice(itemId),
      LastSale = batch.LastSales.TryGetValue((itemId, isHq), out var sale) ? sale : null,
      // Age against the batch's single clock so every item judges staleness from the same instant.
      LastSaleAgeDays = batch.LastSales.TryGetValue((itemId, isHq), out var aged)
        ? Durations.WholeDays(batch.NowUnix - aged.Timestamp)
        : null,
      MeltValuePerAttempt = batch.MeltValues.TryGetValue((itemId, isHq), out var melt) ? melt : null,
      // The prior rides along for EVERY desynthable item; the rules engine is the
      // one place that decides it only speaks where item history is silent, so the
      // precedence lives at one seam instead of two.
      // Equipment only: the band table is gear knowledge, and the rules
      // engine refuses a fish-borrowed prior anyway - don't attach one.
      MeltBandPrior = batch.MeltPriors.For((int)item.LevelItem.RowId, isEquipment, isDesynthable),
      SealValue = GcSeals.For(itemId),
      MarketVelocity = market?.Velocity,
      MarketLastSaleDays = market?.LastSaleDaysAgo,
      Write = write,
      CommunityMedian = communityMedian,
      CommunitySampleCount = communityCount,
      DesynthColor = color,
      DesynthSkillupEligible = color is { } c && DesynthSkillup.IsSkillupEligible(c),
      IsBanned = Plugin.Configuration.BannedItemIds.Contains(fullId),
      IsAlwaysVendor = Plugin.Configuration.AlwaysVendorItemIds.Contains(fullId),
      IsProtected = protections.Any,
      ProtectionReason = protections.Describe(),
    };
  }
}
