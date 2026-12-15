using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Pure row-selection for standing Pull &amp; Vendor listings that ride a Listings pinch
/// instead of waiting for a separate Retainers pass. Pure and Dalamud-free (linked into Scrooge.Tests).
/// </summary>
internal static class VendorRider
{
  /// <summary>Groups riding candidates by the retainer whose visit executes them.</summary>
  internal static Dictionary<string, List<T>> ByRetainer<T>(
    IEnumerable<T> items, Func<T, string> retainerOf)
  {
    var map = new Dictionary<string, List<T>>(StringComparer.Ordinal);
    foreach (var item in items)
    {
      var name = retainerOf(item);
      if (!map.TryGetValue(name, out var list))
        map[name] = list = new List<T>();
      list.Add(item);
    }
    return map;
  }

  /// <summary>Returns riding items belonging to <paramref name="retainerName"/>.</summary>
  internal static List<T> ForRetainer<T>(
    IEnumerable<T> items, Func<T, string> retainerOf, string retainerName)
    => items
       .Where(i => string.Equals(retainerOf(i), retainerName, StringComparison.Ordinal))
       .ToList();

  /// <summary>
  /// Returns the run-log vendor reason for a riding standing listing: Review wording
  /// only when the player explicitly ruled the row in Review, otherwise the binding
  /// floor sentence.
  /// </summary>
  internal static string VendorReason(bool playerResolved, EffectiveFloor floor)
    => playerResolved
      ? RunLogVoice.Reasons.PulledAndVendoredFromReview
      : RunLogVoice.Reasons.SoldUnderFloor(floor);
}
