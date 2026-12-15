using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// Read-only Counting House aggregates over existing ledger, snapshot, round,
/// and desynth tables. Zero schema migrations; zero writes.
/// </summary>
internal static partial class GilStorage
{
  /// <summary>
  /// Returns per-day cashflow breakdown (Market Board, Vendor, Other earned, Spent)
  /// bucketed by local calendar date, excluding internal moves and phantom reads.
  /// </summary>
  internal static List<DailyCashflowRow> GetDailyCashflow(long? since = null)
  {
    var byDay = new SortedDictionary<string, (long Mb, long Vend, long Other, long Spent, int Sales)>(StringComparer.Ordinal);
    var whereSince = since.HasValue ? " AND timestamp >= @since" : "";
    using var cmd = new SqliteCommand(
      $@"SELECT timestamp, direction, source, amount
         FROM transactions
         WHERE source NOT IN ({OffTotalSources}){whereSince}
         ORDER BY timestamp ASC",
      _connection);
    if (since.HasValue) cmd.Parameters.AddWithValue("@since", since.Value);

    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      var day = TodayNet.DayKey(reader.GetInt64(0));
      var dir = reader.GetString(1);
      var src = reader.GetString(2);
      var amt = reader.GetInt64(3);

      byDay.TryGetValue(day, out var acc);
      if (dir == "earned")
      {
        if (src == GilSources.RetainerSale) { acc.Mb += amt; acc.Sales++; }
        else if (src == GilSources.VendorSale) acc.Vend += amt;
        else acc.Other += amt;
      }
      else if (dir == "spent")
      {
        acc.Spent += amt;
      }
      byDay[day] = acc;
    }

