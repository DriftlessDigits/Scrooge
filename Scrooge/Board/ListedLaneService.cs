using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Board;

/// <summary>
/// Owns standing listing snapshots, recon bank-time caches, held flags, listed-lane exit
/// scores, honest relist previews, melt-contest flag reconciliation, and Review fact caches.
/// </summary>
internal sealed class ListedLaneService
{
  private List<ListedLine> _listed = [];
  private long _lastFullScanAt;
  private bool _hasRetainerScan;
  private long _reconLastBankedAt;
  private int _reconBankedCount;
  private int _listedNow;
  private Dictionary<(uint ItemId, bool IsHq), long> _reconBankTimes = [];
  private Dictionary<(uint ItemId, bool IsHq), (int Price, long Timestamp, int? SoldAfterDays)> _lastSales = [];
  private List<StandingFlag> _heldFlags = [];

  private readonly Dictionary<(uint ItemId, bool IsHq, long? CurrentAsk), ReviewMarketInfo> _reviewMarketCache = [];
  private readonly Dictionary<(uint ItemId, bool IsHq), (int Attempts, long Average)> _meltRollupCache = [];

  private Dictionary<(uint ItemId, bool IsHq), RoutingScores?> _listedExitScores = [];
  private Dictionary<(uint ItemId, bool IsHq, string Retainer), long?> _listedHonest = [];
  private Dictionary<(uint ItemId, bool IsHq), ExitDoors> _listedDoors = [];
  private Dictionary<(uint ItemId, bool IsHq, string Retainer), DoubtBranch> _listedDoubt = [];
  private Dictionary<(uint ItemId, bool IsHq), ListedFacts> _listedFacts = [];

  internal ListedLaneService()
  {
    try { _hasRetainerScan = GilStorage.HasAnyRetainerScan(); }
    catch { _hasRetainerScan = false; }
  }

  internal IReadOnlyList<ListedLine> Listed => _listed;
  internal IReadOnlyList<StandingFlag> HeldFlags => _heldFlags;
  internal IReadOnlyDictionary<(uint ItemId, bool IsHq), long> ReconBankTimes => _reconBankTimes;
  internal long LastFullScanAt => _lastFullScanAt;
  internal bool HasRetainerScan => _hasRetainerScan;
  internal long ReconLastBankedAt => _reconLastBankedAt;
  internal int ReconBankedCount => _reconBankedCount;
  internal int ListedNow => _listedNow;

  /// <summary>Clears both Review caches ahead of a bag rescan.</summary>
  internal void ClearReviewCaches()
  {
    _reviewMarketCache.Clear();
    _meltRollupCache.Clear();
  }

  /// <summary>
  /// Refreshes own-board listings, scan-ripeness clocks, recon bank times, and settled sales,
  /// warming only <see cref="MeltRollupSummary"/> per listed item.
  /// </summary>
  internal void RefreshListings()
  {
    _reviewMarketCache.Clear();
    try
    {
      _listed = GilStorage.GetAllCurrentListings()
        .Select(l => new ListedLine(
          l.RetainerName, l.ItemId, l.ItemName, l.IsHQ, l.UnitPrice, l.Quantity, l.FirstSeenTimestamp))
        .ToList();
      _lastFullScanAt = GilStorage.GetLastFullScanTime();
      _listedNow = StandingBookFeed.ListedCountNow(_listed.Count, _lastFullScanAt);
    }
    catch { _listed = []; _lastFullScanAt = 0; _listedNow = 0; }

    try { _hasRetainerScan = GilStorage.HasAnyRetainerScan(); }
    catch { _hasRetainerScan = false; }

    try { _reconBankTimes = GilStorage.GetDecisionCacheBankTimes(); }
    catch { _reconBankTimes = []; }
    _reconLastBankedAt = _reconBankTimes.Count > 0 ? _reconBankTimes.Values.Max() : 0;
    _reconBankedCount = _reconBankTimes.Count;

    try { _lastSales = GilStorage.GetLastSalePrices(); }
    catch { _lastSales = []; }

    foreach (var l in _listed)
      WarmReviewCaches(l.ItemId, l.IsHq);
  }

