using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scrooge;

/// <summary>
/// One item's market stats from Universalis, home world scope. Null
/// LastUploadAt means Universalis has no data for the item (never uploaded /
/// unmarketable) - cached as "known nothing" so it isn't refetched every round.
/// Timestamps are unix seconds.
/// </summary>
internal readonly record struct UniversalisStat(
  uint ItemId,
  double NqVelocity,
  double HqVelocity,
  long? LastSaleAt,
  long? LastUploadAt);

/// <summary>
/// One item's DC-scope SALE history from Universalis - the labeled community
/// fallback lane. Unlike the velocity path, this deliberately reads sale
/// prices (as a lane of settled community sales) because it only ever fires
/// when the local lane is too thin to price at all. Foreign LISTINGS are never
/// read; only settled sales. Null LastUploadAt = Universalis has no data.
/// </summary>
internal readonly record struct UniversalisHistoryResult(
  uint ItemId,
  IReadOnlyList<LaneSale> Sales,
  long? LastUploadAt);

/// <summary>
/// The raw Universalis REST consumer (universalis.app, community-crowdsourced
/// market data). Design rules: consumer only (never uploads), batch endpoint
/// (up to 100 items per request), polite pacing owned by the caller. Every request
/// goes out through the <see cref="INetwork"/> handed in, and every parse works from
/// the raw reply's text so a test or replay serves a recorded reply through the same
/// parse. Dalamud-free and linked into the tests. The velocity path (<see cref="FetchAsync"/>)
/// parses only per-quality sale velocity, most recent sale time, and lastUploadTime - prices
/// deliberately not read. The DC-scope history path (<see cref="FetchHistoryAsync"/>) is
/// the one sanctioned price-reading exception: a community sale lane used only
/// when the local lane is too thin to price.
/// </summary>
internal static class UniversalisClient
{
  internal const int MaxBatch = 100;

  /// <summary>Sale entries to pull per item for the community lane - enough to clear MinHistorySamples with headroom.</summary>
  internal const int HistoryEntries = 20;

  /// <summary>
  /// Fetches stats for up to MaxBatch items on one world through
  /// <paramref name="network"/> (live: <c>Plugin.Network</c>). Items Universalis
  /// has never seen come back with null LastUploadAt. Throws on network or
  /// parse failure - the caller owns retry/back-off policy.
  /// </summary>
  internal static async Task<List<UniversalisStat>> FetchAsync(
    INetwork network, uint worldId, IReadOnlyList<uint> itemIds, CancellationToken token)
  {
    var reply = await network.GetAsync(StatsUrl(worldId, itemIds), token).ConfigureAwait(false);
    return ParseStats(reply, itemIds);
  }

  /// <summary>
  /// The stats request: listings=0 because prices are not consumed, entries=1 because
  /// one most-recent sale is enough for the recency signal.
  /// </summary>
  internal static string StatsUrl(uint worldId, IReadOnlyList<uint> itemIds)
    => $"https://universalis.app/api/v2/{worldId}/{string.Join(",", itemIds)}?listings=0&entries=1";

  /// <summary>
  /// Parses a stats reply for the <paramref name="itemIds"/> it asked for (see
  /// <see cref="ParseReply"/>): an item Universalis cannot resolve reads as "known nothing".
  /// </summary>
  internal static List<UniversalisStat> ParseStats(NetworkReply reply, IReadOnlyList<uint> itemIds)
    => ParseReply(reply, itemIds, ParseItem, id => new UniversalisStat(id, 0, 0, null, null));

  /// <summary>
  /// Fetches DC-scope SALE history for up to MaxBatch items through
  /// <paramref name="network"/> (live: <c>Plugin.Network</c>). <paramref name="scope"/>
  /// is a Universalis world/DC/region name (data-center name for the community
  /// fallback, e.g. "Aether"). Items Universalis has never seen come back with
  /// null LastUploadAt and no sales. Throws on network/parse failure - the
  /// caller owns retry/back-off.
  /// </summary>
  internal static async Task<List<UniversalisHistoryResult>> FetchHistoryAsync(
    INetwork network, string scope, IReadOnlyList<uint> itemIds, CancellationToken token)
  {
    var reply = await network.GetAsync(HistoryUrl(scope, itemIds), token).ConfigureAwait(false);
    return ParseHistoryReply(reply, itemIds);
  }

  /// <summary>The DC-scope history request, <see cref="HistoryEntries"/> sales per item.</summary>
  internal static string HistoryUrl(string scope, IReadOnlyList<uint> itemIds)
    => $"https://universalis.app/api/v2/history/{scope}/{string.Join(",", itemIds)}?entriesToReturn={HistoryEntries}";

