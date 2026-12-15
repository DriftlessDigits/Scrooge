using System;
using System.Collections.Generic;

namespace Scrooge.Board;

/// <summary>
/// A listed variant's scoring operands - the facts behind its four numbers,
/// not the numbers themselves.
/// </summary>
internal readonly record struct ListedFacts(
  int Ilvl, long OwnSale, long CommunityMedian, int CommunitySamples, bool CommunityFallback,
  int? SealValue, DesynthSkillupColor? SkillupColor);

/// <summary>One bag variant displayed on the Hawk Wares front-door checklist (listable or routable gear).</summary>
internal sealed class FrontDoorRow
{
  public uint ItemId { get; init; }
  public string Name { get; init; } = "";
  public bool IsHq { get; init; }
  public int Quantity { get; init; }
  public bool IsAlwaysVendor { get; init; }
  public bool HasPullIntent { get; init; }
  public int LastSalePrice { get; init; }
  public bool LastSaleStale { get; init; }
  public RouteTagMap.Result RouteTag { get; init; }
  public int BaseIconId { get; init; }
  public bool IsListable { get; init; }
}

/// <summary>
/// Thin facade over the board's three read/scoring collaborators:
/// <see cref="BagRouterService"/>, <see cref="ListedLaneService"/>, and <see cref="VeilIconCache"/>.
/// Preserves one evidence version stamp and exact event sequencing for all surfaces.
/// </summary>
internal sealed class BoardCache
{
  /// <summary>Cached banned-item icon sets for inventory (exact HQ/NQ) and sell-list (any quality) overlays.</summary>
  internal readonly record struct BannedIconSets(HashSet<int> Exact, HashSet<int> AnyQuality);

  private readonly BagRouterService _bagRouter;
  private readonly ListedLaneService _listedLanes;
  private readonly VeilIconCache _veilIcons;
  private int _evidenceStamp;

  /// <summary>Raised at the top of <see cref="Refresh"/>, before any bag scan or row build.</summary>
  internal event System.Action? Rescanned;

  /// <summary>Raised at the end of <see cref="RefreshListings"/> after listings and scopes settle.</summary>
  internal event System.Action? ListingsRefreshed;

  /// <summary>Raised at the end of <see cref="RefreshHeldFlags"/> after open flags reload.</summary>
  internal event System.Action? HeldFlagsRefreshed;

  internal BoardCache(Action<RoutedItem, RoutingExit> recordRoutedSignal)
  {
    _veilIcons = new VeilIconCache();
    _listedLanes = new ListedLaneService();
    _bagRouter = new BagRouterService(recordRoutedSignal, _veilIcons.RefreshAlwaysVendorBagIcons);
  }

  internal IReadOnlyList<RoutedItem> Items => _bagRouter.Items;
  internal IReadOnlyList<ListedLine> Listed => _listedLanes.Listed;
  internal IReadOnlyList<ListableItem> BellGateRows => _bagRouter.BellGateRows;
  internal IReadOnlyList<FrontDoorRow> FrontDoorRows => _bagRouter.FrontDoorRows;
  internal IReadOnlyList<StandingFlag> HeldFlags => _listedLanes.HeldFlags;
  internal IReadOnlySet<BellVariant> RouterJurisdiction => _bagRouter.RouterJurisdiction;
  internal IReadOnlyDictionary<(uint ItemId, bool IsHq), long> ReconBankTimes => _listedLanes.ReconBankTimes;
  internal int CofferCount => _bagRouter.CofferCount;
  internal int? VentureStock => _bagRouter.VentureStock;
  internal SealRate SealRate => _bagRouter.SealRate;
  internal bool SealRateMeasured => _bagRouter.SealRateMeasured;
  internal int SkillupYellow => _bagRouter.SkillupYellow;
  internal int SkillupRed => _bagRouter.SkillupRed;
  internal MeltPriorTable MeltPriors => _bagRouter.MeltPriors;
  internal long LastFullScanAt => _listedLanes.LastFullScanAt;
  internal bool HasRetainerScan => _listedLanes.HasRetainerScan;

  /// <summary>When recon last banked a decision (unix seconds), or 0 when it never has.</summary>
  internal long ReconLastBankedAt => _listedLanes.ReconLastBankedAt;

  /// <summary>How many variants recon is holding a banked decision for.</summary>
  internal int ReconBankedCount => _listedLanes.ReconBankedCount;
  internal int ListedNow => _listedLanes.ListedNow;
  internal int EvidenceStamp => _evidenceStamp;

  /// <summary>Most recent persisted override per variant with unix timestamp (context-only, never auto-applied).</summary>
  internal PastRuling? PastRulingFor(uint itemId, bool isHq)
    => _bagRouter.PastRulingFor(itemId, isHq);

  /// <summary>Cached dreamer-free market summary for Review facts.</summary>
  internal ReviewMarketInfo ReviewMarketSummary(uint itemId, bool isHq, long? currentAsk)
    => _listedLanes.ReviewMarketSummary(itemId, isHq, currentAsk);

  /// <summary>Cached player desynth rollup (attempts, average gil) for Review facts.</summary>
  internal (int Attempts, long Average) MeltRollupSummary(uint itemId, bool isHq)
    => _listedLanes.MeltRollupSummary(itemId, isHq);

  /// <summary>Cached banned-item icon sets for inventory and sell-list overlays.</summary>
  internal static BannedIconSets BannedIcons() => VeilIconCache.BannedIcons();

