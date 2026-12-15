namespace Scrooge;

/// <summary>
/// Resolves the recency half-life (in days) for an item's lane weighting from
/// <c>Plugin.Configuration</c>. Excluded from <c>Scrooge.Tests</c> so pure tests pass
/// <see cref="LaneConfig.HalfLifeDays"/> directly.
/// </summary>
internal static class LaneHalfLife
{
  public static double Resolve(uint itemId) => Plugin.Configuration.LaneHalfLifeDays;
}
