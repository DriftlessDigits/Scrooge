using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Pure summoning-bell snapshot dedupe rule: skips a bell snapshot inside 60 seconds
/// ONLY when both player gil and every retainer's balance match the latest banked reads.
/// Linked into <c>Scrooge.Tests</c>.
/// </summary>
internal static class BellSnapshotDedupe
{
  /// <summary>
  /// Returns <c>true</c> only when <paramref name="nowUnix"/> is strictly within 60 seconds
  /// of <paramref name="lastTimestamp"/>, <paramref name="playerGil"/> equals
  /// <paramref name="lastPlayerGil"/>, <paramref name="lastRetainers"/> is non-empty, and
  /// <paramref name="currentRetainers"/> has the same count and identical balance for every
  /// retainer name.
  /// </summary>
  internal static bool ShouldSkip(
    long nowUnix,
    long playerGil,
    IReadOnlyList<(string Name, long Gil)> currentRetainers,
    long? lastTimestamp,
    long? lastPlayerGil,
    IReadOnlyDictionary<string, long>? lastRetainers)
  {
    if (lastTimestamp is not long prevTs || lastPlayerGil is not long prevGil)
      return false;
    if (nowUnix < prevTs || nowUnix - prevTs >= 60)
      return false;
    if (prevGil != playerGil)
      return false;
    if (lastRetainers is null || lastRetainers.Count == 0)
      return false;
    if (currentRetainers.Count != lastRetainers.Count)
      return false;

    var seen = new HashSet<string>(StringComparer.Ordinal);
    for (var i = 0; i < currentRetainers.Count; i++)
    {
      var (name, gil) = currentRetainers[i];
      if (!seen.Add(name))
        return false;
      if (!lastRetainers.TryGetValue(name, out var prevRetGil) || prevRetGil != gil)
        return false;
    }

    return true;
  }
}