  /// <summary>Cached icon IDs for live bag inventory veils.</summary>
  internal (HashSet<int> Included, HashSet<int> Vendor) InventoryVeilIcons(RoundScope scope)
    => _veilIcons.InventoryVeilIcons(scope, _bagRouter.FrontDoorRows, _evidenceStamp);

  /// <summary>True when new Universalis answers landed since the last bag scan.</summary>
  internal bool UniversalisLanded() => _bagRouter.UniversalisLanded();

  /// <summary>The last settled sale for one variant, or null when the book has none.</summary>
  internal (int Price, long Timestamp, int? SoldAfterDays)? LastSaleFor(uint itemId, bool isHq)
    => _listedLanes.LastSaleFor(itemId, isHq);

  /// <summary>A listed variant's scoring operands, or null when this refresh never scored it.</summary>
  internal ListedFacts? ListedFactsFor(uint itemId, bool isHq)
    => _listedLanes.ListedFactsFor(itemId, isHq);

  /// <summary>The doubt branch a standing lane's price was decided through, or null when none was banked.</summary>
  internal DoubtBranch? ListedDoubtFor(uint itemId, bool isHq, string retainer)
    => _listedLanes.ListedDoubtFor(itemId, isHq, retainer);

  /// <summary>The Refresh-time relist preview for one standing lane, or null when unscored or held.</summary>
  internal long? RelistPreview(uint itemId, bool isHq, string retainer)
    => _listedLanes.RelistPreview(itemId, isHq, retainer);

  /// <summary>The doors for a listed variant.</summary>
  internal ExitDoors ListedDoors(uint itemId, bool isHq)
    => _listedLanes.ListedDoors(itemId, isHq);

  /// <summary>Melt score grade for a listed variant.</summary>
  internal MeltGrade ListedMeltGrade(uint itemId, bool isHq)
    => _listedLanes.ListedMeltGrade(itemId, isHq);

  /// <summary>Four-score strip (List, Melt, GC, Vendor) for a listed lane.</summary>
  internal long?[] ListedRowScores(uint itemId, bool isHq, string retainer)
    => _listedLanes.ListedRowScores(itemId, isHq, retainer);

  /// <summary>
  /// Evaluates the pricing spine over banked sale history and banked board snapshot for one lane.
  /// </summary>
  internal static (LaneAnswer Answer, List<MarketEvents.BoardListing> Snapshot, long ScanAt,
    List<SaleHistorySchema.BankedSale> SalesRaw, bool HqPricing)? EvaluateBanked(uint itemId, bool isHq, long? currentAsk)
    => ListedLaneService.EvaluateBanked(itemId, isHq, currentAsk);

  internal static int VendorPriceOf(uint itemId) => ItemCatalog.VendorPrice(itemId);

  /// <summary>Whether the item is desynthable equipment (excludes fish, furnishings, and non-desynthable gear).</summary>
  internal static bool IsDesynthableEquipment(uint itemId)
    => BagRouterService.IsDesynthableEquipment(itemId);

  /// <summary>Full board re-read in exact dependency order: bags, held flags, then listings.</summary>
  internal void RefreshAll()
  {
    Refresh();
    RefreshHeldFlags();
    RefreshListings();
  }

  /// <summary>Refreshes own-board listings, listable bag items, coffers, and Review scope filter.</summary>
  internal void RefreshListings()
  {
    _evidenceStamp++;
    _listedLanes.RefreshListings();
    _bagRouter.RefreshListableAndCoffers();
    ApplyScopeFilter();
    ListingsRefreshed?.Invoke();
  }

  /// <summary>Re-applies active <see cref="RoundScope"/> exclusions in memory without rescanning bags.</summary>
  internal void ApplyScopeFilter()
  {
    _bagRouter.ApplyScopeFilter();
    _evidenceStamp++;
  }

  /// <summary>Resets Review-originated player overrides back to pre-picked exits while keeping pull intents.</summary>
  internal void ClearPlayerOverrides()
  {
    if (_bagRouter.ClearPlayerOverrides())
      _evidenceStamp++;
  }

  /// <summary>Consumes any open pull intent for <paramref name="itemId"/> and clears its row flag.</summary>
  internal void ConsumePullIntent(uint itemId, bool isHq)
    => _bagRouter.ConsumePullIntent(itemId, isHq);

  /// <summary>
  /// Rescans bag gear, updates routing verdicts, warms local melt rollups, and scores standing lanes.
  /// Raises <see cref="Rescanned"/> before scanning bags so listeners drop stale row caches first.
  /// </summary>
  internal void Refresh()
  {
    var priorOverrides = _bagRouter.CapturePriorOverrides();
    _evidenceStamp++;
    _bagRouter.ResetForRescan();
    _listedLanes.ClearReviewCaches();
    Rescanned?.Invoke();

    if (_bagRouter.ScanAndRoute(priorOverrides) is not { } batch)
      return;

    foreach (var item in _bagRouter.AllRoutedItems)
      _listedLanes.WarmReviewCaches(item.ItemId, item.IsHq);

    _listedLanes.ScoreListedLanes(batch);
  }

  /// <summary>Loads open persistent flags and raises <see cref="HeldFlagsRefreshed"/>.</summary>
  internal void RefreshHeldFlags()
  {
    _evidenceStamp++;
    _listedLanes.RefreshHeldFlags();
    HeldFlagsRefreshed?.Invoke();
  }
}
