using System;
using System.Collections.Generic;
using Xunit;

namespace Scrooge.Tests;

public sealed class CountingHouseTests
{
  [Theory]
  [InlineData(0, "0")]
  [InlineData(950, "950")]
  [InlineData(1_000, "1k")]
  [InlineData(12_600, "12.6k")]
  [InlineData(842_000, "842k")]
  [InlineData(1_250_000, "1.3M")]
  [InlineData(275_400_000, "275.4M")]
  [InlineData(-42_500, "-42.5k")]
  [InlineData(1_500_000_000, "1.50B")]
  public void CompactGil_FormatsScaleReadable(long amount, string expected)
    => Assert.Equal(expected, CountingHouse.CompactGil(amount));

  [Theory]
  [InlineData(0, "+0")]
  [InlineData(25_000, "+25k")]
  [InlineData(-25_000, "-25k")]
  public void SignedCompactGil_PrefixesExplicitSign(long amount, string expected)
    => Assert.Equal(expected, CountingHouse.SignedCompactGil(amount));

  [Fact]
  public void BuildPareto_BucketsTiersAndSharesIgnoringNonPositive()
  {
    var tiers = CountingHouse.BuildPareto([120_000, 50_000, 25_000, 5_000, 999, 0, -500]);

    Assert.Equal(4, tiers.Count);
    Assert.Equal("50k+", tiers[0].Label);
    Assert.Equal(2, tiers[0].Count);
    Assert.Equal(170_000, tiers[0].TotalGil);

    Assert.Equal("10k-50k", tiers[1].Label);
    Assert.Equal(1, tiers[1].Count);
    Assert.Equal(25_000, tiers[1].TotalGil);

    Assert.Equal("1k-10k", tiers[2].Label);
    Assert.Equal(1, tiers[2].Count);
    Assert.Equal(5_000, tiers[2].TotalGil);

    Assert.Equal("<1k", tiers[3].Label);
    Assert.Equal(1, tiers[3].Count);
    Assert.Equal(999, tiers[3].TotalGil);

    var shareSum = tiers[0].ShareFraction + tiers[1].ShareFraction + tiers[2].ShareFraction + tiers[3].ShareFraction;
    Assert.InRange(shareSum, 0.999f, 1.001f);
  }

  [Fact]
  public void BuildPareto_EmptyReturnsZeroShares()
  {
    var tiers = CountingHouse.BuildPareto([]);
    Assert.Equal(4, tiers.Count);
    Assert.All(tiers, t =>
    {
      Assert.Equal(0, t.Count);
      Assert.Equal(0, t.TotalGil);
      Assert.Equal(0f, t.ShareFraction);
    });
  }

  [Fact]
  public void SummarizeShelfAges_AndFilterShelf_MatchAtDayBoundaries()
  {
    const long now = 2_000_000;
    var rows = new List<OnMarketViewRow>
    {
      Row("FreshItem", "Alice", price: 1000, qty: 2, firstSeen: now - 3600),
      Row("MidItem", "Bob", price: 5000, qty: 1, firstSeen: now - 3 * CountingHouse.OneDaySeconds),
      Row("AgingItem", "Alice", price: 10000, qty: 1, firstSeen: now - CountingHouse.SevenDaysSeconds),
      Row("StaleItem", "Bob", price: 20000, qty: 3, firstSeen: now - CountingHouse.FourteenDaysSeconds),
      Row("ZeroClock", "Alice", price: 500, qty: 1, firstSeen: 0),
    };

    var buckets = CountingHouse.SummarizeShelfAges(rows, now);
    Assert.Equal(5, buckets.Count);
    Assert.Equal((5, 2000 + 5000 + 10000 + 60000 + 500), (buckets[0].SlotCount, buckets[0].AskGil));
    Assert.Equal((2, 2500), (buckets[1].SlotCount, buckets[1].AskGil)); // Fresh <1d incl. non-positive guard
    Assert.Equal((1, 5000), (buckets[2].SlotCount, buckets[2].AskGil)); // 1-7d
    Assert.Equal((1, 10000), (buckets[3].SlotCount, buckets[3].AskGil)); // 7-14d
    Assert.Equal((1, 60000), (buckets[4].SlotCount, buckets[4].AskGil)); // 14d+

    var aliceAging = CountingHouse.FilterShelf(rows, "alice", ShelfAgeFilter.Days7To14, now);
    var item = Assert.Single(aliceAging);
    Assert.Equal("AgingItem", item.ItemName);

    var allStale = CountingHouse.FilterShelf(rows, null, ShelfAgeFilter.Stale14Plus, now);
    var stale = Assert.Single(allStale);
    Assert.Equal("StaleItem", stale.ItemName);
  }

