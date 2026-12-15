using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Board;

/// <summary>
/// Caches encoded icon IDs for banned items and bag inventory veils so live overlays
/// perform zero per-frame sheet or inventory scans.
/// </summary>
internal sealed class VeilIconCache
{
  private uint[] _alwaysVendorSnapshot = [];
  private HashSet<int> _alwaysVendorBagIcons = [];
  private int _veilStamp = -1;
  private int _veilScopeVersion = -1;
  private HashSet<int> _veilIncludedIcons = [];
  private HashSet<int> _veilVendorIcons = [];

  private static class BannedCache
  {
    private static uint[] _snapshot = [];
    private static HashSet<int> _exactIcons = [];
    private static HashSet<int> _anyQualityIcons = [];

    internal static BoardCache.BannedIconSets Get()
    {
      var configured = Plugin.Configuration.BannedItemIds;
      if (SnapshotMatches(configured, _snapshot))
        return new BoardCache.BannedIconSets(_exactIcons, _anyQualityIcons);

      var nextSnapshot = configured.ToArray();
      var exact = new HashSet<int>();
      var anyQuality = new HashSet<int>();
      if (nextSnapshot.Length > 0)
      {
        var itemSheet = Svc.Data.GetExcelSheet<Item>();
        foreach (var id in nextSnapshot)
        {
          var (baseId, isHq) = ItemVariant.Decode(id);
          if (!itemSheet.TryGetRow(baseId, out var row) || row.Icon == 0) continue;
          var baseIcon = (int)row.Icon;
          exact.Add(ItemVariant.EncodeIcon(baseIcon, isHq));
          anyQuality.Add(baseIcon);
          anyQuality.Add(ItemVariant.EncodeIcon(baseIcon, true));
        }
      }

      _snapshot = nextSnapshot;
      _exactIcons = exact;
      _anyQualityIcons = anyQuality;
      return new BoardCache.BannedIconSets(_exactIcons, _anyQualityIcons);
    }
  }

  /// <summary>
  /// Cached icon sets for <see cref="Configuration.BannedItemIds"/>, invalidated when the
  /// configured ban list changes.
  /// </summary>
  internal static BoardCache.BannedIconSets BannedIcons() => BannedCache.Get();

  /// <summary>
  /// Cached icon IDs for live bag inventory veils (green = included in <paramref name="scope"/>,
  /// amber = Always Vendor), invalidated on cache refreshes, scope changes, or config updates.
  /// </summary>
  internal (HashSet<int> Included, HashSet<int> Vendor) InventoryVeilIcons(
    RoundScope scope,
    IReadOnlyList<FrontDoorRow> frontDoorRows,
    int evidenceStamp)
  {
    var vendorConfig = Plugin.Configuration.AlwaysVendorItemIds;
    var vendorMatched = SnapshotMatches(vendorConfig, _alwaysVendorSnapshot);
    if (_veilStamp == evidenceStamp && _veilScopeVersion == scope.Version && vendorMatched)
      return (_veilIncludedIcons, _veilVendorIcons);

    if (!vendorMatched)
      RefreshAlwaysVendorBagIcons(Svc.Data.GetExcelSheet<Item>());

    var included = new HashSet<int>();
    var vendor = new HashSet<int>(_alwaysVendorBagIcons);

    foreach (var row in frontDoorRows)
    {
      if (row.BaseIconId <= 0) continue;
      var iconId = ItemVariant.EncodeIcon(row.BaseIconId, row.IsHq);
      if (vendorConfig.Contains(ItemVariant.Encode(row.ItemId, row.IsHq)))
        vendor.Add(iconId);
      else if (scope.IsIncluded(row.ItemId, row.IsHq, row.HasPullIntent))
        included.Add(iconId);
    }

    _veilIncludedIcons = included;
    _veilVendorIcons = vendor;
    _veilStamp = evidenceStamp;
    _veilScopeVersion = scope.Version;
    return (_veilIncludedIcons, _veilVendorIcons);
  }

  /// <summary>
  /// Rebuilds the cached Always Vendor bag icon snapshot and invalidates the veil cache.
  /// </summary>
  internal void RefreshAlwaysVendorBagIcons(Lumina.Excel.ExcelSheet<Item> itemSheet)
  {
    var configured = Plugin.Configuration.AlwaysVendorItemIds;
    _alwaysVendorSnapshot = configured.ToArray();
    var icons = new HashSet<int>();

    if (configured.Count > 0 && Plugin.Game.Bag is { } bag)
    {
      foreach (var slot in bag.Slots)
      {
        if (slot.ItemId == 0) continue;
        var fullId = ItemVariant.Encode(slot.ItemId, slot.IsHq);
        if (!configured.Contains(fullId)) continue;
        if (itemSheet.TryGetRow(slot.ItemId, out var row) && row.Icon > 0)
          icons.Add(ItemVariant.EncodeIcon((int)row.Icon, slot.IsHq));
      }
    }

    _alwaysVendorBagIcons = icons;
    _veilStamp = -1;
  }

  /// <summary>Returns true when <paramref name="current"/> contains the exact same IDs as <paramref name="snapshot"/>.</summary>
  internal static bool SnapshotMatches(HashSet<uint> current, uint[] snapshot)
  {
    if (current.Count != snapshot.Length) return false;
    for (var i = 0; i < snapshot.Length; i++)
      if (!current.Contains(snapshot[i])) return false;
    return true;
  }
}
