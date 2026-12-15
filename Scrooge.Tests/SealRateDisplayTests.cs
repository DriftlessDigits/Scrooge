using System.Collections.Generic;
using Scrooge;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Settings display rule for the GC seal-to-gil rate: editable placeholder while fewer than
/// ten stamped ventures exist, and a read-only measured readout once routing switches to the
/// live venture measurement.
/// </summary>
public class SealRateDisplayTests
{
  private static List<(long Value, int? VentureCost)> StampedVentures(int count, long value = 3_200, int cost = 2)
  {
    var rows = new List<(long, int?)>(count);
    for (var i = 0; i < count; i++) rows.Add((value, cost));
    return rows;
  }

  [Fact]
  public void NullMeasuredRate_ShowsEditableFallbackInput()
  {
    var display = SealRateDisplay.Describe(null);

    Assert.False(display.IsMeasured);
    Assert.Null(display.MeasuredText);
  }

  [Fact]
  public void MeasuredRate_ShowsReadOnlyVentureSummary()
  {
    var display = SealRateDisplay.Describe(7);

    Assert.True(display.IsMeasured);
    Assert.Equal("Measured from your ventures: ~7 gil/seal", display.MeasuredText);
  }

  [Fact]
  public void ZeroStampedVentures_UsesEditableFallback()
  {
    var rate = VentureStamp.StampedSealToGilRate([]);
    var display = SealRateDisplay.Describe(rate);

    Assert.False(display.IsMeasured);
    Assert.Null(display.MeasuredText);
  }

  [Fact]
  public void NineStampedVentures_PlusUnstampedRows_UsesEditableFallback()
  {
    var rows = StampedVentures(9);
    for (var i = 0; i < 25; i++) rows.Add((20_000, null));

    var rate = VentureStamp.StampedSealToGilRate(rows);
    var display = SealRateDisplay.Describe(rate);

    Assert.Null(rate);
    Assert.False(display.IsMeasured);
    Assert.Null(display.MeasuredText);
  }

  [Fact]
  public void TenStampedVentures_ShowsMeasuredRateReadOnly()
  {
    // 10 * 3,200 gil = 32,000 gil across 20 tokens (4,000 seals) = 8 gil/seal.
    var rate = VentureStamp.StampedSealToGilRate(StampedVentures(10, value: 3_200, cost: 2));
    var display = SealRateDisplay.Describe(rate);

    Assert.Equal(8, rate);
    Assert.True(display.IsMeasured);
    Assert.Equal("Measured from your ventures: ~8 gil/seal", display.MeasuredText);
  }
}
