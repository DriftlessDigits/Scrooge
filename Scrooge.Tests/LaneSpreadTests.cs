using Scrooge;
using Xunit;

namespace Scrooge.Tests;

/// <summary>Pure BandSpread math and the scattered-lane boundary in LanePricing.</summary>
public class LaneSpreadTests
{
  private const double TightLow = 900, TightHigh = 1_100, TightMedian = 1_000;
  private const double WideLow = 500, WideHigh = 1_500, WideMedian = 1_000;

  [Fact]
  public void BandSpread_IsTheBandOverItsOwnMiddle()
  {
    Assert.Equal(0.2, LanePricing.BandSpread(TightLow, TightHigh, TightMedian), 6);
    Assert.Equal(1.0, LanePricing.BandSpread(WideLow, WideHigh, WideMedian), 6);
  }

  [Fact]
  public void BandSpread_WithNoBand_IsZero()
  {
    Assert.Equal(0.0, LanePricing.BandSpread(null, null, null));
    Assert.Equal(0.0, LanePricing.BandSpread(TightLow, TightHigh, 0));
    Assert.Equal(0.0, LanePricing.BandSpread(TightHigh, TightLow, TightMedian));
  }

  [Fact]
  public void TheCaseCaveatFiresOnTheBoardNowBoundary()
  {
    var wide = LanePricing.BandSpread(WideLow, WideHigh, WideMedian);
    Assert.True(wide > LanePricing.ScatteredBandPct);
    Assert.False(LanePricing.BandSpread(TightLow, TightHigh, TightMedian) > LanePricing.ScatteredBandPct);
  }
}
