using System;
using System.Collections.Generic;
using System.Globalization;

namespace Scrooge;

/// <summary>One resolved point in the Gil History chart series.</summary>
internal readonly record struct GilHistoryPoint(
  long Timestamp,
  long PlayerGil,
  long RetainerGil,
  long TotalGil,
  bool Carried);

/// <summary>Windowed Gil History series with count of carried retainer points inside the window.</summary>
internal sealed record GilHistorySeriesResult(
  IReadOnlyList<GilHistoryPoint> Points,
  int CarriedCount);

/// <summary>Prepared Daily Cashflow bar series and x-axis tick geometry.</summary>
internal sealed record DailyCashflowSeries(
  IReadOnlyList<DailyCashflowRow> Rows,
  double[] X,
  double[] TotalY,
  double[] MbVendorY,
  double[] MbY,
  double MaxY,
  string Format,
  double[] TickPositions,
  string[] TickLabels);

/// <summary>
/// Pure time-range slicing, retainer carry-forward, axis scaling, tick generation,
/// and nearest-point lookup for the Gil History and Daily Cashflow Pulse charts.
/// Walks all ascending snapshots first so carried retainer balances survive window cutoffs.
/// </summary>
internal static class GilHistorySeries
{
  /// <summary>Default maximum number of x-axis tick marks for Pulse charts.</summary>
  internal const int DefaultTickCount = 6;

  /// <summary>
  /// Walks all ascending <paramref name="rows"/> from the first snapshot with retainer gil
  /// onward, carrying the last known retainer balance across <c>null</c> (<c>zone_change</c>)
  /// snapshots, then emits only points at or after <paramref name="since"/> (or all when null).
  /// </summary>
  internal static GilHistorySeriesResult Build(
    IReadOnlyList<(long Timestamp, long PlayerGil, long? RetainerGil)> rows,
    long? since = null)
  {
    var points = new List<GilHistoryPoint>();
    long? lastRetainer = null;
    int carriedCount = 0;

    for (int i = 0; i < rows.Count; i++)
    {
      var (ts, playerGil, retainerOpt) = rows[i];
      bool carried;
      if (retainerOpt.HasValue)
      {
        lastRetainer = retainerOpt.Value;
        carried = false;
      }
      else if (lastRetainer.HasValue)
      {
        carried = true;
      }
      else
      {
        continue;
      }

      if (since is long cutoff && ts < cutoff)
        continue;

      long retainer = lastRetainer.Value;
      if (carried) carriedCount++;
      points.Add(new GilHistoryPoint(ts, playerGil, retainer, playerGil + retainer, carried));
    }

    return new GilHistorySeriesResult(points, carriedCount);
  }

  /// <summary>
  /// Scales raw gil values by <see cref="MoneyText.PickScale"/> and chooses an ImPlot
  /// axis format string whose decimal precision reflects the visible value span.
  /// </summary>
  internal static (double[] Scaled, string Format) BuildScaled(long[] raw)
  {
    if (raw.Length == 0)
      return ([], "%.0f");

    long max = raw[0], min = raw[0];
    for (int i = 1; i < raw.Length; i++)
    {
      if (raw[i] > max) max = raw[i];
      if (raw[i] < min) min = raw[i];
    }

    var (factor, suffix) = MoneyText.PickScale(max);
    var scaled = new double[raw.Length];
    for (int i = 0; i < raw.Length; i++)
      scaled[i] = raw[i] / factor;

    var scaledRange = ((double)max - min) / factor;
    var decimals = scaledRange < 5 ? 1 : 0;
    var format = suffix switch
    {
      "B" => $"%.{decimals + 1}fB",
      "M" => $"%.{decimals}fM",
      "k" => $"%.{decimals}fk",
      _ => $"%.{decimals}f",
    };
    return (scaled, format);
  }

  /// <summary>
  /// Binary-searches sorted ascending <paramref name="xs"/> for the index closest to
  /// <paramref name="target"/>, or -1 when <paramref name="xs"/> is empty.
  /// </summary>
  internal static int FindNearestIndex(double[] xs, double target)
  {
    if (xs.Length == 0) return -1;
    int lo = 0, hi = xs.Length - 1;
    while (lo < hi)
    {
      int mid = (lo + hi) / 2;
      if (xs[mid] < target) lo = mid + 1; else hi = mid;
    }
    if (lo > 0 && Math.Abs(xs[lo - 1] - target) < Math.Abs(xs[lo] - target))
      return lo - 1;
    return lo;
  }

