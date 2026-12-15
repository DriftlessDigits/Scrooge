#if DEBUG
using System;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// THE BOARD FEED, replayed: a recorded board record handed to the feed
/// exactly as the live adapter hands it the packet's record - the sell window, the search
/// window, an offerings page, a sale history - so the feed's own logic (the dedup, the first
/// pass's answer and its roll, the proxy fill through the Viewer) runs again on what the
/// Round received. The feed is fed, never asked, so nothing here can stop the replay.
/// Debug-only.
/// </summary>
internal static class ReplayBoard
{
  /// <summary>
  /// Feeds <paramref name="record"/> (door <c>board</c>) to <paramref name="feed"/>. Answers the
  /// sale history it fed, for the caller to bank as the live adapter does; null for the others.
  /// </summary>
  internal static SaleHistory? Feed(BoardFeed feed, CapsuleRecord record)
  {
    if (record.Door != BoardFeed.Door)
      throw new ArgumentException($"record {record.Seq} is door {record.Door}, not {BoardFeed.Door}", nameof(record));
    switch (record.Kind)
    {
      case BoardFeed.SellWindowOpenedKind:
      {
        var itemId = record.Payload.TryGetProperty("itemId", out var p)
          && p.ValueKind == System.Text.Json.JsonValueKind.Number
            ? p.GetUInt32()
            : 0u;
        feed.SellWindowOpened(record.Payload.GetProperty("itemIsHq").GetBoolean(), itemId);
        return null;
      }
      case BoardFeed.SearchWindowOpenedKind:
        feed.SearchWindowOpened();
        return null;
      case BoardFeed.OfferingsKind:
        feed.ReceiveOfferings(ReplaySession.Payload<OfferingsBatch>(record));
        return null;
      case BoardFeed.HistoryKind:
        var history = ReplaySession.Payload<SaleHistory>(record);
        feed.ReceiveHistory(history);
        return history;
      default:
        throw new ArgumentException($"record {record.Seq}: no board kind '{record.Kind}' (this code feeds four)", nameof(record));
    }
  }
}
#endif