  [Fact]
  public void BuildFleet_JoinsBanksSalesAndShelfWithFlagsAndOrder()
  {
    const long now = 2_000_000;
    var banks = new Dictionary<string, long>
    {
      ["RetainerA"] = 35_000_000,
      ["BankerOnly"] = 10_000_000,
    };
    var sales = new List<RetainerSummary>
    {
      new() { RetainerName = "retainerA", SaleCount = 14, TotalGil = 4_200_000 },
      new() { RetainerName = "SalesOnly", SaleCount = 3, TotalGil = 900_000 },
    };
    var shelf = new List<OnMarketViewRow>();
    for (int i = 0; i < 16; i++)
      shelf.Add(Row($"Fresh{i}", "RetainerA", price: 10_000, qty: 1, firstSeen: now - 1000));
    shelf.Add(Row("Aging1", "RetainerA", price: 50_000, qty: 2, firstSeen: now - 8 * CountingHouse.OneDaySeconds));
    shelf.Add(Row("Stale1", "RetainerA", price: 100_000, qty: 1, firstSeen: now - 15 * CountingHouse.OneDaySeconds));

    var fleet = CountingHouse.BuildFleet(banks, sales, shelf, bankGoal: 30_000_000, now, slotCap: 20);
    Assert.Equal(3, fleet.Count);

    var retainerA = fleet[0];
    Assert.Equal("RetainerA", retainerA.Retainer);
    Assert.Equal(35_000_000, retainerA.BankGil);
    Assert.Equal(4_200_000, retainerA.Sales30dGil);
    Assert.Equal(14, retainerA.Sales30dCount);
    Assert.Equal(18, retainerA.TotalSlots);
    Assert.Equal(16, retainerA.FreshSlots);
    Assert.Equal(1, retainerA.Aging7To14Slots);
    Assert.Equal(1, retainerA.Stale14PlusSlots);
    Assert.Equal(160_000 + 100_000 + 100_000, retainerA.AskValue);
    Assert.True(retainerA.OverBankGoal);
    Assert.True(retainerA.NearFull);

    Assert.Equal("BankerOnly", fleet[1].Retainer);
    Assert.False(fleet[1].OverBankGoal);
    Assert.False(fleet[1].NearFull);

    Assert.Equal("SalesOnly", fleet[2].Retainer);
    Assert.Equal(900_000, fleet[2].Sales30dGil);
  }

  [Fact]
  public void BuildDayOfWeek_FindsPeakAndThuToSatShare()
  {
    var summary = CountingHouse.BuildDayOfWeek(
    [
      (0, 100_000),  // Sun
      (4, 200_000),  // Thu
      (5, 500_000),  // Fri (peak)
      (6, 200_000),  // Sat
      (-1, 999_999), // ignored out-of-range
      (2, -50_000),  // ignored non-positive
    ]);

    Assert.Equal(5, summary.PeakDayIndex);
    Assert.Equal(1_000_000, summary.TotalGil);
    Assert.Equal(0.9f, summary.ThuToSatShare, 3);
  }

  [Theory]
  [InlineData(250_000_000, 300_000_000, 30_000_000, 30, 50)]
  [InlineData(299_500_000, 300_000_000, 30_000_000, 30, 1)]
  [InlineData(300_000_000, 300_000_000, 30_000_000, 30, null)]
  [InlineData(310_000_000, 300_000_000, 30_000_000, 30, null)]
  [InlineData(200_000_000, 0, 30_000_000, 30, null)]
  [InlineData(200_000_000, 300_000_000, 0, 30, null)]
  [InlineData(200_000_000, 300_000_000, -5_000_000, 30, null)]
  [InlineData(200_000_000, 300_000_000, 30_000_000, 0, null)]
  public void ComputeGoalPaceDays_HandlesPositiveAndNullGuards(
    long current, long goal, long net, int days, int? expected)
    => Assert.Equal(expected, CountingHouse.ComputeGoalPaceDays(current, goal, net, days));

  [Fact]
  public void ComputeTieOut_ReportsExactDeltaAndMissingSnapshot()
  {
    var withSnap = CountingHouse.ComputeTieOut(12_000_000, 12_350_000);
    Assert.True(withSnap.HasSnapshotDelta);
    Assert.Equal(350_000, withSnap.Gap);

    var noSnap = CountingHouse.ComputeTieOut(12_000_000, null);
    Assert.False(noSnap.HasSnapshotDelta);
    Assert.Equal(0, noSnap.Gap);
  }

  [Theory]
  [InlineData(2157, 771, "30d", "2,157 ventures · 771 desynths")]
  [InlineData(2157, 771, "30D", "2,157 ventures · 771 desynths")]
  [InlineData(1234567, 8901, "30d", "1,234,567 ventures · 8,901 desynths")]
  [InlineData(2157, 180, "7d", "2,157 ventures (30d) · 180 desynths")]
  [InlineData(2157, 1420, "90d", "2,157 ventures (30d) · 1,420 desynths")]
  [InlineData(0, 0, "All", "0 ventures (30d) · 0 desynths")]
  public void FormatVentureDesynthSubtitle_FormatsCommasAndOnlyShowsVentureWindowOutside30d(
    int ventures, int desynthItems, string rangeLabel, string expected)
    => Assert.Equal(expected, CountingHouse.FormatVentureDesynthSubtitle(ventures, desynthItems, rangeLabel));

  [Theory]
  [InlineData(1.7, 70, "Spending ~10 tokens/day; stock +1.7/day after purchases.")]
  [InlineData(0.0, 21, "Spending ~3 tokens/day; stock +0.0/day after purchases.")]
  [InlineData(-2.3, 49, "Spending ~7 tokens/day; stock -2.3/day after purchases.")]
  [InlineData(4.2, null, "Stock +4.2 tokens/day (weekly spend unmeasured).")]
  [InlineData(-1.5, null, "Stock -1.5 tokens/day (weekly spend unmeasured).")]
  [InlineData(0.0, null, "Stock +0.0 tokens/day (weekly spend unmeasured).")]
  public void FormatTokenDrift_FormatsMeasuredAndUnmeasuredDrift(
    double drift, int? weeklyBurn, string expected)
    => Assert.Equal(expected, CountingHouse.FormatTokenDrift(drift, weeklyBurn));

  private static OnMarketViewRow Row(string name, string retainer, long price, int qty, long firstSeen)
    => new(
      ItemId: 1,
      IsHq: false,
      ItemName: name,
      Retainer: retainer,
      Quantity: qty,
      Price: price,
      FirstSeen: firstSeen,
      ListedLabel: "1d ago",
      IsSlowMover: false,
      QueuePosition: null,
      QueueTag: null,
      QueueStory: null,
      SlotIndex: 0);
}
