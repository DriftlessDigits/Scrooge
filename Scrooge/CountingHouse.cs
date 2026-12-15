using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scrooge;

/// <summary>One local calendar day's earned/spent breakdown from recorded transactions.</summary>
internal readonly record struct DailyCashflowRow(
  string Date,
  long MarketBoardGil,
  long VendorGil,
  long OtherEarnedGil,
  long SpentGil,
  int SaleCount)
{
  /// <summary>Total earned gil across market board, vendor, and other sources for the day.</summary>
  internal long TotalEarnedGil => MarketBoardGil + VendorGil + OtherEarnedGil;

  /// <summary>Earned minus spent for the day.</summary>
  internal long NetGil => TotalEarnedGil - SpentGil;
}

/// <summary>One tier in the 4-bucket Pareto sale-ticket breakdown.</summary>
internal readonly record struct ParetoTier(
  string Label,
  int Count,
  long TotalGil,
  float ShareFraction);

/// <summary>Filter selection for the Fleet &amp; Shelf listing age ribbon.</summary>
internal enum ShelfAgeFilter
{
  All = 0,
  FreshUnder1d = 1,
  Days1To7 = 2,
  Days7To14 = 3,
  Stale14Plus = 4,
}

/// <summary>Aggregated slot count and total ask value for one shelf age bucket.</summary>
internal readonly record struct ShelfAgeBucket(
  ShelfAgeFilter Filter,
  string Label,
  int SlotCount,
  long AskGil);

/// <summary>Joined retainer health row combining bank balance, 30d sales, and active shelf slots.</summary>
internal readonly record struct RetainerFleetRow(
  string Retainer,
  long BankGil,
  long Sales30dGil,
  int Sales30dCount,
  int TotalSlots,
  int FreshSlots,
  int Aging7To14Slots,
  int Stale14PlusSlots,
  long AskValue,
  bool OverBankGoal,
  bool NearFull);

/// <summary>7-day Sunday-to-Saturday earned gil distribution.</summary>
internal sealed record DayOfWeekSummary(
  long[] DayTotals,
  int PeakDayIndex,
  long TotalGil,
  float ThuToSatShare);

/// <summary>Comparison between recorded transactions net and snapshot balance delta over a window.</summary>
internal readonly record struct BookTieOut(
  long TxNet,
  long? SnapshotDelta,
  long Gap,
  bool HasSnapshotDelta);

/// <summary>
/// Pure, Dalamud-free analytics for the Counting House dashboard views:
/// compact gil formatting, Pareto sale mix, shelf age buckets, retainer fleet rollup,
/// day-of-week rhythm, arithmetic goal pace, and book-to-snapshot tie-out.
/// </summary>
internal static class CountingHouse
{
  internal const long OneDaySeconds = Durations.DaySeconds;
  internal const long SevenDaysSeconds = 7 * Durations.DaySeconds;
  internal const long FourteenDaysSeconds = 14 * Durations.DaySeconds;

  internal static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

  /// <summary>Formats an amount compactly ("275.4M", "12.6k", "950") for KPI cards and axis legends.</summary>
  internal static string CompactGil(long amount) => MoneyText.Compact(amount);

  /// <summary>Formats an amount compactly with an explicit sign ("+275.4M", "-42.5k", "+0").</summary>
  internal static string SignedCompactGil(long amount) => MoneyText.SignedCompact(amount);

  /// <summary>
  /// Formats the Pulse Ventures &amp; Desynth KPI subtitle, omitting the redundant <c>(30d)</c>
  /// venture window tag when the active Pulse range is already <c>30d</c>.
  /// </summary>
  internal static string FormatVentureDesynthSubtitle(int ventures, int desynthItems, string rangeLabel)
  {
    var ventureWindow = string.Equals(rangeLabel, "30d", StringComparison.OrdinalIgnoreCase) ? "" : " (30d)";
    return string.Create(
      CultureInfo.InvariantCulture,
      $"{ventures:N0} ventures{ventureWindow} · {desynthItems:N0} desynths");
  }

  /// <summary>
  /// Formats the venture token net stock drift summary, pairing gross weekly purchase burn
  /// when measured or stating explicitly when weekly spend is unmeasured.
  /// </summary>
  internal static string FormatTokenDrift(double drift, int? weeklyBurn)
  {
    var sign = drift >= 0 ? "+" : "";
    return weeklyBurn is int wk
      ? string.Create(CultureInfo.InvariantCulture, $"Spending ~{wk / 7.0:F0} tokens/day; stock {sign}{drift:F1}/day after purchases.")
      : string.Create(CultureInfo.InvariantCulture, $"Stock {sign}{drift:F1} tokens/day (weekly spend unmeasured).");
  }