  /// <summary>
  /// Parses a history reply for the <paramref name="itemIds"/> it asked for (see
  /// <see cref="ParseReply"/>): an item Universalis cannot resolve reads as no data.
  /// </summary>
  internal static List<UniversalisHistoryResult> ParseHistoryReply(NetworkReply reply, IReadOnlyList<uint> itemIds)
    => ParseReply(reply, itemIds, ParseHistory, id => new UniversalisHistoryResult(id, Array.Empty<LaneSale>(), null));

  /// <summary>
  /// The one reply shape both endpoints share. A single unknown item answers 404 instead
  /// of listing itself as unresolved, and reads as <paramref name="unknown"/>; any other
  /// non-success status throws as the live response did. A multi-item body keys its items
  /// by id and lists the ids it could not resolve; a single-item body is the item itself.
  /// </summary>
  /// <param name="reply">The raw reply.</param>
  /// <param name="itemIds">The ids the request asked for.</param>
  /// <param name="parseItem">One item's object to its answer, or null when the object carries no id.</param>
  /// <param name="unknown">The answer for an id Universalis cannot resolve.</param>
  private static List<T> ParseReply<T>(NetworkReply reply, IReadOnlyList<uint> itemIds,
    Func<JsonElement, T?> parseItem, Func<uint, T> unknown) where T : struct
  {
    if (reply.StatusCode == (int)HttpStatusCode.NotFound && itemIds.Count == 1)
      return [unknown(itemIds[0])];

    reply.EnsureSuccess();

    using var doc = JsonDocument.Parse(reply.Body);

    var results = new List<T>(itemIds.Count);
    var root = doc.RootElement;

    if (root.TryGetProperty("items", out var items))
    {
      foreach (var prop in items.EnumerateObject())
        if (parseItem(prop.Value) is { } r)
          results.Add(r);

      if (root.TryGetProperty("unresolvedItems", out var unresolved)
          && unresolved.ValueKind == JsonValueKind.Array)
        foreach (var el in unresolved.EnumerateArray())
          if (el.TryGetUInt32(out var id))
            results.Add(unknown(id));
    }
    else if (parseItem(root) is { } single)
    {
      results.Add(single);
    }

    return results;
  }

  private static UniversalisHistoryResult? ParseHistory(JsonElement item)
  {
    if (!item.TryGetProperty("itemID", out var idEl) || !idEl.TryGetUInt32(out var id))
      return null;

    // lastUploadTime arrives in milliseconds; 0 = never uploaded.
    long? lastUpload = item.TryGetProperty("lastUploadTime", out var upEl)
      && upEl.TryGetInt64(out var uploadMs) && uploadMs > 0
      ? uploadMs / 1000 : null;

    var sales = new List<LaneSale>();
    if (item.TryGetProperty("entries", out var entries)
        && entries.ValueKind == JsonValueKind.Array)
      foreach (var entry in entries.EnumerateArray())
      {
        // History-entry timestamps are unix SECONDS (unlike lastUploadTime).
        var price = entry.TryGetProperty("pricePerUnit", out var pEl) && pEl.TryGetInt64(out var p) ? p : 0;
        var ts = entry.TryGetProperty("timestamp", out var tEl) && tEl.TryGetInt64(out var t) ? t : 0;
        var hq = entry.TryGetProperty("hq", out var hEl) && hEl.ValueKind == JsonValueKind.True;
        if (price > 0 && ts > 0)
          sales.Add(new LaneSale(price, ts, hq));
      }

    return new UniversalisHistoryResult(id, sales, lastUpload);
  }

  private static UniversalisStat? ParseItem(JsonElement item)
  {
    if (!item.TryGetProperty("itemID", out var idEl) || !idEl.TryGetUInt32(out var id))
      return null;

    var nq = item.TryGetProperty("nqSaleVelocity", out var nqEl) && nqEl.ValueKind == JsonValueKind.Number
      ? nqEl.GetDouble() : 0;
    var hq = item.TryGetProperty("hqSaleVelocity", out var hqEl) && hqEl.ValueKind == JsonValueKind.Number
      ? hqEl.GetDouble() : 0;

    // lastUploadTime arrives in milliseconds; 0 = never uploaded.
    long? lastUpload = item.TryGetProperty("lastUploadTime", out var upEl)
      && upEl.TryGetInt64(out var uploadMs) && uploadMs > 0
      ? uploadMs / 1000 : null;

    // Most recent sale by ANYONE on this world (entries=1 → at most one row).
    long? lastSale = null;
    if (item.TryGetProperty("recentHistory", out var history)
        && history.ValueKind == JsonValueKind.Array)
      foreach (var sale in history.EnumerateArray())
        if (sale.TryGetProperty("timestamp", out var tsEl) && tsEl.TryGetInt64(out var ts))
          lastSale = lastSale is long cur ? Math.Max(cur, ts) : ts;

    return new UniversalisStat(id, nq, hq, lastSale, lastUpload);
  }
}
