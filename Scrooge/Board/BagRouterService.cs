using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Board;

/// <summary>
/// Owns bag scanning, routing evaluation, <see cref="RoundScope"/> filtering, front-door row
/// composition, pull-intent cache/consumption, past rulings, coffer count, and batch snapshots
/// (venture stock, weekly burn, seal rate, skillup pegs, and melt priors).
/// </summary>
internal sealed class BagRouterService
{
  private readonly Action<RoutedItem, RoutingExit> _recordRoutedSignal;
  private readonly Action<Lumina.Excel.ExcelSheet<Item>> _refreshAlwaysVendorBagIcons;

  private List<RoutedItem> _allRoutedItems = [];
  private List<RoutedItem> _items = [];
  private int? _ventureStock;
  private int? _weeklyBurn;
  private SealRate _sealRate;
  private int _uniVersion;
  private int _uniHistVersion;

  private List<ListableItem> _bellGateRows = [];
  private List<ListableItem> _unfilteredListable = [];
  private List<FrontDoorRow> _unfilteredGearFrontDoor = [];
  private List<FrontDoorRow> _frontDoorRows = [];
  private Dictionary<(uint ItemId, bool IsHq), string> _openPullIntents = [];

  private HashSet<BellVariant> _allJurisdictionVariants = [];
  private HashSet<BellVariant> _routerJurisdiction = [];
  private int _cofferCount;
  private int _skillupYellow;
  private int _skillupRed;
  private MeltPriorTable _meltPriors = MeltPriorTable.Empty;
  private bool _sealRateMeasured;
  private Dictionary<(uint ItemId, bool IsHq), (string PlayerVerdict, long CreatedAt)> _pastRulings = [];

  internal BagRouterService(
    Action<RoutedItem, RoutingExit> recordRoutedSignal,
    Action<Lumina.Excel.ExcelSheet<Item>> refreshAlwaysVendorBagIcons)
  {
    _recordRoutedSignal = recordRoutedSignal;
    _refreshAlwaysVendorBagIcons = refreshAlwaysVendorBagIcons;
  }

  internal IReadOnlyList<RoutedItem> Items => _items;
  internal IReadOnlyList<RoutedItem> AllRoutedItems => _allRoutedItems;
  internal IReadOnlyList<ListableItem> BellGateRows => _bellGateRows;
  internal IReadOnlyList<FrontDoorRow> FrontDoorRows => _frontDoorRows;
  internal IReadOnlySet<BellVariant> RouterJurisdiction => _routerJurisdiction;
  internal int CofferCount => _cofferCount;
  internal int? VentureStock => _ventureStock;
  internal SealRate SealRate => _sealRate;
  internal bool SealRateMeasured => _sealRateMeasured;
  internal int SkillupYellow => _skillupYellow;
  internal int SkillupRed => _skillupRed;
  internal MeltPriorTable MeltPriors => _meltPriors;

  /// <summary>Most recent persisted override per variant with unix timestamp (context-only, never auto-applied).</summary>
  internal PastRuling? PastRulingFor(uint itemId, bool isHq)
    => _pastRulings.TryGetValue((itemId, isHq), out var raw)
        && Enum.TryParse<RoutingExit>(raw.PlayerVerdict, out var exit)
      ? new PastRuling(exit, raw.CreatedAt)
      : null;

  /// <summary>Returns true when new Universalis stats or history landed since the last bag scan.</summary>
  internal bool UniversalisLanded()
    => UniversalisStats.Version != _uniVersion || UniversalisHistory.Version != _uniHistVersion;

  /// <summary>Captures current manual Review overrides (excluding pull-intent rows) prior to rescan.</summary>
  internal Dictionary<string, RoutingExit> CapturePriorOverrides()
  {
    var priorOverrides = new Dictionary<string, RoutingExit>(StringComparer.Ordinal);
    foreach (var existing in _allRoutedItems)
    {
      if (existing.PlayerOverrode && !existing.FromPullIntent)
        priorOverrides[BoardKeys.Bag(existing)] = existing.Pile;
    }
    return priorOverrides;
  }

  /// <summary>Clears routed bag collections and loads past rulings before raising <c>Rescanned</c>.</summary>
  internal void ResetForRescan()
  {
    _allRoutedItems = [];
    _items = [];
    _allJurisdictionVariants = [];
    _routerJurisdiction = [];
    _unfilteredGearFrontDoor = [];
    _pastRulings = LoadPastRulings();
  }