  /// <summary>Loads open standing flags and warms only <see cref="MeltRollupSummary"/> per flag.</summary>
  internal void RefreshHeldFlags()
  {
    try { _heldFlags = GilStorage.GetOpenStandingFlags(); }
    catch { _heldFlags = []; }
    foreach (var flag in _heldFlags)
      WarmReviewCaches(flag.ItemId, flag.IsHq);
  }

  /// <summary>
  /// Warms only local melt-rollup summaries. Keep Refresh/RefreshListings free of
  /// <see cref="EvaluateBanked"/> (which queues Universalis fetches before Pinch/Recon);
  /// <see cref="ReviewMarketSummary"/> warms lazily when Review renders.
  /// </summary>
  internal void WarmReviewCaches(uint itemId, bool isHq)
  {
    _ = MeltRollupSummary(itemId, isHq);
  }

  /// <summary>Cached dreamer-free market summary for Review facts, computed lazily via <see cref="EvaluateBanked"/>.</summary>
  internal ReviewMarketInfo ReviewMarketSummary(uint itemId, bool isHq, long? currentAsk)
  {
    var key = (itemId, isHq, currentAsk);
    if (_reviewMarketCache.TryGetValue(key, out var cached))
      return cached;
    try
    {
      if (EvaluateBanked(itemId, isHq, currentAsk) is not { } banked)
      {
        _reviewMarketCache[key] = default;
        return default;
      }

      var summary = ReviewModel.MarketSummaryFromCensus(banked.Answer.Decision.Census);
      _reviewMarketCache[key] = summary;
      return summary;
    }
    catch (Exception ex)
    {
      Svc.Log.Debug($"[Board] Review market summary unreadable for {itemId}: {ex.Message}");
      _reviewMarketCache[key] = default;
      return default;
    }
  }

  /// <summary>Cached player desynth rollup (attempts, average gil) for Review facts.</summary>
  internal (int Attempts, long Average) MeltRollupSummary(uint itemId, bool isHq)
  {
    if (_meltRollupCache.TryGetValue((itemId, isHq), out var cached))
      return cached;
    try
    {
      var (attempts, avg, _, _) = Plugin.DesynthYieldStore?.SourceRollup(itemId, isHq) ?? (0, 0, 0, 0);
      var summary = (attempts, avg);
      _meltRollupCache[(itemId, isHq)] = summary;
      return summary;
    }
    catch (Exception ex)
    {
      Svc.Log.Debug($"[Board] Desynth rollup unreadable for {itemId}: {ex.Message}");
      _meltRollupCache[(itemId, isHq)] = (0, 0);
      return (0, 0);
    }
  }

  /// <summary>The last settled sale for one variant, or null when the book has none.</summary>
  internal (int Price, long Timestamp, int? SoldAfterDays)? LastSaleFor(uint itemId, bool isHq)
    => _lastSales.TryGetValue((itemId, isHq), out var sale) ? sale : null;

  /// <summary>A listed variant's scoring operands, or null when this refresh never scored it.</summary>
  internal ListedFacts? ListedFactsFor(uint itemId, bool isHq)
    => _listedFacts.TryGetValue((itemId, isHq), out var facts) ? facts : null;

  /// <summary>The doubt branch a standing lane's price was decided through, or null when none was banked.</summary>
  internal DoubtBranch? ListedDoubtFor(uint itemId, bool isHq, string retainer)
    => _listedDoubt.TryGetValue((itemId, isHq, retainer), out var doubt) ? doubt : null;

  /// <summary>The Refresh-time relist preview for one standing lane, or null when unscored or held.</summary>
  internal long? RelistPreview(uint itemId, bool isHq, string retainer)
    => _listedHonest.TryGetValue((itemId, isHq, retainer), out var honest) ? honest : null;

  /// <summary>Legal exits for a listed variant; defaults to <see cref="ExitDoors.AllOpen"/> when unscored.</summary>
  internal ExitDoors ListedDoors(uint itemId, bool isHq)
    => _listedDoors.TryGetValue((itemId, isHq), out var doors) ? doors : ExitDoors.AllOpen;

  /// <summary>Melt score grade for a listed variant.</summary>
  internal MeltGrade ListedMeltGrade(uint itemId, bool isHq)
    => _listedExitScores.TryGetValue((itemId, isHq), out var exits) && exits is { } s
      ? s.MeltGrade : MeltGrade.None;

