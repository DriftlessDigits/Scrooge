using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>Minimal item-row projection used to build <see cref="ItemNameIndex"/> without Lumina dependencies.</summary>
/// <param name="RowId">Lumina <c>Item</c> row ID.</param>
/// <param name="Name">Extracted item display name.</param>
/// <param name="IsMarketable">Whether the item carries a non-zero market search category.</param>
internal readonly record struct ItemNameRow(uint RowId, string Name, bool IsMarketable);

/// <summary>
/// Case-insensitive name-to-ID index over item rows, prioritizing the first marketable row
/// (<c>ItemSearchCategory.RowId != 0</c>) when names collide and falling back to the first
/// non-marketable row otherwise.
/// </summary>
internal sealed class ItemNameIndex
{
  private readonly Dictionary<string, uint> _byName;

  private ItemNameIndex(Dictionary<string, uint> byName) => _byName = byName;

  /// <summary>Total distinct item names indexed.</summary>
  internal int Count => _byName.Count;

  /// <summary>
  /// Builds an index from <paramref name="rows"/>, skipping row 0 and empty names.
  /// The first marketable row wins over non-marketable rows with the same name.
  /// </summary>
  internal static ItemNameIndex Build(IEnumerable<ItemNameRow> rows)
  {
    var map = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
    var marketable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    foreach (var row in rows)
    {
      if (row.RowId == 0 || string.IsNullOrWhiteSpace(row.Name))
        continue;

      if (row.IsMarketable)
      {
        if (marketable.Add(row.Name))
          map[row.Name] = row.RowId;
      }
      else
      {
        map.TryAdd(row.Name, row.RowId);
      }
    }

    return new ItemNameIndex(map);
  }

  /// <summary>Resolves <paramref name="name"/> case-insensitively to its indexed item ID.</summary>
  internal bool TryResolve(string? name, out uint itemId)
  {
    if (string.IsNullOrWhiteSpace(name))
    {
      itemId = 0;
      return false;
    }

    return _byName.TryGetValue(name, out itemId);
  }
}