  /// <summary>
  /// Groups individual retainer sale totals into four Pareto tiers:
  /// <c>50k+</c>, <c>10k-50k</c>, <c>1k-10k</c>, and <c>&lt;1k</c>.
  /// Non-positive amounts are ignored.
  /// </summary>
  internal static List<ParetoTier> BuildPareto(IEnumerable<long> saleAmounts)
  {
    int c50 = 0, c10 = 0, c1 = 0, cUnder = 0;
    long g50 = 0, g10 = 0, g1 = 0, gUnder = 0;

    foreach (var amount in saleAmounts)
    {
      if (amount <= 0) continue;
      if (amount >= 50_000) { c50++; g50 += amount; }
      else if (amount >= 10_000) { c10++; g10 += amount; }
      else if (amount >= 1_000) { c1++; g1 += amount; }
      else { cUnder++; gUnder += amount; }
    }

    var total = g50 + g10 + g1 + gUnder;
    float Share(long gil) => total > 0 ? (float)((double)gil / total) : 0f;

    return
    [
      new ParetoTier("50k+", c50, g50, Share(g50)),
      new ParetoTier("10k-50k", c10, g10, Share(g10)),
      new ParetoTier("1k-10k", c1, g1, Share(g1)),
      new ParetoTier("<1k", cUnder, gUnder, Share(gUnder)),
    ];
  }

  /// <summary>Classifies one listing's <paramref name="firstSeen"/> timestamp into its shelf age bucket.</summary>
  internal static ShelfAgeFilter ClassifyShelfAge(long firstSeen, long now)
  {
    if (firstSeen <= 0) return ShelfAgeFilter.FreshUnder1d;
    var age = Math.Max(0, now - firstSeen);
    if (age >= FourteenDaysSeconds) return ShelfAgeFilter.Stale14Plus;
    if (age >= SevenDaysSeconds) return ShelfAgeFilter.Days7To14;
    if (age >= OneDaySeconds) return ShelfAgeFilter.Days1To7;
    return ShelfAgeFilter.FreshUnder1d;
  }

  /// <summary>Summarizes listing counts and ask gil across all 5 shelf age ribbon buckets.</summary>
  internal static List<ShelfAgeBucket> SummarizeShelfAges(IEnumerable<OnMarketViewRow> rows, long now)
  {
    int cAll = 0, cFresh = 0, c1To7 = 0, c7To14 = 0, c14Plus = 0;
    long gAll = 0, gFresh = 0, g1To7 = 0, g7To14 = 0, g14Plus = 0;

    foreach (var row in rows)
    {
      var ask = AskValueOf(row);
      cAll++;
      gAll += ask;
      switch (ClassifyShelfAge(row.FirstSeen, now))
      {
        case ShelfAgeFilter.FreshUnder1d: cFresh++; gFresh += ask; break;
        case ShelfAgeFilter.Days1To7: c1To7++; g1To7 += ask; break;
        case ShelfAgeFilter.Days7To14: c7To14++; g7To14 += ask; break;
        case ShelfAgeFilter.Stale14Plus: c14Plus++; g14Plus += ask; break;
      }
    }

    return
    [
      new ShelfAgeBucket(ShelfAgeFilter.All, "All Active", cAll, gAll),
      new ShelfAgeBucket(ShelfAgeFilter.FreshUnder1d, "Fresh <1d", cFresh, gFresh),
      new ShelfAgeBucket(ShelfAgeFilter.Days1To7, "1-7 days", c1To7, g1To7),
      new ShelfAgeBucket(ShelfAgeFilter.Days7To14, "7-14 days", c7To14, g7To14),
      new ShelfAgeBucket(ShelfAgeFilter.Stale14Plus, "Stale 14d+", c14Plus, g14Plus),
    ];
  }

  /// <summary>Filters shelf rows by optional retainer name and shelf age bucket.</summary>
  internal static List<OnMarketViewRow> FilterShelf(
    IEnumerable<OnMarketViewRow> rows,
    string? retainerFilter,
    ShelfAgeFilter ageFilter,
    long now)
  {
    var hasRetainer = !string.IsNullOrEmpty(retainerFilter);
    var result = new List<OnMarketViewRow>();
    foreach (var row in rows)
    {
      if (hasRetainer && !string.Equals(row.Retainer, retainerFilter, StringComparison.OrdinalIgnoreCase))
        continue;
      if (ageFilter != ShelfAgeFilter.All && ClassifyShelfAge(row.FirstSeen, now) != ageFilter)
        continue;
      result.Add(row);
    }
    return result;
  }

