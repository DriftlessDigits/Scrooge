using System.Collections.Generic;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Tests for <see cref="OnMarketView"/>: reading current retainer listings enriched with
/// open receipts, preserving <c>listings.first_seen</c> across reprices, showing
/// unreceipted/manual listings, and filtering Slow Movers (7d+).
/// </summary>
public class OnMarketFilterTests
{
  private const long Day = 86_400L;
  private const long Now = 1_800_000_000L;

  private static ListingRecord Listing(
    uint itemId, string name, string retainer, int slot, int price, int qty,
    long firstSeen, long lastUpdated, bool hq = false) => new()
    {
      ItemId = itemId,
      ItemName = name,
      RetainerName = retainer,
      SlotIndex = slot,
      UnitPrice = price,
      Quantity = qty,
      IsHQ = hq,
      FirstSeenTimestamp = firstSeen,
      LastUpdatedTimestamp = lastUpdated,
    };

  private static ReceiptLine Receipt(
    long id, uint itemId, string retainer, long createdAt, long? price, int? queuePos,
    bool hq = false, string state = "open",
    int cluster = 0, long? crashFloor = null, long? crashCeil = null,
    long? lineFloor = null, long? lineCeil = null)
    => new(id, createdAt, itemId, hq, "", retainer, 1, price, queuePos, state, null,
      cluster, crashFloor, crashCeil, lineFloor, lineCeil, null);

  [Fact]
  public void Build_UsesListingsFirstSeen_AcrossReprices_AndIncludesUnreceiptedListings()
  {
    var listings = new List<ListingRecord>
    {
      // Listed 10 days ago, repriced 1 hour ago -> FirstSeen MUST stay 10d ago!
      Listing(100, "Darksteel Ore", "Kif", slot: 0, price: 1_500, qty: 12,
        firstSeen: Now - 10 * Day, lastUpdated: Now - 3600, hq: true),
      // Manual/unreceipted listing listed 8 days ago -> MUST still appear!
      Listing(200, "Handmade Relic", "Kif", slot: 1, price: 50_000, qty: 1,
        firstSeen: Now - 8 * Day, lastUpdated: Now - 8 * Day),
      // Fresh listing 2 days ago (not a slow mover)
      Listing(300, "Ceiba Lumber", "Zapp", slot: 0, price: 2_000, qty: 5,
        firstSeen: Now - 2 * Day, lastUpdated: Now - 2 * Day),
    };

    var receipts = new List<ReceiptLine>
    {
      // Older open receipt (superseded by id 2)
      Receipt(1, 100, "Kif", Now - 10 * Day, 1_800, queuePos: 0, hq: true),
      // Newer open receipt from 1h ago reprice with low-ball queue info
      Receipt(2, 100, "Kif", Now - 3600, 1_500, queuePos: 3, hq: true,
        cluster: 5, crashFloor: 900, crashCeil: 1_100, lineFloor: 1_501, lineCeil: 1_650),
      // Receipt for Ceiba Lumber at front of queue
      Receipt(3, 300, "Zapp", Now - 2 * Day, 2_000, queuePos: 0,
        cluster: 8, lineFloor: 2_001, lineCeil: 2_200),
    };

    var rows = OnMarketView.Build(listings, receipts, Now);

    Assert.Equal(3, rows.Count);

    // Repriced item keeps 10d FirstSeen (NOT 1h from receipt CreatedAt) and gets newest receipt rank
    var repriced = Assert.Single(rows, r => r.ItemId == 100);
    Assert.Equal(Now - 10 * Day, repriced.FirstSeen);
    Assert.Equal("10d ago", repriced.ListedLabel);
    Assert.True(repriced.IsSlowMover);
    Assert.Equal(1_500, repriced.Price);
    Assert.Equal(3, repriced.QueuePosition);
    Assert.Equal("behind 3 low balls", repriced.QueueTag);
    Assert.Equal("Skipped 3 low balls (900-1,100) · Undercut 5 sellers (1,501-1,650)", repriced.QueueStory);
    Assert.Equal("4 (behind 3 low balls)", OnMarketView.RankText(repriced));
    Assert.Equal(repriced.QueueStory, OnMarketView.RankTooltip(repriced));

    // Unreceipted/manual listing still appears cleanly with null rank
    var manual = Assert.Single(rows, r => r.ItemId == 200);
    Assert.True(manual.IsSlowMover);
    Assert.Equal("8d ago", manual.ListedLabel);
    Assert.Null(manual.QueuePosition);
    Assert.Null(manual.QueueTag);
    Assert.Null(manual.QueueStory);
    Assert.Equal("—", OnMarketView.RankText(manual));
    Assert.Null(OnMarketView.RankTooltip(manual));

    // Fresh item is not a slow mover
    var fresh = Assert.Single(rows, r => r.ItemId == 300);
    Assert.False(fresh.IsSlowMover);
    Assert.Equal("1", OnMarketView.RankText(fresh));
  }

  [Fact]
  public void FilterSlowMovers_FiltersAtExactSevenDayBoundary_IncludingRepricedListings()
  {
    var listings = new List<ListingRecord>
    {
      // 6d 23h 59m 59s -> NOT slow mover
      Listing(1, "Just Under", "Kif", 0, 100, 1, firstSeen: Now - 7 * Day + 1, lastUpdated: Now - 7 * Day + 1),
      // Exactly 7d -> IS slow mover
      Listing(2, "Exact Seven", "Kif", 1, 200, 2, firstSeen: Now - 7 * Day, lastUpdated: Now - 7 * Day),
      // 14d old, repriced 10m ago -> STILL slow mover because first_seen is 14d ago
      Listing(3, "Repriced Old", "Kif", 2, 300, 3, firstSeen: Now - 14 * Day, lastUpdated: Now - 600),
    };
    var receipts = new List<ReceiptLine>
    {
      Receipt(10, 3, "Kif", Now - 600, 300, queuePos: 0),
    };

    var all = OnMarketView.Build(listings, receipts, Now);
    var slow = OnMarketView.FilterSlowMovers(all, slowMoversOnly: true);
    var unfiltered = OnMarketView.FilterSlowMovers(all, slowMoversOnly: false);

    Assert.Equal(3, unfiltered.Count);
    Assert.Equal(2, OnMarketView.CountSlowMovers(all));
    Assert.Equal(new uint[] { 2, 3 }, new[] { slow[0].ItemId, slow[1].ItemId });
    Assert.Equal((3, 100L + 400L + 900L), OnMarketView.Summarize(all));
    Assert.Equal((2, 400L + 900L), OnMarketView.Summarize(slow));
  }
}
