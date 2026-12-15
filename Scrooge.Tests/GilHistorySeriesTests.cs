using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Tests for <see cref="GilHistorySeries"/>: time-range slicing (7d/30d/90d/All)
/// with retainer carry-forward preserved across <c>zone_change</c> (<c>null</c>)
/// rows straddling window cutoffs, plus pure chart scaling, tick generation,
/// daily cashflow series construction, and nearest-index lookup.
/// </summary>
public class GilHistorySeriesTests
{
  private const long Day = 86_400L;
  private const long Now = 1_800_000_000L;

  [Fact]
  public void Build_120DaySnapshotsWithZoneChangeNulls_SlicesWindowsAndCarriesRetainers()
  {
    // Build 120 days of snapshots (day -120 .. day 0):
    // Even days have measured retainer snapshots; odd days are zone_change (null retainer).
    // Crucially: day -7 has a zone_change (null) right on the 7d cutoff, day -8 has a
    // measured retainer snapshot BEFORE the 7d cutoff, and the first 7d measured retainer
    // snapshot isn't until day -6. Similarly around 30d and 90d cutoffs.
    var rows = new List<(long Timestamp, long PlayerGil, long? RetainerGil)>();
    for (int daysAgo = 120; daysAgo >= 0; daysAgo--)
    {
      long ts = Now - daysAgo * Day;
      long playerGil = 1_000_000L + (120 - daysAgo) * 10_000L;
      long? retainerGil = daysAgo % 2 == 0
        ? 50_000_000L + (120 - daysAgo) * 100_000L
        : null;
      rows.Add((ts, playerGil, retainerGil));
    }

    // Add an extra zone_change row inside the 7d window BEFORE day -6 (at 6d + 12h ago)
    // to verify two consecutive carried rows at the window's leading edge carry from day -8.
    rows.Add((Now - 6 * Day - 43_200L, 2_135_000L, null));
    rows = rows.OrderBy(r => r.Timestamp).ToList();

    // Expected retainer balance at day -8 (daysAgo = 8 -> 120 - 8 = 112 -> 50M + 11.2M = 61,200,000)
    const long day8Retainer = 61_200_000L;

    // 7d window (since = Now - 7d): daysAgo 7, 6.5, 6, 5, 4, 3, 2, 1, 0 -> 9 points
    // Measured even daysAgo: 6, 4, 2, 0 (4 points). Carried odd/extra: 7, 6.5, 5, 3, 1 (5 points).
    var sevenDay = GilHistorySeries.Build(rows, Now - 7 * Day);
    Assert.Equal(9, sevenDay.Points.Count);
    Assert.Equal(Now - 7 * Day, sevenDay.Points[0].Timestamp);
    Assert.Equal(Now, sevenDay.Points[^1].Timestamp);
    Assert.Equal(5, sevenDay.CarriedCount);
    // Leading straddling zone_change rows at day -7 and day -6.5 MUST carry day -8's retainer balance!
    Assert.True(sevenDay.Points[0].Carried);
    Assert.Equal(day8Retainer, sevenDay.Points[0].RetainerGil);
    Assert.Equal(sevenDay.Points[0].PlayerGil + day8Retainer, sevenDay.Points[0].TotalGil);
    Assert.True(sevenDay.Points[1].Carried);
    Assert.Equal(day8Retainer, sevenDay.Points[1].RetainerGil);
    // Day -6 is measured
    Assert.False(sevenDay.Points[2].Carried);
    Assert.Equal(50_000_000L + (120 - 6) * 100_000L, sevenDay.Points[2].RetainerGil);

    // 30d window (since = Now - 30d): daysAgo 30..0 (31 daily rows) + 1 extra at 6.5d = 32 points.
    // Measured even daysAgo in 30..0: 16 rows (30,28,...,0). Carried: 15 odd + 1 extra = 16.
    var thirtyDay = GilHistorySeries.Build(rows, Now - 30 * Day);
    Assert.Equal(32, thirtyDay.Points.Count);
    Assert.Equal(Now - 30 * Day, thirtyDay.Points[0].Timestamp);
    Assert.Equal(16, thirtyDay.CarriedCount);

    // 90d window (since = Now - 90d): daysAgo 90..0 (91 daily rows) + 1 extra = 92 points.
    // Measured even daysAgo in 90..0: 46 rows. Carried: 45 odd + 1 extra = 46.
    var ninetyDay = GilHistorySeries.Build(rows, Now - 90 * Day);
    Assert.Equal(92, ninetyDay.Points.Count);
    Assert.Equal(Now - 90 * Day, ninetyDay.Points[0].Timestamp);
    Assert.Equal(46, ninetyDay.CarriedCount);

    // All (since = null): 121 daily rows + 1 extra = 122 points.
    // Measured even daysAgo in 120..0: 61 rows. Carried: 60 odd + 1 extra = 61.
    var all = GilHistorySeries.Build(rows, since: null);
    Assert.Equal(122, all.Points.Count);
    Assert.Equal(Now - 120 * Day, all.Points[0].Timestamp);
    Assert.Equal(Now, all.Points[^1].Timestamp);
    Assert.Equal(61, all.CarriedCount);
  }

