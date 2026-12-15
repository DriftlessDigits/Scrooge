using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE GOING RATE IS A WEIGHTED MEDIAN ONLY (Board Pricing ruling 3, 2026-10-18).
/// The item's last twenty same-quality sales vote, weighted by age and nothing
/// else; the band is the middle half of the same pile; the pace is read off the
/// same twenty. The slide and cliff detectors that used to pick a shorter
/// "current era" out of the window (RegimeSegment, 07-25 to 10-18) are gone -
/// they cut the Folded Futon's electorate to three 1-gil hand-offs and called
/// that the going rate, and graded against the board they lost.
/// </summary>
public class GoingRateWindowTests
{
  [Fact]
  public void TheWindow_IsTheNewestTwentySameQualitySales_NewestFirst()
  {
    // Twenty-five NQ sales a day apart, oldest first in the list, with an HQ
    // sale between every one of them. The window is the twenty newest NQ.
    var sales = new List<LaneSale>();
    for (var i = 25; i >= 1; i--)
    {
      sales.Add(new LaneSale(1_000 + i, L.DaysAgo(i), false));
      sales.Add(new LaneSale(9_000 + i, L.DaysAgo(i + 0.5), true));
    }

    var window = LanePricing.Window(sales, isHq: false);

    Assert.Equal(LanePricing.WindowSales, window.Count);
    Assert.Equal(20, window.Count);
    Assert.All(window, s => Assert.False(s.IsHq));
    Assert.Equal(1_001, window[0].UnitPrice);  // yesterday's sale leads
    Assert.Equal(1_020, window[^1].UnitPrice); // the 21st-25th oldest fell out
  }

  [Fact]
  public void TwentySalesWithThreeAtOneGil_TheMedianAndBandAreUnmoved()
  {
    // THE FUTON (receipt 18802): seventeen clears at 889 and three 1-gil
    // hand-offs, the hand-offs newest. The old cliff test read the three as a
    // fresh era and reported "Sells at 1, 3 sales". Three light votes among
    // twenty move nothing: the going rate is 889 and the band is 889-889.
    var sales = new List<LaneSale>();
    for (var i = 0; i < 3; i++)
      sales.Add(new LaneSale(1, L.DaysAgo(1 + i), false));
    for (var i = 0; i < 17; i++)
      sales.Add(new LaneSale(889, L.DaysAgo(5 + i), false));

    var lane = LanePricing.BuildLane(LanePricing.Window(sales, false), false, L.Cfg(), L.Now)!;

    Assert.Equal(20, lane.SampleCount);
    Assert.Equal(889, lane.Median);
    Assert.Equal(889, lane.BandLow);
    Assert.Equal(889, lane.BandHigh);
  }

  [Fact]
  public void ThreeLowballsAmongTwenty_TheBandsFloorStaysInTheHonestPile()
  {
    // The same shape on a pile that disagrees with itself: seventeen clears
    // spread 800-960, three at 1 gil. The band's low edge is a price the pile
    // actually clears at, never the hand-off price.
    var sales = new List<LaneSale>();
    for (var i = 0; i < 3; i++)
      sales.Add(new LaneSale(1, L.DaysAgo(1 + i), false));
    for (var i = 0; i < 17; i++)
      sales.Add(new LaneSale(800 + i * 10, L.DaysAgo(5 + i), false));

    var lane = LanePricing.BuildLane(LanePricing.Window(sales, false), false, L.Cfg(), L.Now)!;

    Assert.True(lane.BandLow >= 800, $"band floor {lane.BandLow} fell out of the honest pile");
    Assert.True(lane.Median >= 800, $"median {lane.Median} fell out of the honest pile");
  }

  [Fact]
  public void Velocity_ReadsTheWindowsOwnSpan()
  {
    // Fourteen sales, newest a day ago, oldest twenty-two days ago: fourteen
    // clears across a twenty-one day span. The old segment read seven of these
    // as a fresh era and reported 7/6 per day; the window reads all of them.
    long[] prices = [439, 223, 380, 256, 411, 298, 344, 900, 925, 950, 975, 1000, 910, 930];
    double[] ages = [1, 2, 3, 4, 5, 6, 7, 10, 12, 14, 16, 18, 20, 22];
    var sales = prices.Select((p, i) => new LaneSale(p, L.DaysAgo(ages[i]), false)).ToList();

    var window = LanePricing.Window(sales, isHq: false);

    Assert.Equal(14 / 21.0, LanePricing.VelocityPerDay(window)!.Value, 3);
  }

  [Fact]
  public void Velocity_OnlyTheWindowsSalesStretchTheSpan()
  {
    // Twenty sales a day apart (days 1-20) and five more a season back. The
    // five are outside the window, so they neither count nor stretch the span:
    // twenty sales over nineteen days.
    var sales = new List<LaneSale>();
    for (var i = 1; i <= 20; i++)
      sales.Add(new LaneSale(500, L.DaysAgo(i), false));
    for (var i = 0; i < 5; i++)
      sales.Add(new LaneSale(500, L.DaysAgo(100 + i), false));

    var window = LanePricing.Window(sales, false);

    Assert.Equal(20 / 19.0, LanePricing.VelocityPerDay(window)!.Value, 3);
  }

  [Fact]
  public void Velocity_SameMinuteRoundDoesNotReportAnInfiniteRate()
  {
    // A bulk sweeper fills four listings in one second; the half-day floor keeps
    // the burst from claiming a rate no market can sustain.
    var burst = new List<LaneSale>
    {
      new(400, L.Now - 10, false),
      new(410, L.Now - 20, false),
      new(405, L.Now - 30, false),
      new(415, L.Now - 40, false),
    };

    Assert.Equal(8.0, LanePricing.VelocityPerDay(burst)!.Value, 3);
  }

  [Fact]
  public void Velocity_IsNullWithoutAWindow()
  {
    Assert.Null(LanePricing.VelocityPerDay([]));
  }

  [Fact]
  public void TheSpine_PricesOffTheWholeWindow_NoEraIsCutOutOfIt()
  {
    // Blue Zircon through the spine: seven fresh clears at 223-439 behind
    // thirteen older at 900-1,000. The cliff test used to demote the thirteen
    // and price the empty board at 439; ruling 3 says all twenty vote. The
    // fresh dump is seven votes of twenty and the going rate stays in the
    // older pile. A real collapse shows through as the old sales fade (the
    // half-life), and while there is a board the board decides anyway.
    var sales = new List<LaneSale>();
    long[] fresh = [439, 223, 380, 256, 411, 298, 344];
    for (var i = 0; i < fresh.Length; i++)
      sales.Add(new LaneSale(fresh[i], L.DaysAgo(1 + i), false));
    for (var i = 0; i < 13; i++)
      sales.Add(new LaneSale(900 + (i % 5) * 25, L.DaysAgo(10 + i), false));

    var answer = LaneEvaluation.Evaluate(sales, new List<LaneListing>(), false, false,
      L.Cfg(), L.Now, null, null, null);

    Assert.Equal(20, answer.Window.Count);
    Assert.Equal(20, answer.Lane!.SampleCount);
    Assert.True(answer.Lane.Median > 439, $"the going rate ({answer.Lane.Median}) followed the seven-sale dump");
    Assert.Equal(LaneOutcome.EmptyBoard, answer.Decision.Outcome);
    Assert.Equal((long)Math.Round(answer.Lane.BandHigh), answer.Decision.Anchor);
    Assert.Equal(20 / 21.0, answer.Velocity!.Value, 3); // twenty sales, days 1..22
  }
}