  /// <summary>
  /// Computes inset x-axis tick positions and formatted labels for a timestamp curve
  /// using the supplied <paramref name="zone"/> and <paramref name="culture"/>.
  /// </summary>
  internal static (double[] Positions, string[] Labels) BuildHistoryXAxisTicks(
    double[] xs,
    TimeZoneInfo zone,
    CultureInfo culture,
    int tickCount = DefaultTickCount)
  {
    if (xs.Length < 2 || tickCount < 2)
      return ([], []);

    var first = xs[0];
    var last = xs[^1];
    var span = last - first;
    var dateOnly = span > 2 * Durations.DaySeconds;

    var inset = span * 0.04;
    var tickFirst = first + inset;
    var tickLast = last - inset;

    var positions = new double[tickCount];
    var labels = new string[tickCount];
    for (int i = 0; i < tickCount; i++)
    {
      var ts = tickFirst + (tickLast - tickFirst) * i / (tickCount - 1);
      positions[i] = ts;
      var dt = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds((long)ts), zone).DateTime;
      labels[i] = dateOnly
        ? dt.ToString("M/d", culture)
        : dt.ToString("M/d ", culture) + dt.ToString("t", culture);
    }
    return (positions, labels);
  }

  /// <summary>
  /// Dense-fills daily cashflow rows across <paramref name="windowDays"/> (or keeps raw
  /// rows when <paramref name="windowDays"/> is 0) and scales stacked bar series.
  /// </summary>
  internal static DailyCashflowSeries BuildDailyCashflow(
    IReadOnlyList<DailyCashflowRow> rows,
    int windowDays,
    DateTime today,
    CultureInfo culture)
  {
    List<DailyCashflowRow> dense;
    if (windowDays > 0)
    {
      var byDate = new Dictionary<string, DailyCashflowRow>(StringComparer.Ordinal);
      foreach (var r in rows) byDate[r.Date] = r;

      dense = new List<DailyCashflowRow>(windowDays);
      for (int i = windowDays - 1; i >= 0; i--)
      {
        var d = TodayNet.DayKey(today.AddDays(-i));
        dense.Add(byDate.TryGetValue(d, out var found) ? found : new DailyCashflowRow(d, 0, 0, 0, 0, 0));
      }
    }
    else
    {
      dense = rows is List<DailyCashflowRow> list ? list : [.. rows];
    }

    if (dense.Count == 0)
      return new DailyCashflowSeries(dense, [], [], [], [], 1.0, "%.0f", [], []);

    long maxRaw = 0;
    foreach (var r in dense)
      if (r.TotalEarnedGil > maxRaw) maxRaw = r.TotalEarnedGil;

    var (factor, suffix) = MoneyText.PickScale(maxRaw);
    var format = suffix switch
    {
      "B" => "%.1fB",
      "M" => "%.1fM",
      "k" => "%.0fk",
      _ => "%.0f",
    };

    var n = dense.Count;
    var xs = new double[n];
    var totalY = new double[n];
    var mbVendY = new double[n];
    var mbY = new double[n];
    var maxY = maxRaw / factor;

    for (int i = 0; i < n; i++)
    {
      var r = dense[i];
      xs[i] = i;
      mbY[i] = r.MarketBoardGil / factor;
      mbVendY[i] = (r.MarketBoardGil + r.VendorGil) / factor;
      totalY[i] = r.TotalEarnedGil / factor;
    }

    var tickCount = Math.Min(DefaultTickCount, n);
    var tickPos = new double[tickCount];
    var tickLabels = new string[tickCount];
    for (int i = 0; i < tickCount; i++)
    {
      var idx = tickCount == 1 ? 0 : (int)Math.Round((double)i * (n - 1) / (tickCount - 1));
      tickPos[i] = idx;
      tickLabels[i] = DateTime.TryParseExact(dense[idx].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
        ? dt.ToString("M/d", culture)
        : dense[idx].Date;
    }

    return new DailyCashflowSeries(dense, xs, totalY, mbVendY, mbY, maxY, format, tickPos, tickLabels);
  }

  /// <summary>
  /// Computes padded y-axis limits for a curve series, keeping the floor non-negative
  /// and giving flat series a visible band.
  /// </summary>
  internal static (double Floor, double Ceiling) ComputeCurveYLimits(double[] ys)
  {
    if (ys.Length == 0)
      return (0.0, 1.0);

    double minY = ys[0], maxY = ys[0];
    for (int i = 1; i < ys.Length; i++)
    {
      if (ys[i] < minY) minY = ys[i];
      if (ys[i] > maxY) maxY = ys[i];
    }
    var spanY = maxY - minY;
    var padY = spanY > 0.001 ? spanY * 0.14 : Math.Max(Math.Abs(maxY) * 0.05, 0.5);
    return (Math.Max(0.0, minY - padY), maxY + padY);
  }
}