  [Fact]
  public void Build_SkipsZoneChangeRowsBeforeFirstRetainerSnapshot()
  {
    var rows = new List<(long Timestamp, long PlayerGil, long? RetainerGil)>
    {
      (Now - 10 * Day, 100_000L, null),
      (Now - 8 * Day, 200_000L, null),
      (Now - 5 * Day, 300_000L, 4_000_000L),
      (Now - 2 * Day, 350_000L, null),
    };

    var result = GilHistorySeries.Build(rows, since: null);

    Assert.Equal(2, result.Points.Count);
    Assert.Equal(Now - 5 * Day, result.Points[0].Timestamp);
    Assert.False(result.Points[0].Carried);
    Assert.Equal(4_300_000L, result.Points[0].TotalGil);
    Assert.Equal(Now - 2 * Day, result.Points[1].Timestamp);
    Assert.True(result.Points[1].Carried);
    Assert.Equal(4_350_000L, result.Points[1].TotalGil);
    Assert.Equal(1, result.CarriedCount);
  }

  [Fact]
  public void Build_AllNullRetainerRows_ReturnsEmpty()
  {
    var rows = new List<(long Timestamp, long PlayerGil, long? RetainerGil)>
    {
      (Now - 3 * Day, 100_000L, null),
      (Now - 1 * Day, 120_000L, null),
    };

    var result = GilHistorySeries.Build(rows, since: null);

    Assert.Empty(result.Points);
    Assert.Equal(0, result.CarriedCount);
  }

  [Fact]
  public void BuildScaled_EmptyAndSingleAndUniform_BehavesDeterministically()
  {
    var (scaledEmpty, fmtEmpty) = GilHistorySeries.BuildScaled([]);
    Assert.Empty(scaledEmpty);
    Assert.Equal("%.0f", fmtEmpty);

    var (scaledSingle, fmtSingle) = GilHistorySeries.BuildScaled([10_000]);
    Assert.Equal([10.0], scaledSingle);
    Assert.Equal("%.1fk", fmtSingle);

    var (scaledUniform, fmtUniform) = GilHistorySeries.BuildScaled([5_000_000, 5_000_000]);
    Assert.Equal([5.0, 5.0], scaledUniform);
    Assert.Equal("%.1fM", fmtUniform);
  }

  [Theory]
  [InlineData(new long[] { 500, 800 }, 1.0, "%.0f")]
  [InlineData(new long[] { 500, 502 }, 1.0, "%.1f")]
  [InlineData(new long[] { 10_000, 20_000 }, 1_000.0, "%.0fk")]
  [InlineData(new long[] { 10_000, 12_000 }, 1_000.0, "%.1fk")]
  [InlineData(new long[] { 10_000_000, 20_000_000 }, 1_000_000.0, "%.0fM")]
  [InlineData(new long[] { 10_000_000, 12_000_000 }, 1_000_000.0, "%.1fM")]
  [InlineData(new long[] { 1_000_000_000, 8_000_000_000 }, 1_000_000_000.0, "%.1fB")]
  [InlineData(new long[] { 1_000_000_000, 2_000_000_000 }, 1_000_000_000.0, "%.2fB")]
  public void BuildScaled_ScalesValuesAndPicksDecimalsFromScaledRange(
    long[] raw, double expectedFactor, string expectedFormat)
  {
    var (scaled, format) = GilHistorySeries.BuildScaled(raw);

    Assert.Equal(expectedFormat, format);
    Assert.Equal(raw.Length, scaled.Length);
    for (int i = 0; i < raw.Length; i++)
      Assert.Equal(raw[i] / expectedFactor, scaled[i], 6);
  }

  [Theory]
  [InlineData(new double[] { }, 10.0, -1)]
  [InlineData(new double[] { 42.0 }, 10.0, 0)]
  [InlineData(new double[] { 10.0, 20.0, 30.0 }, 5.0, 0)]
  [InlineData(new double[] { 10.0, 20.0, 30.0 }, 35.0, 2)]
  [InlineData(new double[] { 10.0, 20.0, 30.0 }, 20.0, 1)]
  [InlineData(new double[] { 10.0, 20.0, 30.0 }, 14.0, 0)]
  [InlineData(new double[] { 10.0, 20.0, 30.0 }, 16.0, 1)]
  [InlineData(new double[] { 10.0, 20.0, 30.0 }, 15.0, 1)]
  public void FindNearestIndex_BinarySearchesClosestPoint(double[] xs, double target, int expectedIndex)
    => Assert.Equal(expectedIndex, GilHistorySeries.FindNearestIndex(xs, target));

