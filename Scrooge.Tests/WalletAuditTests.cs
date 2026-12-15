using System;
using System.IO;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Scrooge.Tests;

/// <summary>Every wallet move is owed a book row within ten seconds, and every wallet-side book row is owed a move.</summary>
public class WalletAuditTests : IDisposable
{
  private const long Now = 1_800_000_000;
  private readonly string _path = Path.Combine(Path.GetTempPath(), $"scrooge_wallet_{Guid.NewGuid():N}.db");
  private readonly SqliteConnection _connection;

  public WalletAuditTests()
  {
    _connection = new SqliteConnection($"Data Source={_path}");
    _connection.Open();
    GilStorageBootstrap.Run(_connection, new SystemClock());
    // V60 floored the audit at the test's own run time; these cases read all time unless they set a floor.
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
  private void Move(long ts, long from, long to) =>
    Exec($"INSERT INTO gil_witness (ts, old_gil, new_gil, delta, territory, flags, addons, last_line) VALUES ({ts}, {from}, {to}, {to - from}, 129, 'NormalConditions', 'Repair', '[57] 1 item repaired.')");
  private void Book(long ts, string direction, string source, long amount, int pending = 0) =>
    Exec($"INSERT INTO transactions (timestamp, direction, source, amount, is_pending) VALUES ({ts}, '{direction}', '{source}', {amount}, {pending})");
  private void Floor(long since) => AuditFloorSchema.SetFloor(_connection, AuditFloorSchema.Wallet, since);

  [Fact]
  public void The_floor_closes_earlier_rows_on_both_sides()
  {
    // The closed set: an unbooked move, an unbacked net row, and a pair that agreed - all before the floor.
    Move(Now - 9_000, 1000, 893);
    Book(Now - 8_000, "earned", "duty_reward", 5_550);
    Move(Now - 7_000, 893, 517); Book(Now - 7_000, "spent", "teleport", 376);
    Floor(Now - 1_000);
    // The open set: one agreeing pair, one unbooked move, one unbacked row.
    Move(Now - 500, 517, 494);   Book(Now - 500, "spent", "mb_purchase", 23);
    Move(Now - 400, 494, 387);
    Book(Now - 300, "spent", "repair", 245);

    var audit = WalletAudit.Read(_connection);

    Assert.Equal(2, audit.Changes);
    Assert.Equal(-130, audit.NetGil);
    Assert.Equal((1L, 107L, 1L), (audit.Unexplained, audit.UnexplainedGil, audit.Unwitnessed));
    Assert.Equal(Now - 1_000, audit.Since);
  }

  [Fact]
  public void A_pre_floor_book_row_never_explains_a_post_floor_move()
  {
    Book(Now - 1_005, "spent", "teleport", 376);
    Floor(Now - 1_000);
    Move(Now - 998, 1000, 624);

    var audit = WalletAudit.Read(_connection);

    Assert.Equal((1L, 0L), (audit.Unexplained, audit.Unwitnessed));
  }

  [Fact]
  public void The_span_starts_at_the_floor_and_reads_zero_zero_with_nothing_after_it()
  {
    Move(Now - 90 * 86400, 1000, 893);
    Book(Now - 80 * 86400, "earned", "duty_reward", 5_550);
    Floor(Now - 3 * 86400);

    var audit = WalletAudit.Read(_connection);

    Assert.Equal("0 wallet changes over 3d (net 0) | unexplained 0 | book rows without a wallet move 0", audit.Line(Now));
  }

  [Fact]
  public void No_floor_reads_all_time()
  {
    Move(Now - 90 * 86400, 1000, 893);
    Move(Now - 500, 893, 517);   Book(Now - 500, "spent", "teleport", 376);

    var audit = WalletAudit.Read(_connection);

    Assert.Null(AuditFloorSchema.Floor(_connection, AuditFloorSchema.Wallet));
    Assert.Equal((2L, 1L), (audit.Changes, audit.Unexplained));
    Assert.Equal(Now - 90 * 86400, audit.Since);
  }

  [Fact]
  public void A_database_below_v60_has_no_floor_and_reads_all_time()
  {
    Exec("DROP TABLE audit_floors");
    Move(Now - 500, 1000, 893);

    Assert.Null(AuditFloorSchema.Floor(_connection, AuditFloorSchema.Wallet));
    Assert.Equal((1L, 1L), (WalletAudit.Read(_connection).Changes, WalletAudit.Read(_connection).Unexplained));
  }

  [Fact]
  public void Empty_witness_says_so()
  {
    Book(Now, "spent", "teleport", 376);
    var audit = WalletAudit.Read(_connection);
    Assert.Null(audit.Since);
    Assert.Equal("no wallet changes witnessed yet", audit.Line(Now));
  }

  [Fact]
  public void Agreement_reads_zero_zero()
  {
    Move(Now - 500, 1000, 624);  Book(Now - 499, "spent", "teleport", 376);          // one second later, same amount
    Move(Now - 400, 624, 601);   Book(Now - 400, "spent", "mb_purchase", 23);
    Move(Now - 300, 601, 10601); Book(Now - 295, "earned", "retainer_transfer", 10000); // moves are wallet-side too

    var audit = WalletAudit.Read(_connection);

    Assert.Equal(3, audit.Changes);
    Assert.Equal(9601, audit.NetGil);
    Assert.Equal(0, audit.Unexplained);
    Assert.Equal(0, audit.Unwitnessed);
    Assert.Equal("3 wallet changes over today (net +9,601) | unexplained 0 | book rows without a wallet move 0", audit.Line(Now));
  }

  [Fact]
  public void Dropped_captures_and_unbacked_claims_are_both_counted()
  {
    Move(Now - 500, 1000, 893);                                  // the 107-gil fang nobody booked: unexplained
    Move(Now - 400, 893, 493);   Book(Now - 400, "spent", "repair", 400);
    Book(Now - 300, "spent", "teleport", 752);                   // a claim the wallet never backed
    Book(Now - 200, "earned", "retainer_sale", 5000);            // retainer gil - not the wallet's business
    Book(Now - 100, "spent", "phantom_read", 13_000_000);        // never gil moving
    Book(Now - 50, "spent", "mb_purchase", 9, pending: 1);       // pending is not a claim yet
    Book(Now - 999_999, "spent", "teleport", 303);               // before the witness span: not judged

    var audit = WalletAudit.Read(_connection);

    Assert.Equal(1, audit.Unexplained);
    Assert.Equal(107, audit.UnexplainedGil);
    Assert.Equal(1, audit.Unwitnessed);
    Assert.Contains("| unexplained 1 rows / 107 gil | book rows without a wallet move 1", audit.Line(Now));
  }
}
