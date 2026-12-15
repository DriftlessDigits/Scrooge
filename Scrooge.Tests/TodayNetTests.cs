using System;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The Today line reads the BOOK since local midnight (ruled 2026-09-06), not the
/// snapshot diff - a retainer balance read at the bell can lag a sale by hours, so
/// the old diff credited yesterday evening's sales to today.
/// </summary>
public class TodayNetTests : IDisposable
{
  private const long Midnight = 1_800_000_000;
  private readonly string _path = Path.Combine(Path.GetTempPath(), $"scrooge_today_{Guid.NewGuid():N}.db");
  private readonly SqliteConnection _connection;

  public TodayNetTests()
  {
    _connection = new SqliteConnection($"Data Source={_path}");
    _connection.Open();
    GilStorageBootstrap.Run(_connection, new SystemClock());
  }

  public void Dispose()
  {
    _connection.Dispose();
    SqliteConnection.ClearAllPools();
    try { File.Delete(_path); } catch { /* temp file */ }
    GC.SuppressFinalize(this);
  }

  private void Insert(long ts, string direction, string source, long amount, int pending = 0) =>
    new SqliteCommand(
      $"INSERT INTO transactions (timestamp, direction, source, amount, is_pending) VALUES ({ts}, '{direction}', '{source}', {amount}, {pending})",
      _connection).ExecuteNonQuery();

  [Fact]
  public void Net_is_earned_minus_spent_since_midnight_and_yesterday_stays_out()
  {
    Insert(Midnight - 1, "earned", "retainer_sale", 757_141);   // last night's dye - not today
    Insert(Midnight, "earned", "retainer_sale", 47_530);        // the boundary second counts
    Insert(Midnight + 3600, "earned", "vendor_sale", 44_294);
    Insert(Midnight + 7200, "spent", "teleport", 1_759);

    var today = TodayNet.Read(_connection, Midnight);

    Assert.Equal(47_530 + 44_294 - 1_759, today.Net);
    Assert.Equal(3, today.Rows);
  }

  [Fact]
  public void Moves_and_phantoms_are_not_gains_but_the_fc_chest_is_spending()
  {
    Insert(Midnight + 10, "earned", GilSources.RetainerTransfer, 362_621);
    Insert(Midnight + 20, "spent", GilSources.FcChest, 10);
    Insert(Midnight + 30, "spent", GilSources.PhantomRead, 13_374_460);
    Insert(Midnight + 40, "earned", "retainer_sale", 100);

    var today = TodayNet.Read(_connection, Midnight);

    // The FC chest deposit is spending (re-cut 2026-11-01): it left the tracked total.
    Assert.Equal(100 - 10, today.Net);
    Assert.Equal(2, today.Rows);
  }

  [Fact]
  public void Pending_chat_line_sales_count_like_the_tab_does()
  {
    Insert(Midnight + 10, "earned", "retainer_sale", 46_550, pending: 1);

    Assert.Equal(46_550, TodayNet.Read(_connection, Midnight).Net);
  }

  [Fact]
  public void An_empty_day_is_a_measured_zero_not_a_missing_reading()
  {
    var today = TodayNet.Read(_connection, Midnight);
    Assert.Equal(0, today.Net);
    Assert.Equal(0, today.Rows);
  }

  [Fact]
  public void Midnight_is_the_local_calendar_day_start()
  {
    var now = new DateTimeOffset(2026, 9, 6, 16, 21, 0, TimeSpan.FromHours(-5));
    var midnight = TodayNet.MidnightOf(now);
    Assert.Equal(new DateTimeOffset(2026, 9, 6, 0, 0, 0, TimeSpan.FromHours(-5)).ToUnixTimeSeconds(), midnight);
  }

  [Fact]
  public void DayKey_formats_local_date_with_invariant_yyyy_mm_dd()
  {
    var date = new DateTime(2026, 9, 6, 23, 59, 59, DateTimeKind.Local);
    Assert.Equal("2026-09-06", TodayNet.DayKey(date));

    var unix = new DateTimeOffset(date).ToUnixTimeSeconds();
    Assert.Equal("2026-09-06", TodayNet.DayKey(unix));

    var prior = CultureInfo.CurrentCulture;
    try
    {
      CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
      Assert.Equal("2026-09-06", TodayNet.DayKey(date));
      Assert.Equal("2026-09-06", TodayNet.DayKey(unix));
    }
    finally
    {
      CultureInfo.CurrentCulture = prior;
    }
  }

  [Fact]
  public void ComputeTodayNet_reads_net_since_clocks_local_midnight()
  {
    var localNoon = new DateTime(2026, 9, 6, 12, 0, 0, DateTimeKind.Local);
    var clock = new FakeClock(new DateTimeOffset(localNoon).ToUniversalTime());
    var midnight = TodayNet.MidnightOf(clock.UtcNow.ToLocalTime());

    Insert(midnight - 1, "earned", "retainer_sale", 500_000);
    Insert(midnight, "earned", "retainer_sale", 120_000);
    Insert(midnight + 1800, "spent", "teleport", 450);

    Assert.Equal(120_000 - 450, TodayNet.ComputeTodayNet(_connection, clock));
  }
}