  [Fact]
  public void BuildHistoryXAxisTicks_EmptyTooFewOrTickCountOne_ReturnsEmpty()
  {
    var empty = GilHistorySeries.BuildHistoryXAxisTicks(
      [], TimeZoneInfo.Utc, CultureInfo.InvariantCulture);
    Assert.Empty(empty.Positions);
    Assert.Empty(empty.Labels);

    var single = GilHistorySeries.BuildHistoryXAxisTicks(
      [1_800_000_000.0], TimeZoneInfo.Utc, CultureInfo.InvariantCulture);
    Assert.Empty(single.Positions);
    Assert.Empty(single.Labels);

    var oneTick = GilHistorySeries.BuildHistoryXAxisTicks(
      [1_800_000_000.0, 1_800_086_400.0], TimeZoneInfo.Utc, CultureInfo.InvariantCulture, tickCount: 1);
    Assert.Empty(oneTick.Positions);
    Assert.Empty(oneTick.Labels);
  }

  [Fact]
  public void BuildHistoryXAxisTicks_EqualEndpoints_ReturnsStableTimestampTicks()
  {
    var ts = (double)new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    var (positions, labels) = GilHistorySeries.BuildHistoryXAxisTicks(
      [ts, ts], TimeZoneInfo.Utc, CultureInfo.InvariantCulture, tickCount: 3);

    Assert.Equal([ts, ts, ts], positions);
    Assert.Equal(["3/1 12:00", "3/1 12:00", "3/1 12:00"], labels);
  }

