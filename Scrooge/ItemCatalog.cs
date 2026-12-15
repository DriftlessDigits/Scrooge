using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using System;
using System.Linq;
using System.Threading;

namespace Scrooge;

/// <summary>
/// Cached Lumina <see cref="Item"/> sheet lookup service for name-to-ID resolution,
/// safe ID-to-name formatting, and vendor sell prices.
/// </summary>
internal static class ItemCatalog
{
  private static readonly object IndexLock = new();
  private static ItemNameIndex? _nameIndex;

  /// <summary>
  /// Resolves <paramref name="name"/> case-insensitively to its base Lumina item ID using a
  /// lazily cached index. When multiple <see cref="Item"/> rows share a name, marketable rows
  /// (<c>ItemSearchCategory.RowId != 0</c>) take precedence over non-marketable rows. Retries on
  /// later calls if sheet loading fails transiently.
  /// </summary>
  internal static bool TryResolveItemId(string? name, out uint itemId)
  {
    if (string.IsNullOrWhiteSpace(name))
    {
      itemId = 0;
      return false;
    }

    var index = Volatile.Read(ref _nameIndex);
    if (index is null)
    {
      lock (IndexLock)
      {
        index = _nameIndex;
        if (index is null)
        {
          try
          {
            var sheet = Svc.Data.GetExcelSheet<Item>();
            index = ItemNameIndex.Build(
              sheet.Select(row => new ItemNameRow(row.RowId, row.Name.ExtractText(), row.ItemSearchCategory.RowId != 0)));
            Volatile.Write(ref _nameIndex, index);
          }
          catch (Exception ex)
          {
            Svc.Log.Warning(ex, "[ItemCatalog] Failed to build item name index.");
            itemId = 0;
            return false;
          }
        }
      }
    }

    return index.TryResolve(name, out itemId);
  }

  /// <summary>
  /// Returns the Lumina item name for <paramref name="itemId"/>, or
  /// <c>(unknown item {itemId})</c> when zero, missing, empty, or unreadable. Never throws.
  /// </summary>
  internal static string GetItemName(uint itemId)
  {
    if (itemId == 0)
      return $"(unknown item {itemId})";

    try
    {
      if (Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var row))
      {
        var name = row.Name.ExtractText();
        if (!string.IsNullOrEmpty(name))
          return name;
      }
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, $"[ItemCatalog] Item name lookup failed for {itemId}.");
    }

    return $"(unknown item {itemId})";
  }

  /// <summary>
  /// Returns the NPC vendor sell price (<c>Item.PriceLow</c>) for <paramref name="itemId"/>,
  /// or 0 when zero, missing, or unreadable. Never throws.
  /// </summary>
  internal static int VendorPrice(uint itemId)
  {
    if (itemId == 0)
      return 0;

    try
    {
      return Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var row)
        ? (int)row.PriceLow
        : 0;
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, $"[ItemCatalog] Vendor price lookup failed for {itemId}.");
      return 0;
    }
  }
}
