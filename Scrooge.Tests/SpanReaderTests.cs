using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The readers sum rows, so a duty booked as one row per change reads the same total as one
/// net row would (gil capture seam ruling 9): the Today line and the Earned vs Spent split
/// add the rows up, and the wallet audit, which joins one book row to one wallet change,
/// matches each per-change row to its change and leaves nothing unexplained or unwitnessed.
/// The rows are the four real duty changes from the span replay fixture (1,250 + 1,250 +
/// 1,250 + 1,800 = 5,550, the old net row's amount).
/// </summary>
public class SpanReaderTests : IDisposable
{
  private readonly string _path = Path.Combine(Path.GetTempPath(), $"scrooge_span_{Guid.NewGuid():N}.db");
  private readonly SqliteConnection _connection;

  public SpanReaderTests()
  {
    _connection = new SqliteConnection($"Data Source={_path}");
    _connection.Open();
    GilStorageBootstrap.Run(_connection, new SystemClock());
    // The fixture rows are real pre-seam history, older than the floor V60 just wrote; this file reads the audit over all time.
    Exec("DELETE FROM audit_floors");
  }

  public void Dispose()
  {
    _connection.Dispose();
    SqliteConnection.ClearAllPools();
    try { File.Delete(_path); } catch { /* temp file */ }
    GC.SuppressFinalize(this);
  }

  private void Exec(string sql) => new SqliteCommand(sql, _connection).ExecuteNonQuery();

  private void Witness(SpanReplayTests.WitnessRow r) =>
    Exec($"INSERT INTO gil_witness (ts, old_gil, new_gil, delta, territory, flags, addons, last_line) VALUES ({r.Ts}, {r.OldGil}, {r.NewGil}, {r.Delta}, {r.Territory}, '', '', '')");

  private void Book(long ts, long amount, string itemName) =>
    Exec($"INSERT INTO transactions (timestamp, direction, source, amount, item_name, is_pending) VALUES ({ts}, 'earned', '{GilSources.DutyReward}', {amount}, '{itemName.Replace("'", "''")}', 0)");

  private static long Midnight => SpanReplayTests.Rows.DutySpanRows.Min(r => r.Ts) - 3600;

  private void BookPerChange()
  {
    foreach (var r in SpanReplayTests.Rows.DutySpanRows)
    {
      Witness(r);
      Book(r.Ts, r.Delta, SpanReplayTests.Rows.DutySpanBook.ItemName);
    }
  }

  [Fact]
  public void The_today_line_sums_a_duty_booked_one_row_per_change()
  {
    BookPerChange();

    var today = TodayNet.Read(_connection, Midnight);

    Assert.Equal(5_550, today.Net);
    Assert.Equal(4, today.Rows);
    Assert.Equal(SpanReplayTests.Rows.DutySpanBook.Amount, today.Net);
  }

  [Fact]
  public void Earned_vs_spent_folds_a_duty_booked_one_row_per_change_into_one_line()
  {
    var split = GilSources.SplitRows(SpanReplayTests.Rows.DutySpanRows
      .Select(r => ("earned", GilSources.DutyReward, r.Delta, 1))
      .GroupBy(r => (r.Item1, r.Item2))
      .Select(g => (g.Key.Item1, g.Key.Item2, g.Sum(r => r.Delta), g.Count())));

    var line = Assert.Single(split.Earned);
    Assert.Equal((GilSources.DutyReward, 5_550L, 4), (line.Source, line.Total, line.Count));
    Assert.Empty(split.Spent);
  }

  [Fact]
  public void The_wallet_audit_matches_every_change_inside_a_duty_booked_one_row_per_change()
  {
    BookPerChange();

    var audit = WalletAudit.Read(_connection);

    Assert.Equal((4L, 0L, 0L), (audit.Changes, audit.Unexplained, audit.Unwitnessed));
  }

  [Fact]
  public void The_wallet_audit_flagged_the_old_net_duty_row_as_unbacked_and_its_changes_as_unexplained()
  {
    foreach (var r in SpanReplayTests.Rows.DutySpanRows) Witness(r);
    var net = SpanReplayTests.Rows.DutySpanBook;
    Book(net.Timestamp, net.Amount, net.ItemName);

    var audit = WalletAudit.Read(_connection);

    Assert.Equal((4L, 1L), (audit.Unexplained, audit.Unwitnessed));
  }
}