  [Fact]
  public void BuildHistoryXAxisTicks_LongSpan_FormatsDateOnlyWithFourPercentInset()
  {
    var start = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    var end = new DateTimeOffset(2026, 3, 11, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    double[] xs = [start, end];

    var (positions, labels) = GilHistorySeries.BuildHistoryXAxisTicks(
      xs, TimeZoneInfo.Utc, CultureInfo.InvariantCulture, tickCount: 6);

    Assert.Equal(6, positions.Length);
    Assert.Equal(6, labels.Length);
    double span = end - start;
    double inset = span * 0.04;
    Assert.Equal(start + inset, positions[0], 3);
    Assert.Equal(end - inset, positions[^1], 3);
    Assert.Equal("3/1", labels[0]);
    Assert.Equal("3/10", labels[^1]);
  }

  [Fact]
  public void BuildHistoryXAxisTicks_ShortSpan_IncludesTimeInGivenTimeZoneAndCulture()
  {
    var zone = TimeZoneInfo.CreateCustomTimeZone("UTC-5", TimeSpan.FromHours(-5), "UTC-5", "UTC-5");
    var start = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(); // 05:00 local
    var end = new DateTimeOffset(2026, 3, 2, 10, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();   // next day 05:00 local
    double[] xs = [start, end];

    var (positions, labels) = GilHistorySeries.BuildHistoryXAxisTicks(
      xs, zone, CultureInfo.InvariantCulture, tickCount: 2);

    Assert.Equal(2, positions.Length);
    Assert.Equal(["3/1 05:57", "3/2 04:02"], labels);
  }

  [Fact]
  public void BuildDailyCashflow_Windowed_FillsMissingDaysAndBuildsStackedSeries()
  {
    var today = new DateTime(2026, 3, 7);
    var rows = new List<DailyCashflowRow>
    {
      new("2026-03-01", 1_000_000, 200_000, 100_000, 50_000, 3),
      new("2026-03-07", 2_000_000, 0, 500_000, 0, 4),
    };

    var cf = GilHistorySeries.BuildDailyCashflow(rows, windowDays: 7, today, CultureInfo.InvariantCulture);

    Assert.Equal(7, cf.Rows.Count);
    Assert.Equal("2026-03-01", cf.Rows[0].Date);
    Assert.Equal("2026-03-04", cf.Rows[3].Date);
    Assert.Equal(0, cf.Rows[3].TotalEarnedGil);
    Assert.Equal("2026-03-07", cf.Rows[6].Date);
    Assert.Equal("%.1fM", cf.Format);
    Assert.Equal(2.5, cf.MaxY, 6);
    Assert.Equal([0, 1, 2, 3, 4, 5, 6], cf.X);
    Assert.Equal(1.0, cf.MbY[0], 6);
    Assert.Equal(1.2, cf.MbVendorY[0], 6);
    Assert.Equal(1.3, cf.TotalY[0], 6);
    Assert.Equal(0.0, cf.TotalY[3], 6);
    Assert.Equal(2.0, cf.MbY[6], 6);
    Assert.Equal(2.5, cf.TotalY[6], 6);
    Assert.Equal(6, cf.TickPositions.Length);
    Assert.Equal(["3/1", "3/2", "3/3", "3/5", "3/6", "3/7"], cf.TickLabels);
  }

  [Fact]
  public void BuildDailyCashflow_AllTimeNonEmptyAndSingleRow_PassesRawRowsAndHandlesZeroTickSpan()
  {
    var rows = new List<DailyCashflowRow>
    {
      new("2026-03-01", 400_000, 100_000, 0, 0, 2),
      new("2026-03-05", 1_500_000, 500_000, 0, 100_000, 3),
    };

    var allTime = GilHistorySeries.BuildDailyCashflow(rows, windowDays: 0, new DateTime(2026, 3, 7), CultureInfo.InvariantCulture);
    Assert.Equal(2, allTime.Rows.Count);
    Assert.Equal(["2026-03-01", "2026-03-05"], allTime.Rows.Select(r => r.Date));
    Assert.Equal([0.0, 1.0], allTime.X);
    Assert.Equal([0.0, 1.0], allTime.TickPositions);
    Assert.Equal(["3/1", "3/5"], allTime.TickLabels);
    Assert.Equal("%.1fM", allTime.Format);
    Assert.Equal(2.0, allTime.MaxY, 6);

    var singleRow = GilHistorySeries.BuildDailyCashflow([rows[0]], windowDays: 0, new DateTime(2026, 3, 7), CultureInfo.InvariantCulture);
    Assert.Single(singleRow.Rows);
    Assert.Equal([0.0], singleRow.TickPositions);
    Assert.Equal(["3/1"], singleRow.TickLabels);
    Assert.Equal("%.0fk", singleRow.Format);
    Assert.Equal(500.0, singleRow.MaxY, 6);
  }

  [Fact]
  public void BuildDailyCashflow_WindowedAllZero_ZeroMaxAndDefaultFormat()
  {
    var zeroRow = new DailyCashflowRow("2026-03-07", 0, 0, 0, 25_000, 0);
    var cf = GilHistorySeries.BuildDailyCashflow([zeroRow], windowDays: 7, new DateTime(2026, 3, 7), CultureInfo.InvariantCulture);

    Assert.Equal(7, cf.Rows.Count);
    Assert.Equal(0.0, cf.MaxY, 6);
    Assert.Equal("%.0f", cf.Format);
    Assert.All(cf.TotalY, y => Assert.Equal(0.0, y, 6));
  }

  [Fact]
  public void BuildDailyCashflow_AllTimeEmpty_ReturnsZeroedFallback()
  {
    var cf = GilHistorySeries.BuildDailyCashflow([], windowDays: 0, new DateTime(2026, 3, 7), CultureInfo.InvariantCulture);

    Assert.Empty(cf.Rows);
    Assert.Empty(cf.X);
    Assert.Empty(cf.TickPositions);
    Assert.Empty(cf.TickLabels);
    Assert.Equal(1.0, cf.MaxY);
    Assert.Equal("%.0f", cf.Format);
  }

  [Fact]
  public void ComputeCurveYLimits_PadsNormalAndFlatSeries_AndClampsFloorAtZero()
  {
    var empty = GilHistorySeries.ComputeCurveYLimits([]);
    Assert.Equal((0.0, 1.0), empty);

    var normal = GilHistorySeries.ComputeCurveYLimits([10.0, 20.0]);
    Assert.Equal(10.0 - 1.4, normal.Floor, 6);
    Assert.Equal(20.0 + 1.4, normal.Ceiling, 6);

    var nearZero = GilHistorySeries.ComputeCurveYLimits([0.5, 10.5]);
    Assert.Equal(0.0, nearZero.Floor, 6);
    Assert.Equal(10.5 + 1.4, nearZero.Ceiling, 6);

    var flatHigh = GilHistorySeries.ComputeCurveYLimits([100.0, 100.0]);
    Assert.Equal(95.0, flatHigh.Floor, 6);
    Assert.Equal(105.0, flatHigh.Ceiling, 6);

    var flatZero = GilHistorySeries.ComputeCurveYLimits([0.0, 0.0]);
    Assert.Equal(0.0, flatZero.Floor, 6);
    Assert.Equal(0.5, flatZero.Ceiling, 6);
  }
}
