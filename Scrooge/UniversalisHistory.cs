using ECommons.DalamudServices;
using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Community sale-history fallback: Universalis data-center settled sales, consulted only when the
/// local lane is too thin to price. Composes <see cref="UniversalisQueue{TScope, TResult}"/> for
/// queueing, debouncing, backoff, TTL, trust gating, and SQLite-backed landing.
/// </summary>
internal static class UniversalisHistory
{
  private static readonly UniversalisQueue<string, UniversalisHistoryResult> Queue = new(
    Plugin.Clock,
    LoadScope,
    (dc, ids, token) => UniversalisClient.FetchHistoryAsync(Plugin.Network, dc, ids, token),
    PersistScope,
    action => Svc.Framework.RunOnFrameworkThread(action),
    result => result.ItemId,
    result => result.LastUploadAt,
    id => new UniversalisHistoryResult(id, Array.Empty<LaneSale>(), null),
    logTag: "UniversalisHistory",
    logDebug: msg => Svc.Log.Debug(msg),
    logWarning: msg => Svc.Log.Warning(msg),
    onLanded: (dc, count) => Svc.Log.Info($"[UniversalisHistory] {count} {(count == 1 ? "item" : "items")} landed for DC {dc}"));

  /// <summary>The last refusal logged, so a refused data center warns once rather than every frame.</summary>
  private static string? _lastRefusal;

  /// <summary>Bumped whenever a fetch round lands so UI callers can re-evaluate cold reads. Framework thread only.</summary>
  internal static int Version => Queue.Version;

  /// <summary>
  /// Items queued or in flight for the header's lookup count. Preserved as a Bench
  /// reflection entry point; keep the property name and signature intact.
  /// </summary>
  internal static int PendingCount => Queue.PendingCount;

  /// <summary>Seconds until a failed round's back-off lifts, or 0 when healthy.</summary>
  internal static int BackoffRemainingSeconds => Queue.BackoffRemainingSeconds;

  /// <summary>Arms the community history queue for background fetches.</summary>
  internal static void Initialize() => Queue.Initialize();

  /// <summary>Cancels active background fetches on unload.</summary>
  internal static void Dispose() => Queue.Dispose();

  /// <summary>
  /// Community settled sales for <paramref name="itemId"/>, or null when unavailable, uncached,
  /// expired, or outside the trust window. A miss queues a background fetch. Framework thread only.
  /// </summary>
  internal static IReadOnlyList<LaneSale>? TryGet(uint itemId)
  {
    var cfg = Plugin.Configuration;
    if (!cfg.EnableUniversalis || !Queue.IsInitialized)
      return null;

    if (DataCenterName() is not string dc)
      return null;

    if (!Queue.TryGet(dc, itemId, cfg.UniversalisCacheTtlHours, cfg.UniversalisTrustDays, out var row))
      return null;

    return row.Sales.Count > 0 ? row.Sales : null;
  }

  /// <summary>
  /// Warms the community-history cache at run start for standing <c>lane_held</c> items.
  /// Misses and TTL-expired rows queue like a <see cref="TryGet"/> miss. Framework thread only.
  /// </summary>
  internal static void Prefetch(IReadOnlyCollection<uint> itemIds)
  {
    var cfg = Plugin.Configuration;
    if (itemIds.Count == 0 || !cfg.EnableUniversalis || !Queue.IsInitialized)
      return;

    if (DataCenterName() is not string dc)
      return;

    var queued = Queue.Prefetch(dc, itemIds, cfg.UniversalisCacheTtlHours);
    if (queued > 0)
      Svc.Log.Info($"[UniversalisHistory] prefetching community history for {queued} thin-history {(queued == 1 ? "item" : "items")}");
  }

  /// <summary>
  /// Home data-center name (Universalis scope), or null when unavailable. On replay, uses the data
  /// center recorded at the start of the Round instead of the live World sheet.
  /// </summary>
  private static string? DataCenterName()
  {
    try
    {
#if DEBUG
      if (Plugin.Replay is { } replay)
        return DataCenterOnReplay(replay.DataCenter);
#endif
      return Said(ResolveFromGame());
    }
    catch (Exception ex)
    {
      Svc.Log.Debug($"[UniversalisHistory] DC resolve failed: {ex.Message}");
      return null;
    }
  }

  /// <summary>
  /// Resolves the home data center from the installed game's World sheet, or returns null with a
  /// refusal reason (both null when no player is loaded). Framework thread only.
  /// </summary>
  internal static Recording.DataCenterRecord.Answer ResolveFromGame()
  {
    if (Plugin.Game.Player is not { } player)
      return new(null, null);
    var world = player.HomeWorld;
    if (world == 0)
      return new(null, null);
    var row = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRow(world);
    var dataCenters = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.WorldDCGroupType>();
    var name = HomeDataCenter.Resolve(world, row.DataCenter.RowId, row.Unknown0,
      id => dataCenters.TryGetRow(id, out var dc) ? new HomeDataCenter.DataCenterRow(dc.Name.ToString(), dc.Region.RowId) : null,
      out var refusal);
    return new(name, refusal);
  }

  private static string? Said(Recording.DataCenterRecord.Answer answer)
  {
    if (answer is { Name: null, Refusal: null })
      return null;
    if (answer.Refusal is { } refusal && refusal != _lastRefusal)
      Svc.Log.Warning($"[UniversalisHistory] community history is off: {refusal}");
    _lastRefusal = answer.Refusal;
    return answer.Name;
  }

#if DEBUG
  private static string? _replaySaid;

  private static string? DataCenterOnReplay(Recording.DataCenterRecord.Answer? recorded)
  {
    var (answer, line) = Replaying.ReplayDataCenter.Choose(recorded, ResolveFromGame);
    if (line != _replaySaid)
    {
      _replaySaid = line;
      Svc.Log.Info(line);
    }
    return answer == recorded ? answer.Name : Said(answer);
  }
#endif

  private static Dictionary<uint, (UniversalisHistoryResult Result, long FetchedAt)> LoadScope(string dc, long freshAfter)
  {
    var banked = GilStorage.GetCommunityHistory(dc, freshAfter);
    if (banked.Count > 0)
      Svc.Log.Info($"[UniversalisHistory] {banked.Count} banked {(banked.Count == 1 ? "item" : "items")} restored for DC {dc}");

    var rows = new Dictionary<uint, (UniversalisHistoryResult, long)>(banked.Count);
    foreach (var (id, row) in banked)
      rows[id] = (new UniversalisHistoryResult(id, row.Sales, row.LastUploadAt), row.FetchedAt);
    return rows;
  }

  private static void PersistScope(string dc, IReadOnlyDictionary<uint, UniversalisHistoryResult> rows, long fetchedAt)
  {
    var rounds = new Dictionary<uint, CommunityHistorySchema.Row>(rows.Count);
    foreach (var (id, row) in rows)
      rounds[id] = new CommunityHistorySchema.Row(row.Sales, row.LastUploadAt, fetchedAt);
    GilStorage.UpsertCommunityHistory(dc, rounds);
  }
}
