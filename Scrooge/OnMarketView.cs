using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>One current retainer listing row for the pure read-only On Market tab.</summary>
internal readonly record struct OnMarketViewRow(
  uint ItemId,
  bool IsHq,
  string ItemName,
  string Retainer,
  int Quantity,
  long Price,
  long FirstSeen,
  string ListedLabel,
  bool IsSlowMover,
  int? QueuePosition,
  string? QueueTag,
  string? QueueStory,
  int SlotIndex);

/// <summary>
/// Pure view-model builder and Slow Movers (7d+) filter for the Gil Dashboard's
/// read-only On Market tab. Joins current retainer listings (<c>listings</c>) with
/// newest open <c>decision_receipts</c> so manual/unreceipted listings appear,
/// <c>Listed</c> age comes from <c>listings.first_seen</c> (unaffected by reprices),
/// and <c>Rank</c> carries queue position/tag/story when an open receipt exists.
/// </summary>
internal static class OnMarketView
{
  /// <summary>Age threshold (7 days) at or above which a listing counts as a slow mover.</summary>
  internal const long SlowMoverAgeSeconds = 7 * Durations.DaySeconds;

  /// <summary>Whether a listing first seen at <paramref name="firstSeen"/> is 7+ days old at <paramref name="now"/>.</summary>
  internal static bool IsSlowMover(long firstSeen, long now)
    => now - firstSeen >= SlowMoverAgeSeconds;

  /// <summary>Builds read-only On Market rows from current listings and open decision receipts.</summary>
  internal static List<OnMarketViewRow> Build(
    IReadOnlyList<ListingRecord> listings,
    IEnumerable<ReceiptLine> openReceipts,
    long now)
  {
    var receiptsByLane = new Dictionary<(uint ItemId, bool IsHq, string Retainer), ReceiptLine>();
    foreach (var receipt in OnMarket.Standing(openReceipts))
      receiptsByLane[(receipt.ItemId, receipt.IsHq, receipt.Retainer)] = receipt;

    var rows = new List<OnMarketViewRow>(listings.Count);
    foreach (var listing in listings)
    {
      var hasReceipt = receiptsByLane.TryGetValue(
        (listing.ItemId, listing.IsHQ, listing.RetainerName), out var receipt);

      var name = !string.IsNullOrEmpty(listing.ItemName)
        ? listing.ItemName
        : hasReceipt ? receipt.ItemName : "";
      var price = listing.UnitPrice > 0
        ? listing.UnitPrice
        : hasReceipt && receipt.DecidedPrice is long dp && dp > 0 ? dp : 0L;
      var quantity = Math.Max(1, listing.Quantity);
      int? queuePos = hasReceipt ? receipt.QueuePosition : null;
      string? queueTag = hasReceipt ? OnMarket.QueueTag(receipt) : null;
      string? queueStory = hasReceipt ? OnMarket.QueueStory(receipt) : null;

      rows.Add(new OnMarketViewRow(
        listing.ItemId,
        listing.IsHQ,
        name,
        listing.RetainerName,
        quantity,
        price,
        listing.FirstSeenTimestamp,
        OnMarket.RelativeAt(listing.FirstSeenTimestamp, now),
        IsSlowMover(listing.FirstSeenTimestamp, now),
        queuePos,
        queueTag,
        queueStory,
        listing.SlotIndex));
    }

    return rows;
  }

  /// <summary>Filters rows to slow movers (7d+) when <paramref name="slowMoversOnly"/> is true.</summary>
  internal static List<OnMarketViewRow> FilterSlowMovers(
    IEnumerable<OnMarketViewRow> rows,
    bool slowMoversOnly)
    => slowMoversOnly ? rows.Where(r => r.IsSlowMover).ToList() : rows.ToList();

  /// <summary>Counts how many rows qualify as slow movers (7d+).</summary>
  internal static int CountSlowMovers(IEnumerable<OnMarketViewRow> rows)
    => rows.Count(r => r.IsSlowMover);

  /// <summary>Returns row count and total gil at ask across <paramref name="rows"/>.</summary>
  internal static (int Count, long GilAtAsk) Summarize(IEnumerable<OnMarketViewRow> rows)
  {
    int count = 0;
    long gil = 0;
    foreach (var row in rows)
    {
      count++;
      if (row.Price > 0)
        gil += row.Price * Math.Max(1, row.Quantity);
    }
    return (count, gil);
  }

  /// <summary>Display text for the Rank column.</summary>
  internal static string RankText(in OnMarketViewRow row)
  {
    if (row.QueuePosition is not int qp) return "—";
    if (qp > 0 && row.QueueTag is { Length: > 0 } tag)
      return $"{qp + 1} ({tag})";
    return $"{qp + 1}";
  }

  /// <summary>Hover tooltip for the Rank column, or null when no receipt queue story exists.</summary>
  internal static string? RankTooltip(in OnMarketViewRow row)
  {
    if (row.QueueStory is { Length: > 0 } story) return story;
    if (row.QueueTag is { Length: > 0 } tag) return tag;
    return null;
  }
}