  /// <summary>Four-score strip (List, Melt, GC, Vendor) for a listed lane.</summary>
  internal long?[] ListedRowScores(uint itemId, bool isHq, string retainer)
  {
    var scores = new long?[ReviewExits.Columns.Length];
    _listedHonest.TryGetValue((itemId, isHq, retainer), out scores[0]);
    if (_listedExitScores.TryGetValue((itemId, isHq), out var exits) && exits is { } s)
    {
      scores[0] ??= s.List;
      scores[1] = s.Melt;
      scores[2] = s.Gc;
      scores[3] = s.Vendor;
    }
    return scores;
  }

  /// <summary>
  /// Scores every standing lane (receipted lanes first, then any remaining current listings),
  /// raises new melt-beats-ask contests, and closes resolved ones. Degrades cleanly on storage faults.
  /// </summary>
  internal void ScoreListedLanes(RoutingBatch batch)
  {
    try
    {
      _listedExitScores = [];
      _listedHonest = [];
      _listedDoors = [];
      _listedFacts = [];
      _listedDoubt = [];

      var lanes = OnMarket.Standing(GilStorage.GetOpenReceipts());
      var itemSheet = Svc.Data.GetExcelSheet<Item>();

      var swept = new List<(uint ItemId, bool IsHq, string Retainer, long Ask)>();
      try
      {
        foreach (var l in GilStorage.GetAllCurrentListings())
          swept.Add((l.ItemId, l.IsHQ, l.RetainerName, l.UnitPrice));
      }
      catch { /* listings unreadable - receipted lanes still score */ }

      var meltLanes = new Dictionary<(uint, bool, string), BoardListings.MeltContestLane>();

      foreach (var lane in lanes)
      {
        var variant = (lane.ItemId, lane.IsHq);
        PopulateVariantScores(batch, variant);

        var laneKey = (lane.ItemId, lane.IsHq, lane.Retainer);
        PopulateHonestRelist(laneKey, lane.DecidedPrice, itemSheet);

        if (lane.DecidedPrice is long ask && ask > 0
            && _listedExitScores.TryGetValue(variant, out var scored) && scored is { } sc)
          meltLanes[laneKey] = new BoardListings.MeltContestLane(ask, sc.Melt, sc.MeltGrade);

        RaiseMeltContest(lane);
      }

      foreach (var (sItemId, sIsHq, sRetainer, sAsk) in swept)
      {
        var variant = (sItemId, sIsHq);
        PopulateVariantScores(batch, variant);
        PopulateHonestRelist((sItemId, sIsHq, sRetainer), sAsk, itemSheet);
      }

      SettleMeltContests(meltLanes);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Board] Listed-lane scoring failed: {ex.Message}");
      _listedExitScores = [];
      _listedHonest = [];
      _listedDoors = [];
      _listedFacts = [];
      _listedDoubt = [];
    }
  }

  private void PopulateHonestRelist(
    (uint ItemId, bool IsHq, string Retainer) laneKey,
    long? currentAsk,
    Lumina.Excel.ExcelSheet<Item> itemSheet)
  {
    if (_listedHonest.ContainsKey(laneKey)) return;
    var (honest, doubt) = ComputeHonestRelist(laneKey.ItemId, laneKey.IsHq, currentAsk, itemSheet);
    _listedHonest[laneKey] = honest;
    _listedDoubt[laneKey] = doubt;
  }

  private void PopulateVariantScores(RoutingBatch batch, (uint ItemId, bool IsHq) variant)
  {
    if (_listedExitScores.ContainsKey(variant)) return;

    var inputs = RoutingInputService.Collect(batch, variant.ItemId, variant.IsHq);
    _listedExitScores[variant] = inputs is { } inp
      ? RoutingRules.Evaluate(inp, batch).Scores
      : null;
    _listedDoors[variant] = inputs is { } di
      ? new ExitDoors(true, di.IsDesynthable, (di.SealValue ?? 0) > 0, di.VendorPrice > 0)
      : ExitDoors.AllOpen;
    if (inputs is { } fi)
      _listedFacts[variant] = new ListedFacts(
        fi.Ilvl,
        fi.LastSale?.Price ?? 0,
        fi.CommunityMedian ?? 0,
        fi.CommunitySampleCount,
        fi.Write?.FromDc ?? false,
        fi.SealValue,
        fi.DesynthSkillupEligible ? fi.DesynthColor : null);
  }

  /// <summary>Closes open melt-beats-ask flags whose standing ask no longer loses to measured melt.</summary>
  internal static void SettleMeltContests(
    IReadOnlyDictionary<(uint ItemId, bool IsHq, string Retainer), BoardListings.MeltContestLane> standing)
  {
    try
    {
      var open = GilStorage.GetOpenFlagLanes(BoardListings.MeltBeatsAskReason);
      if (open.Count == 0) return;
      foreach (var id in BoardListings.MeltContestsToClose(open, standing))
        GilStorage.SetStandingFlagStatus(id, "resolved");
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Board] Melt-beats-ask flags not settled: {ex.Message}");
    }
  }

  /// <summary>Raises a melt-beats-ask standing flag when measured melt beats the standing ask.</summary>
  internal void RaiseMeltContest(ReceiptLine lane)
  {
    if (lane.DecidedPrice is not long ask || ask <= 0) return;
    if (!_listedExitScores.TryGetValue((lane.ItemId, lane.IsHq), out var scores)
        || scores is not { } s || s.Melt is not long melt)
      return;

    try
    {
      var dismissedAt = GilStorage.LastDismissedFlagPrice(
        lane.ItemId, lane.IsHq, lane.Retainer, BoardListings.MeltBeatsAskReason);
      if (!BoardListings.ShouldRaiseMeltContest(ask, melt, s.MeltGrade, dismissedAt))
        return;

      GilStorage.UpsertStandingFlag(lane.ItemId, lane.IsHq, lane.Retainer, -1,
        BoardListings.MeltBeatsAskReason,
        BoardListings.MeltBeatsAskDetail(ask, melt),
        ask <= int.MaxValue ? (int)ask : int.MaxValue,
        melt <= int.MaxValue ? (int)melt : int.MaxValue);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Board] Melt-beats-ask flag not raised for {lane.ItemId}: {ex.Message}");
    }
  }

  /// <summary>
  /// Evaluates the pricing spine over banked sale history and banked board snapshot for one lane.
  /// Returns null when storage fails.
  /// </summary>
  internal static (LaneAnswer Answer, List<MarketEvents.BoardListing> Snapshot, long ScanAt,
    List<SaleHistorySchema.BankedSale> SalesRaw, bool HqPricing)? EvaluateBanked(uint itemId, bool isHq, long? currentAsk)
  {
    try
    {
      var settings = LivePricingSettings.Read(itemId);
      var cfg = LaneEvaluation.Config(settings.Lane);
      var hqPricing = settings.HqPricing && isHq;

      var salesRaw = GilStorage.ReadSaleHistory(itemId);
      var (snapshot, scanAt) = GilStorage.GetBoardSnapshot(itemId);
      var answer = LaneEvaluation.EvaluateBanked(
        Plugin.Clock, salesRaw, snapshot, isHq, hqPricing, cfg,
        communityProvider: () => UniversalisHistory.TryGet(itemId),
        fallbackVelocityProvider: () => UniversalisStats.TryGet(itemId, isHq)?.Velocity,
        currentAsk);

      return (answer, snapshot, scanAt, salesRaw, hqPricing);
    }
    catch
    {
      return null;
    }
  }

  /// <summary>Computes the floor-checked relist price and doubt branch for one standing lane.</summary>
  internal static (long? Honest, DoubtBranch Doubt) ComputeHonestRelist(
    uint itemId, bool isHq, long? currentAsk, Lumina.Excel.ExcelSheet<Item> itemSheet)
  {
    try
    {
      if (!itemSheet.TryGetRow(itemId, out _)) return (null, DoubtBranch.None);

      if (EvaluateBanked(itemId, isHq, currentAsk) is not { } banked)
        return (null, DoubtBranch.None);
      var answer = banked.Answer;

      var floor = LivePricingSettings.Read(itemId).Floor(ItemCatalog.VendorPrice(itemId));
      return (LaneEvaluation.HonestRelist(answer.Decision, floor), answer.Decision.Doubt);
    }
    catch
    {
      return (null, DoubtBranch.None);
    }
  }
}
