using ECommons.DalamudServices;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Home-world sale velocity and sale recency from Universalis for the routing engine.
/// Composes <see cref="UniversalisQueue{TScope, TResult}"/> for queueing, debouncing,
/// backoff, TTL, trust gating, and SQLite-backed landing.
/// </summary>
internal static class UniversalisStats
{
  private static readonly UniversalisQueue<uint, UniversalisStat> Queue = new(
    Plugin.Clock,
    (world, _) => GilStorage.GetUniversalisStats(world),
    (world, ids, token) => UniversalisClient.FetchAsync(Plugin.Network, world, ids, token),
    (world, rows, fetchedAt) => GilStorage.UpsertUniversalisStats(world, rows.Values.ToList(), fetchedAt),
    action => Svc.Framework.RunOnFrameworkThread(action),
    stat => stat.ItemId,
    stat => stat.LastUploadAt,
    id => new UniversalisStat(id, 0, 0, null, null),
    logTag: "Universalis",
    logDebug: msg => Svc.Log.Debug(msg),
    logWarning: msg => Svc.Log.Warning(msg),
    onLanded: (world, count) => Svc.Log.Debug($"[Universalis] {count} items landed for world {world}"));

  /// <summary>Bumped when fetched data lands so open windows can re-evaluate.</summary>
  internal static int Version => Queue.Version;

  /// <summary>
  /// Items queued or in flight for the lookup count readout. Preserved as a Bench
  /// reflection entry point; keep the property name and signature intact.
  /// </summary>
  internal static int PendingCount => Queue.PendingCount;

  /// <summary>Seconds until a failed round's back-off lifts, or 0 when healthy.</summary>
  internal static int BackoffRemainingSeconds => Queue.BackoffRemainingSeconds;

  /// <summary>Whether a stats fetch is currently queued or in flight for <paramref name="itemId"/>.</summary>
  internal static bool IsPending(uint itemId) => Queue.IsPending(itemId);

  /// <summary>Arms the stats queue for background fetches.</summary>
  internal static void Initialize() => Queue.Initialize();

  /// <summary>Cancels active background fetches on unload.</summary>
  internal static void Dispose() => Queue.Dispose();

  /// <summary>
  /// Trusted stats for one item variant, or null when disabled, world is unknown, uncached,
  /// expired, or outside the trust window. Misses queue a fetch. Framework/draw thread only.
  /// </summary>
  internal static (double Velocity, int? LastSaleDaysAgo)? TryGet(uint itemId, bool isHq)
  {
    var cfg = Plugin.Configuration;
    if (!cfg.EnableUniversalis || !Queue.IsInitialized)
      return null;

    if (HomeWorldId() is not uint world)
      return null;

    if (!Queue.TryGet(world, itemId, cfg.UniversalisCacheTtlHours, cfg.UniversalisTrustDays, out var stat))
      return null;

    var now = Plugin.Clock.UnixSeconds();
    var velocity = isHq ? stat.HqVelocity : stat.NqVelocity;
    int? saleDays = stat.LastSaleAt is long sale ? Durations.WholeDays(now - sale) : null;
    return (velocity, saleDays);
  }

  /// <summary>Home world ID, or null when the player is not loaded yet.</summary>
  private static uint? HomeWorldId()
  {
    if (Plugin.Game.Player is not { } player)
      return null;
    var world = player.HomeWorld;
    return world != 0 ? world : null;
  }
}