  /// <summary>
  /// Joins retainer bank snapshots, 30-day sales summaries, and current shelf listings into
  /// a unified Retainer Fleet Health table ordered by bank balance descending.
  /// </summary>
  internal static List<RetainerFleetRow> BuildFleet(
    IReadOnlyDictionary<string, long> banks,
    IReadOnlyList<RetainerSummary> sales30,
    IReadOnlyList<OnMarketViewRow> shelf,
    long bankGoal,
    long now,
    int slotCap = 20)
  {
    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var bankMap = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    foreach (var (name, gil) in banks)
    {
      if (string.IsNullOrWhiteSpace(name)) continue;
      names.Add(name);
      bankMap[name] = gil;
    }

    var salesMap = new Dictionary<string, (long Gil, int Count)>(StringComparer.OrdinalIgnoreCase);
    foreach (var s in sales30)
    {
      if (string.IsNullOrWhiteSpace(s.RetainerName)) continue;
      names.Add(s.RetainerName);
      salesMap.TryGetValue(s.RetainerName, out var prev);
      salesMap[s.RetainerName] = (prev.Gil + s.TotalGil, prev.Count + s.SaleCount);
    }

    var shelfMap = new Dictionary<string, (int Total, int Fresh, int Aging, int Stale, long Ask)>(StringComparer.OrdinalIgnoreCase);
    foreach (var row in shelf)
    {
      if (string.IsNullOrWhiteSpace(row.Retainer)) continue;
      names.Add(row.Retainer);
      shelfMap.TryGetValue(row.Retainer, out var prev);
      var bucket = ClassifyShelfAge(row.FirstSeen, now);
      var fresh = prev.Fresh + (bucket is ShelfAgeFilter.FreshUnder1d or ShelfAgeFilter.Days1To7 ? 1 : 0);
      var aging = prev.Aging + (bucket == ShelfAgeFilter.Days7To14 ? 1 : 0);
      var stale = prev.Stale + (bucket == ShelfAgeFilter.Stale14Plus ? 1 : 0);
      shelfMap[row.Retainer] = (prev.Total + 1, fresh, aging, stale, prev.Ask + AskValueOf(row));
    }

    var nearFullThreshold = slotCap > 0 ? Math.Max(1, slotCap - 2) : int.MaxValue;
    var fleet = new List<RetainerFleetRow>(names.Count);
    foreach (var name in names)
    {
      bankMap.TryGetValue(name, out var bank);
      salesMap.TryGetValue(name, out var sale);
      shelfMap.TryGetValue(name, out var sh);

      fleet.Add(new RetainerFleetRow(
        name,
        bank,
        sale.Gil,
        sale.Count,
        sh.Total,
        sh.Fresh,
        sh.Aging,
        sh.Stale,
        sh.Ask,
        OverBankGoal: bankGoal > 0 && bank >= bankGoal,
        NearFull: sh.Total >= nearFullThreshold));
    }

    return fleet
      .OrderByDescending(r => r.BankGil)
      .ThenByDescending(r => r.Sales30dGil)
      .ThenBy(r => r.Retainer, StringComparer.OrdinalIgnoreCase)
      .ToList();
  }

  /// <summary>Rolls up earned amounts into Sun..Sat (0..6) totals and Thu-Sat weekend share.</summary>
  internal static DayOfWeekSummary BuildDayOfWeek(IEnumerable<(int DayOfWeek, long Amount)> rows)
  {
    var totals = new long[7];
    long sum = 0;
    foreach (var (dow, amount) in rows)
    {
      if (dow < 0 || dow >= 7 || amount <= 0) continue;
      totals[dow] += amount;
      sum += amount;
    }

    var peak = -1;
    long peakVal = 0;
    for (int i = 0; i < 7; i++)
    {
      if (totals[i] > peakVal)
      {
        peakVal = totals[i];
        peak = i;
      }
    }

    var thuToSat = totals[4] + totals[5] + totals[6];
    var share = sum > 0 ? (float)((double)thuToSat / sum) : 0f;
    return new DayOfWeekSummary(totals, peak, sum, share);
  }

  /// <summary>
  /// Pure arithmetic pace estimate: days remaining at <paramref name="netOverWindow"/> / <paramref name="windowDays"/>
  /// until <paramref name="goalTotal"/> is crossed. Returns null when the goal is inactive, already met,
  /// or recent net movement is non-positive.
  /// </summary>
  internal static int? ComputeGoalPaceDays(long currentTotal, long goalTotal, long netOverWindow, int windowDays)
  {
    if (goalTotal <= 0 || currentTotal >= goalTotal || netOverWindow <= 0 || windowDays <= 0)
      return null;

    var remaining = goalTotal - currentTotal;
    var dailyPace = (double)netOverWindow / windowDays;
    var days = Math.Ceiling(remaining / dailyPace);
    if (days >= int.MaxValue) return int.MaxValue;
    return Math.Max(1, (int)days);
  }

  /// <summary>Compares recorded transactions net against observed snapshot delta over the same window.</summary>
  internal static BookTieOut ComputeTieOut(long txNet, long? snapDelta)
    => new(txNet, snapDelta, snapDelta.HasValue ? snapDelta.Value - txNet : 0L, snapDelta.HasValue);

  private static long AskValueOf(in OnMarketViewRow row)
    => row.Price > 0 ? row.Price * Math.Max(1, row.Quantity) : 0L;
}
