using System;
using System.IO;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Scrooge.Tests;

/// <summary>The book audited against the raw retainer-history feed: dropped and invented both read zero when they agree.</summary>
public class SaleAuditTests : IDisposable
{
  private const long Now = 1_800_000_000;
  private readonly string _path = Path.Combine(Path.GetTempPath(), $"scrooge_audit_{Guid.NewGuid():N}.db");
  private readonly SqliteConnection _connection;

  public SaleAuditTests()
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

  private void Exec(string sql) => new SqliteCommand(sql, _connection).ExecuteNonQuery();
  private void Witness(long ts, uint item, int qty, long gil, int rep = 0, string retainer = "R") =>
    Exec($"INSERT INTO sale_witness (received_at, sale_ts, item_id, is_hq, quantity, total_gil, buyer, retainer_seen, repeat_no) VALUES ({ts}, {ts}, {item}, 0, {qty}, {gil}, 'B', '{retainer}', {rep})");
  private void Book(long ts, uint item, int qty, long gil, int pending = 0, string retainer = "R") =>
    Exec($"INSERT INTO transactions (timestamp, direction, source, amount, item_id, is_hq, quantity, retainer_name, is_pending) VALUES ({ts}, 'earned', 'retainer_sale', {gil}, {item}, 0, {qty}, '{retainer}', {pending})");

  [Fact]
  public void Empty_witness_says_so()
  {
    Book(Now - 100, 1, 1, 10);
    var audit = SaleAudit.Read(_connection);
    Assert.Null(audit.WitnessSince);
    Assert.Equal("no retainer-history packets witnessed yet", audit.Line(Now));
  }

  [Fact]
  public void Agreement_reads_matched_and_zero_zero()
  {
    Witness(Now - 500, 1, 1, 10); Book(Now - 500, 1, 1, 10);
    Witness(Now - 400, 2, 2, 947); Book(Now - 400, 2, 2, 947);

    var audit = SaleAudit.Read(_connection);

    Assert.Equal(2, audit.WitnessRows);
    Assert.Equal(2, audit.Matched);
    Assert.Equal(0, audit.WitnessOnly);
    Assert.Equal(0, audit.BookOnly);
    Assert.Equal("2 raw sales over today, 2 on the book | book matches the feed", audit.Line(Now));
  }

  [Fact]
  public void A_dropped_sale_and_an_invented_sale_are_both_counted()
  {
    Witness(Now - 500, 1, 1, 474); Book(Now - 500, 1, 1, 474);
    Witness(Now - 500, 1, 2, 947);                       // the second stack the old dedupe skipped: dropped
    Book(Now - 300, 3, 1, 5000);                         // a book row no packet ever carried: invented
    Book(Now - 200, 4, 1, 7, pending: 1);                // pending chat rows are not the book's claim yet
    Book(Now - 999_999, 5, 1, 1);                        // before the witness span: not judged

    var audit = SaleAudit.Read(_connection);

    Assert.Equal(1, audit.Matched);
    Assert.Equal(1, audit.WitnessOnly);
    Assert.Equal(1, audit.BookOnly);
    Assert.Contains("| dropped 1 | invented 1", audit.Line(Now));
  }

  /// <summary>09-05 live: one retainer's history opened, five others' book sales in the same days read "invented 55".</summary>
  [Fact]
  public void Another_retainers_sales_are_not_invented_until_its_own_packet_speaks()
  {
    Witness(Now - 500, 1, 1, 10, retainer: "RetainerA"); Book(Now - 500, 1, 1, 10, retainer: "RetainerA");
    Book(Now - 400, 2, 1, 950, retainer: "Ktai");                                   // no Ktai packet yet: not judged
    Book(Now - 300, 3, 1, 7, retainer: "");                                          // blank name never gets a packet: not judged

    Assert.Equal(0, SaleAudit.Read(_connection).BookOnly);

    Witness(Now - 200, 4, 1, 20, retainer: "Ktai"); Book(Now - 200, 4, 1, 20, retainer: "Ktai");
    Book(Now - 100, 5, 1, 30, retainer: "Ktai");                                    // inside Ktai's span, no witness: invented

    var audit = SaleAudit.Read(_connection);

    Assert.Equal(1, audit.BookOnly);
    Assert.Equal(2, audit.Matched);
  }
}