    var rows = new List<DailyCashflowRow>(byDay.Count);
    foreach (var (date, acc) in byDay)
      rows.Add(new DailyCashflowRow(date, acc.Mb, acc.Vend, acc.Other, acc.Spent, acc.Sales));
    return rows;
  }

  /// <summary>
  /// Returns earned gil grouped by <c>category_groups.macro_group</c> for retainer sales
  /// plus a <c>Vendor</c> bucket from vendor sales, ordered by total gil descending.
  /// </summary>
  internal static List<(string Label, int Count, long TotalGil)> GetMacroCategoryTotals(long? since = null)
  {
    var totals = new Dictionary<string, (int Count, long Gil)>(StringComparer.Ordinal);
    var whereSince = since.HasValue ? " AND t.timestamp >= @since" : "";

    using (var cmd = new SqliteCommand(
      $@"SELECT CASE
           WHEN cg.macro_group IS NULL OR cg.macro_group = '' OR cg.macro_group = 'Other'
             THEN 'Dyes & Misc'
           ELSE cg.macro_group
         END AS grp,
         COUNT(*),
         SUM(t.amount)
         FROM transactions t
         LEFT JOIN category_groups cg ON t.category = cg.ui_category
         WHERE t.direction = 'earned' AND t.source = @src{whereSince}
         GROUP BY grp",
      _connection))
    {
      cmd.Parameters.AddWithValue("@src", GilSources.RetainerSale);
      if (since.HasValue) cmd.Parameters.AddWithValue("@since", since.Value);

      using var reader = cmd.ExecuteReader();
      while (reader.Read())
      {
        var grp = reader.GetString(0);
        var cnt = reader.GetInt32(1);
        var gil = reader.IsDBNull(2) ? 0L : reader.GetInt64(2);
        totals.TryGetValue(grp, out var prev);
        totals[grp] = (prev.Count + cnt, prev.Gil + gil);
      }
    }

    var vendWhereSince = since.HasValue ? " AND timestamp >= @since" : "";
    using (var vendCmd = new SqliteCommand(
      $@"SELECT COUNT(*), COALESCE(SUM(amount), 0)
         FROM transactions
         WHERE direction = 'earned' AND source = @src{vendWhereSince}",
      _connection))
    {
      vendCmd.Parameters.AddWithValue("@src", GilSources.VendorSale);
      if (since.HasValue) vendCmd.Parameters.AddWithValue("@since", since.Value);

      using var reader = vendCmd.ExecuteReader();
      if (reader.Read())
      {
        var cnt = reader.GetInt32(0);
        var gil = reader.IsDBNull(1) ? 0L : reader.GetInt64(1);
        if (cnt > 0 && gil > 0)
        {
          totals.TryGetValue("Vendor", out var prev);
          totals["Vendor"] = (prev.Count + cnt, prev.Gil + gil);
        }
      }
    }

    return totals
      .Select(kv => (Label: kv.Key, kv.Value.Count, TotalGil: kv.Value.Gil))
      .OrderByDescending(x => x.TotalGil)
      .ThenBy(x => x.Label, StringComparer.Ordinal)
      .ToList();
  }

  /// <summary>Returns individual retainer sale transaction amounts within the window.</summary>
  internal static List<long> GetRetainerSaleAmounts(long? since = null)
  {
    var amounts = new List<long>();
    var whereSince = since.HasValue ? " AND timestamp >= @since" : "";
    using var cmd = new SqliteCommand(
      $@"SELECT amount FROM transactions
         WHERE direction = 'earned' AND source = @src{whereSince}",
      _connection);
    cmd.Parameters.AddWithValue("@src", GilSources.RetainerSale);
    if (since.HasValue) cmd.Parameters.AddWithValue("@since", since.Value);

    using var reader = cmd.ExecuteReader();
    while (reader.Read())
      amounts.Add(reader.GetInt64(0));
    return amounts;
  }

  /// <summary>Returns the top earning items by total retainer sale gil within the window.</summary>
  internal static List<(string ItemName, int SaleCount, long TotalGil)> GetTopEarningItems(long? since = null, int limit = 6)
  {
    var rows = new List<(string, int, long)>();
    var whereSince = since.HasValue ? " AND timestamp >= @since" : "";
    using var cmd = new SqliteCommand(
      $@"SELECT item_name, COUNT(*) AS cnt, SUM(amount) AS total
         FROM transactions
         WHERE direction = 'earned' AND source = @src AND item_name != ''{whereSince}
         GROUP BY item_name
         ORDER BY total DESC
         LIMIT @limit",
      _connection);
    cmd.Parameters.AddWithValue("@src", GilSources.RetainerSale);
    cmd.Parameters.AddWithValue("@limit", Math.Max(1, limit));
    if (since.HasValue) cmd.Parameters.AddWithValue("@since", since.Value);

    using var reader = cmd.ExecuteReader();
    while (reader.Read())
      rows.Add((reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? 0L : reader.GetInt64(2)));
    return rows;
  }

  /// <summary>Rolls up earned transactions into local Sun..Sat weekday totals within the window.</summary>
  internal static DayOfWeekSummary GetDayOfWeekEarnings(long? since = null)
  {
    var whereSince = since.HasValue ? " AND timestamp >= @since" : "";
    using var cmd = new SqliteCommand(
      $@"SELECT timestamp, amount FROM transactions
         WHERE direction = 'earned' AND source NOT IN ({OffTotalSources}){whereSince}",
      _connection);
    if (since.HasValue) cmd.Parameters.AddWithValue("@since", since.Value);

    var rows = new List<(int DayOfWeek, long Amount)>();
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      var dow = (int)DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(0)).LocalDateTime.DayOfWeek;
      rows.Add((dow, reader.GetInt64(1)));
    }
    return CountingHouse.BuildDayOfWeek(rows);
  }

  /// <summary>
  /// Computes observed total-gil balance delta (latest minus earliest snapshot in window,
  /// using carry-forward retainer totals consistent with the Net Worth Curve), or null
  /// when fewer than two points exist in the window.
  /// </summary>
  internal static long? GetSnapshotDeltaInWindow(long? since = null)
  {
    var series = GilHistorySeries.Build(GetTotalGilHistory(), since);
    if (series.Points.Count < 2) return null;
    return series.Points[^1].TotalGil - series.Points[0].TotalGil;
  }

  /// <summary>Counts recorded Round runs within the window.</summary>
  internal static int GetRoundCount(long? since = null)
  {
    var whereSince = since.HasValue ? " WHERE started_at >= @since" : "";
    using var cmd = new SqliteCommand($"SELECT COUNT(*) FROM round_runs{whereSince}", _connection);
    if (since.HasValue) cmd.Parameters.AddWithValue("@since", since.Value);
    return Convert.ToInt32(cmd.ExecuteScalar());
  }

  /// <summary>Returns desynth run count and total melted items within the window.</summary>
  internal static (int RunCount, int TotalItems) GetDesynthRunStats(long? since = null)
  {
    var whereSince = since.HasValue ? " WHERE started_at >= @since" : "";
    using var cmd = new SqliteCommand(
      $"SELECT COUNT(*), COALESCE(SUM(total_items), 0) FROM desynth_runs{whereSince}",
      _connection);
    if (since.HasValue) cmd.Parameters.AddWithValue("@since", since.Value);
    using var reader = cmd.ExecuteReader();
    if (!reader.Read()) return (0, 0);
    return (reader.GetInt32(0), reader.IsDBNull(1) ? 0 : reader.GetInt32(1));
  }
}
