using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>
/// Shared helper for reading ImGui table sort specifications and ordering row collections.
/// </summary>
internal static class TableSort
{
  /// <summary>
  /// The raw sort spec ImGui holds for whichever table is open.
  /// Unsorted tables read as (0, ascending), matching the default-sort column.
  /// </summary>
  internal static (int Column, bool Ascending) Spec()
  {
    var specs = ImGui.TableGetSortSpecs();
    if (specs.SpecsCount > 0)
    {
      var spec = specs.Specs;
      return (spec.ColumnIndex, spec.SortDirection == ImGuiSortDirection.Ascending);
    }
    return (0, true);
  }

  /// <summary>Orders a list by one key in the direction the header asked for.</summary>
  internal static List<T> Order<T, TKey>(List<T> list, Func<T, TKey> keySelector, bool ascending)
  {
    return ascending
        ? list.OrderBy(keySelector).ToList()
        : list.OrderByDescending(keySelector).ToList();
  }

  /// <summary>Orders nullable integers with nulls always last, breaking ties by secondary name.</summary>
  internal static List<T> NullsLast<T>(
    IEnumerable<T> rows, Func<T, int?> value, Func<T, string> name, bool ascending)
    => ascending
      ? rows.OrderBy(r => value(r) is null ? 1 : 0).ThenBy(r => value(r) ?? 0)
            .ThenBy(name, StringComparer.OrdinalIgnoreCase).ToList()
      : rows.OrderBy(r => value(r) is null ? 1 : 0).ThenByDescending(r => value(r) ?? 0)
            .ThenBy(name, StringComparer.OrdinalIgnoreCase).ToList();
}
