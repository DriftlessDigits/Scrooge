using System;

namespace Scrooge;

/// <summary>
/// Which logical data center a world is on - the scope Universalis answers community
/// history for. Dalamud-free and test-linked; the live caller hands it the two World
/// sheet columns and a data-center row lookup.
///
/// <para>The World sheet's <c>DataCenter</c> column names the world's region (via its
/// first logical data center), while the trailing column (<c>Unknown0</c> in older
/// sheet layouts) holds the world's own logical data center. Querying Universalis for
/// the region column would fetch the wrong market.</para>
///
/// <para>The guard: the world's own data center must sit in the same region as the
/// region column names. A layout change that moves the columns again fails that check
/// and is refused in words, never answered with a guess - the community fallback stays
/// silent until the code reads the right column.</para>
/// </summary>
internal static class HomeDataCenter
{
  /// <summary>One WorldDCGroupType row: its name and the region it sits in.</summary>
  internal readonly record struct DataCenterRow(string Name, uint Region);

  /// <summary>
  /// The world's logical data-center name, or null with <paramref name="refusal"/> saying
  /// why. <paramref name="regionDataCenter"/> is the World sheet's <c>DataCenter</c> column
  /// (the region); <paramref name="ownDataCenter"/> is the column holding the
  /// world's own data center.
  /// </summary>
  internal static string? Resolve(
    uint world, uint regionDataCenter, uint ownDataCenter,
    Func<uint, DataCenterRow?> row, out string? refusal)
  {
    if (ownDataCenter == 0)
    {
      refusal = $"world {world} names no data center of its own";
      return null;
    }

    if (row(ownDataCenter) is not { } own || string.IsNullOrWhiteSpace(own.Name))
    {
      refusal = $"world {world} names data center {ownDataCenter}, which the game data does not hold";
      return null;
    }

    if (row(regionDataCenter) is not { } region || region.Region != own.Region)
    {
      refusal = $"world {world}'s data center {own.Name} is not in the region its world row names (data center {regionDataCenter}): the World sheet's layout may have moved again";
      return null;
    }

    refusal = null;
    return own.Name;
  }
}
