using System;
using System.IO;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE INCOME BOOK KEEPS FOREVER (ruled 2026-09-05, Drift: "clearly we should keep
/// the transactions"). Until this branch the startup sweep deleted every
/// transactions row past 90 days, so the DB's 4,391 rows were exactly one rolling
/// quarter and no gil question could reach past it. These tests run the real
/// sweep against a real ladder-built database: a transaction older than every
/// cutoff survives, while the sample series the sweep exists to thin still thin.
/// </summary>
public class RetentionTests : IDisposable
{
  private const long Day = 24 * 3600;
  private const long Now = 1_800_000_000; // a fixed "today", well past any fixture row

  private readonly string _path = Path.Combine(Path.GetTempPath(), $"scrooge_retention_{Guid.NewGuid():N}.db");
  private readonly SqliteConnection _connection;

  public RetentionTests()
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

  private void Exec(string sql)
  {
    using var cmd = new SqliteCommand(sql, _connection);
    cmd.ExecuteNonQuery();
  }

  private long Scalar(string sql)
  {
    using var cmd = new SqliteCommand(sql, _connection);
    return Convert.ToInt64(cmd.ExecuteScalar());
  }

  private void InsertTransaction(long timestamp, long amount) =>
    Exec($"INSERT INTO transactions (timestamp, direction, source, amount) VALUES ({timestamp}, 'earned', 'retainer_sale', {amount})");

  [Fact]
  public void Transactions_survive_the_sweep_at_any_age()
  {
    InsertTransaction(Now - 91 * Day, 100);    // one day past the old purge line
    InsertTransaction(Now - 400 * Day, 200);   // over a year
    InsertTransaction(Now - 3000 * Day, 300);  // absurdly old - the rule has no horizon
    InsertTransaction(Now - 1 * Day, 400);

    Retention.Run(_connection, Now);
    Retention.Run(_connection, Now); // a second startup changes nothing either

    Assert.Equal(4, Scalar("SELECT COUNT(*) FROM transactions"));
    Assert.Equal(1000, Scalar("SELECT SUM(amount) FROM transactions"));
  }

  [Fact]
  public void Gil_snapshots_past_thirty_days_thin_to_one_per_day_and_recent_ones_stay()
  {
    var oldDay = Now - 40 * Day;
    Exec($"INSERT INTO gil_snapshots (timestamp, player_gil, source) VALUES ({oldDay}, 1, 'pinch_run')");
    Exec($"INSERT INTO gil_snapshots (timestamp, player_gil, source) VALUES ({oldDay + 3600}, 2, 'pinch_run')");
    Exec($"INSERT INTO gil_snapshots (timestamp, player_gil, source) VALUES ({oldDay + 7200}, 3, 'pinch_run')");
    Exec($"INSERT INTO gil_snapshots (timestamp, player_gil, source) VALUES ({Now - Day}, 4, 'pinch_run')");
    Exec($"INSERT INTO gil_snapshots (timestamp, player_gil, source) VALUES ({Now - Day + 3600}, 5, 'pinch_run')");

    var report = Retention.Run(_connection, Now);

    Assert.Equal(2, report.GilSnapshotsThinned);
    Assert.Equal(3, Scalar("SELECT COUNT(*) FROM gil_snapshots"));
    // The survivor of the old day is the newest row of that day.
    Assert.Equal(3, Scalar($"SELECT player_gil FROM gil_snapshots WHERE timestamp < {Now - 30 * Day}"));
  }

  [Fact]
  public void Retainer_snapshots_follow_their_thinned_parent()
  {
    var oldDay = Now - 40 * Day;
    Exec($"INSERT INTO gil_snapshots (id, timestamp, player_gil, source) VALUES (1, {oldDay}, 1, 'pinch_run')");
    Exec($"INSERT INTO gil_snapshots (id, timestamp, player_gil, source) VALUES (2, {oldDay + 3600}, 2, 'pinch_run')");
    Exec("INSERT INTO retainer_snapshots (snapshot_id, retainer_name, gil) VALUES (1, 'Holder', 10)");
    Exec("INSERT INTO retainer_snapshots (snapshot_id, retainer_name, gil) VALUES (2, 'Holder', 20)");

    Retention.Run(_connection, Now);

    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM retainer_snapshots"));
    Assert.Equal(2, Scalar("SELECT snapshot_id FROM retainer_snapshots"));
  }

  [Fact]
  public void Market_snapshots_past_thirty_days_thin_to_one_per_day()
  {
    var oldDay = Now - 40 * Day;
    Exec($"INSERT INTO market_snapshots (timestamp, item_count, total_listing_value, avg_listing_age_days, source) VALUES ({oldDay}, 1, 1, 0, 'full')");
    Exec($"INSERT INTO market_snapshots (timestamp, item_count, total_listing_value, avg_listing_age_days, source) VALUES ({oldDay + 3600}, 2, 2, 0, 'full')");

    var report = Retention.Run(_connection, Now);

    Assert.Equal(1, report.MarketSnapshotsThinned);
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM market_snapshots"));
  }

  [Fact]
  public void Empty_database_sweeps_clean()
  {
    var report = Retention.Run(_connection, Now);
    Assert.Equal(new RetentionReport(0, 0, 0, 0), report);
  }
}
