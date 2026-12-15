using System;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// Computes today's net gil movement since local midnight directly from
/// <c>transactions</c>: gains minus losses per <see cref="GilSources"/>, including
/// pending chat-line retainer sales so totals match Earned vs Spent. Pure SQL.
/// </summary>
internal readonly record struct TodayNet(long Net, int Rows)
{
  /// <summary>Unix seconds of the start of <paramref name="now"/>'s calendar day, in its own offset.</summary>
  internal static long MidnightOf(DateTimeOffset now) =>
    new DateTimeOffset(now.Date, now.Offset).ToUnixTimeSeconds();

  /// <summary>Formats a local date as an invariant yyyy-MM-dd ledger day key.</summary>
  internal static string DayKey(DateTime localDate)
    => localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

  /// <summary>Formats a unix timestamp's local calendar date as an invariant yyyy-MM-dd ledger day key.</summary>
  internal static string DayKey(long unixSeconds)
    => DayKey(DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime);

  /// <summary>Reads today's net gil movement since local midnight from <paramref name="connection"/> using <paramref name="clock"/>.</summary>
  internal static long ComputeTodayNet(SqliteConnection connection, IClock clock)
    => Read(connection, MidnightOf(clock.UtcNow.ToLocalTime())).Net;

  internal static TodayNet Read(SqliteConnection connection, long midnightUnix)
  {
    var rows = new System.Collections.Generic.List<(string Direction, string Source, long Total, int Count)>();
    using (var cmd = new SqliteCommand(
      @"SELECT direction, source, SUM(amount), COUNT(*)
        FROM transactions
        WHERE timestamp >= @midnight
        GROUP BY direction, source", connection))
    {
      cmd.Parameters.AddWithValue("@midnight", midnightUnix);
      using var reader = cmd.ExecuteReader();
      while (reader.Read())
        rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt32(3)));
    }

    var split = GilSources.SplitRows(rows);
    long earned = 0, spent = 0;
    int count = 0;
    foreach (var e in split.Earned) { earned += e.Total; count += e.Count; }
    foreach (var s in split.Spent) { spent += s.Total; count += s.Count; }
    return new TodayNet(earned - spent, count);
  }
}