  /// <summary>
  /// Scans listable bag items and bag coffers, rebuilds front-door checklist rows, and updates
  /// open pull intents. Callers apply active <see cref="RoundScope"/> filtering next via <see cref="ApplyScopeFilter"/>.
  /// </summary>
  internal void RefreshListableAndCoffers()
  {
    _openPullIntents = LoadOpenPullIntents("Open pull intents unreadable");

    try
    {
      _unfilteredListable = ListableInventoryScanner.Scan();
      _bellGateRows = _unfilteredListable;
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Board] Listable inventory scan failed: {ex.Message}");
      _unfilteredListable = [];
      _bellGateRows = [];
    }

    RebuildFrontDoorRows(Svc.Data.GetExcelSheet<Item>());

    try { _cofferCount = CofferOrchestrator.CoffersInBags(); }
    catch { _cofferCount = 0; }
  }

  /// <summary>
  /// Runs the bag scan, routing evaluation, routing receipt banking, and front-door composition.
  /// Returns null when the bag inventory snapshot is unavailable.
  /// </summary>
  internal RoutingBatch? ScanAndRoute(Dictionary<string, RoutingExit> priorOverrides)
  {
    _uniVersion = UniversalisStats.Version;
    _uniHistVersion = UniversalisHistory.Version;
    var batch = RoutingInputService.BeginBatch();
    _ventureStock = batch.VentureStock;

    try { _weeklyBurn = GilStorage.MeasureWeeklyVentureBurn(); }
    catch { _weeklyBurn = null; }

    _sealRate = RoutingRules.SealRateFor(batch);
    _skillupYellow = batch.Rules.SkillupWorthYellow;
    _skillupRed = batch.Rules.SkillupWorthRed;
    _meltPriors = batch.MeltPriors;
    _sealRateMeasured = batch.SealRateEmpirical;
    var itemSheet = Svc.Data.GetExcelSheet<Item>();

    var pullIntents = LoadOpenPullIntents("Open pull intents unreadable during bag refresh");
    _openPullIntents = pullIntents;

    if (BagRouting.Variants(Plugin.Game,
          id => itemSheet.TryGetRow(id, out var row)
            ? new ItemShape(row.EquipSlotCategory.RowId != 0, row.Desynth != 0)
            : null) is not { } bagBatch)
    {
      RebuildFrontDoorRows(itemSheet);
      return null;
    }
    if (!bagBatch.GearsetsRead)
      Svc.Log.Warning("[Router] gearset module unreadable - this scan protects no item as in a gearset");

    var scope = Plugin.Accountant?.Conductor.Scope;
    var staleCutoff = Plugin.Configuration.StalePriceDays > 0
      ? Durations.DaysAgo(Plugin.Clock.UnixSeconds(), Plugin.Configuration.StalePriceDays)
      : 0L;

    foreach (var (slot, protections) in bagBatch.Routable)
    {
      var itemId = slot.ItemId;
      var isHq = slot.IsHq;

      if (RoutingInputService.Collect(batch, itemId, isHq, protections) is not { } inputs)
        continue;

      var verdict = RoutingRules.Evaluate(inputs, batch);
      var hasPullIntent = pullIntents.ContainsKey((itemId, isHq));
      var inScope = scope is null || scope.IsIncluded(itemId, isHq, hasPullIntent);

      if (!verdict.IsExcluded && verdict.Exit is not (RoutingExit.Ban or RoutingExit.Hold))
      {
        var baseIcon = itemSheet.TryGetRow(itemId, out var iconRow) ? (int)iconRow.Icon : 0;
        _unfilteredGearFrontDoor.Add(new FrontDoorRow
        {
          ItemId = itemId,
          Name = inputs.Name,
          IsHq = isHq,
          Quantity = slot.Quantity,
          IsAlwaysVendor = inputs.IsAlwaysVendor,
          HasPullIntent = hasPullIntent,
          LastSalePrice = inputs.LastSale?.Price ?? 0,
          LastSaleStale = inputs.LastSale is { } ls && staleCutoff > 0 && ls.Timestamp < staleCutoff,
          RouteTag = inputs.IsAlwaysVendor
            ? new RouteTagMap.Result(RouteTagMap.Verdict.None, "")
            : RouteTagMap.FromVerdict(verdict),
          BaseIconId = baseIcon,
          IsListable = false,
        });
      }

      var variant = new BellVariant(itemId, isHq);
      _allJurisdictionVariants.Add(variant);
      if (inScope)
        _routerJurisdiction.Add(variant);

      if (verdict.IsExcluded) continue;

      var doors = new ExitDoors(inputs.IsMarketable, inputs.IsDesynthable,
        (inputs.SealValue ?? 0) > 0, inputs.VendorPrice > 0);
      var prePick = ReviewModel.PrePickBagExit(verdict, doors);
      var item = new RoutedItem
      {
        ItemId = itemId,
        Name = inputs.Name,
        IsHq = isHq,
        Ilvl = inputs.Ilvl,
        Quantity = slot.Quantity,
        Container = slot.Container,
        SlotIndex = slot.Index,
        LastSalePrice = inputs.LastSale?.Price ?? 0,
        CommunityMedian = inputs.CommunityMedian ?? 0,
        CommunitySampleCount = inputs.CommunitySampleCount,
        MarketVelocity = inputs.MarketVelocity,
        CommunityFallback = inputs.Write?.FromDc ?? false,
        Verdict = verdict,
        Pile = prePick,
        PlayerOverrode = false,
        PastRuling = PastRulingFor(itemId, isHq),
        SkillupColor = inputs.DesynthSkillupEligible ? inputs.DesynthColor : null,
        SealValue = inputs.SealValue,
        Doors = doors,
      };

      if (PullIntentSchema.ApplyRowRouting(item, prePick, inScope, pullIntents, priorOverrides, BoardKeys.Bag(item)))
        _recordRoutedSignal(item, item.Pile);

      _allRoutedItems.Add(item);
      if (!inScope) continue;

      _items.Add(item);

      try
      {
        GilStorage.InsertRoutingReceipt(itemId, isHq, inputs.Ilvl,
          verdict.Exit.ToString(), verdict.Reason, verdict.IsReview,
          verdict.IsReview ? "Review" : "PrePicked", verdict.Scores,
          batch.SealToGilRate, batch.SealRateEmpirical,
          _sealRate.EffectiveRate, _sealRate.Discounted,
          batch.VentureStock, _weeklyBurn,
          item.CommunityFallback ? "community" : "world",
          item.SkillupColor);
      }
      catch (Exception ex)
      {
        Svc.Log.Warning($"[Board] Routing receipt not banked for {itemId}: {ex.Message}");
      }
    }

    _allRoutedItems = _allRoutedItems.OrderByDescending(i => i.Ilvl).ThenBy(i => i.Name).ToList();
    _items = _items.OrderByDescending(i => i.Ilvl).ThenBy(i => i.Name).ToList();
    RebuildFrontDoorRows(itemSheet);
    return batch;
  }

  /// <summary>
  /// Re-applies active <see cref="RoundScope"/> exclusions in memory across routed bag items,
  /// router jurisdiction, and listable inventory without rescanning bags or hitting SQLite.
  /// </summary>
  internal void ApplyScopeFilter()
  {
    var scope = Plugin.Accountant?.Conductor.Scope;
    bool Included(uint itemId, bool isHq)
      => scope is null || scope.IsIncluded(itemId, isHq, _openPullIntents.ContainsKey((itemId, isHq)));

    _items = _allRoutedItems.Where(i => Included(i.ItemId, i.IsHq)).ToList();
    _bellGateRows = _unfilteredListable.Where(r => Included(r.ItemId, r.IsHq)).ToList();
    _routerJurisdiction = _allJurisdictionVariants.Where(v => Included(v.ItemId, v.IsHq)).ToHashSet();
  }

  /// <summary>
  /// Resets Review-originated player overrides back to Scrooge's pre-picked exits.
  /// Returns true when any routed rows existed.
  /// </summary>
  internal bool ClearPlayerOverrides()
  {
    if (_allRoutedItems.Count == 0) return false;
    PullIntentSchema.ClearReviewOverrides(_allRoutedItems);
    return true;
  }

  /// <summary>
  /// Consumes any open pull intent for <paramref name="itemId"/>, removes it from the cached
  /// open-intent map, and clears <see cref="RoutedItem.FromPullIntent"/> on matching bag rows.
  /// </summary>
  internal void ConsumePullIntent(uint itemId, bool isHq)
  {
    try { GilStorage.ConsumePullIntent(itemId, isHq); }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Board] Pull intent not consumed for {itemId}: {ex.Message}");
    }
    _openPullIntents.Remove((itemId, isHq));
    PullIntentSchema.ClearPullIntentFlag(_allRoutedItems, itemId, isHq);
  }

  /// <summary>Whether the item is desynthable equipment (excludes fish, furnishings, and non-desynthable gear).</summary>
  internal static bool IsDesynthableEquipment(uint itemId)
  {
    try
    {
      return Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item)
        && item.EquipSlotCategory.RowId != 0
        && item.Desynth != 0;
    }
    catch { return false; }
  }

  private static Dictionary<(uint ItemId, bool IsHq), string> LoadOpenPullIntents(string failureContext)
  {
    try { return GilStorage.GetOpenPullIntents(); }
    catch (Exception ex)
    {
      Svc.Log.Debug($"[Board] {failureContext}: {ex.Message}");
      return [];
    }
  }

  private static Dictionary<(uint ItemId, bool IsHq), (string PlayerVerdict, long CreatedAt)> LoadPastRulings()
  {
    try { return GilStorage.GetLatestRoutingRulingsWithDate(); }
    catch { return []; }
  }

  private void RebuildFrontDoorRows(Lumina.Excel.ExcelSheet<Item> itemSheet)
  {
    var byVariant = new Dictionary<(uint ItemId, bool IsHq), FrontDoorRow>();

    foreach (var item in _unfilteredListable)
    {
      var baseIcon = itemSheet.TryGetRow(item.ItemId, out var row) ? (int)row.Icon : 0;
      MergeFrontDoorVariant(byVariant, new FrontDoorRow
      {
        ItemId = item.ItemId,
        Name = item.Name,
        IsHq = item.IsHq,
        Quantity = item.Quantity,
        IsAlwaysVendor = item.IsAlwaysVendor,
        HasPullIntent = _openPullIntents.ContainsKey((item.ItemId, item.IsHq)),
        LastSalePrice = item.LastSalePrice,
        LastSaleStale = item.LastSaleStale,
        RouteTag = item.RouteTag,
        BaseIconId = baseIcon,
        IsListable = true,
      }, addQuantity: true);
    }

    var gearByVariant = new Dictionary<(uint ItemId, bool IsHq), FrontDoorRow>();
    foreach (var gear in _unfilteredGearFrontDoor)
      MergeFrontDoorVariant(gearByVariant, gear, addQuantity: true);

    foreach (var (key, gear) in gearByVariant)
    {
      if (!byVariant.TryGetValue(key, out _))
        byVariant[key] = gear;
      else
        MergeFrontDoorVariant(byVariant, gear, addQuantity: false);
    }

    _frontDoorRows = byVariant.Values
      .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
      .ThenBy(r => r.IsHq)
      .ToList();
    _refreshAlwaysVendorBagIcons(itemSheet);
  }

  private static void MergeFrontDoorVariant(
    Dictionary<(uint ItemId, bool IsHq), FrontDoorRow> map, FrontDoorRow incoming, bool addQuantity)
  {
    var key = (incoming.ItemId, incoming.IsHq);
    if (!map.TryGetValue(key, out var existing))
    {
      map[key] = incoming;
      return;
    }

    map[key] = new FrontDoorRow
    {
      ItemId = existing.ItemId,
      Name = existing.Name,
      IsHq = existing.IsHq,
      Quantity = addQuantity ? existing.Quantity + incoming.Quantity : existing.Quantity,
      IsAlwaysVendor = existing.IsAlwaysVendor || incoming.IsAlwaysVendor,
      HasPullIntent = existing.HasPullIntent || incoming.HasPullIntent,
      LastSalePrice = existing.LastSalePrice > 0 ? existing.LastSalePrice : incoming.LastSalePrice,
      LastSaleStale = existing.LastSaleStale || incoming.LastSaleStale,
      RouteTag = existing.RouteTag.Verdict != RouteTagMap.Verdict.None ? existing.RouteTag : incoming.RouteTag,
      BaseIconId = existing.BaseIconId > 0 ? existing.BaseIconId : incoming.BaseIconId,
      IsListable = existing.IsListable || incoming.IsListable,
    };
  }
}
