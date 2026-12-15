using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Scrooge.Tests;

/// <summary>The sitrep's field-fire list: classes with rows are seen, the rest read never.</summary>
public class CaptureCoverageTests : IDisposable
{
  private const long Now = 1_800_000_000;
  private readonly string _path = Path.Combine(Path.GetTempPath(), $"scrooge_coverage_{Guid.NewGuid():N}.db");
  private readonly SqliteConnection _connection;

  public CaptureCoverageTests()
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

  private void Insert(string source, long ts) =>
    new SqliteCommand($"INSERT INTO transactions (timestamp, direction, source, amount) VALUES ({ts}, 'earned', '{source}', 10)", _connection).ExecuteNonQuery();

  [Fact]
  public void Every_known_class_is_listed_once_and_unknown_sources_are_flagged()
  {
    Insert("retainer_sale", Now - 7200);
    Insert("retainer_sale", Now - 60);
    Insert("mystery", Now - 10);

    var coverage = CaptureCoverage.Read(_connection);

    Assert.Equal(GilSources.Known.Count + 1, coverage.Classes.Count);
    var sale = coverage.Classes.Single(c => c.Source == "retainer_sale");
    Assert.Equal(2, sale.Rows);
    Assert.Equal(Now - 60, sale.LastTs);
    Assert.Contains(coverage.Classes, c => c.Source == "mystery?" && c.Rows == 1);
    Assert.Equal(0, coverage.Classes.Single(c => c.Source == "teleport").Rows);
  }

  [Fact]
  public void Line_names_the_seen_with_age_and_the_never_by_class()
  {
    Insert("retainer_sale", Now - 7200);
    Insert("duty_reward", Now - 3 * 86400);

    var line = CaptureCoverage.Read(_connection).Line(Now);

    Assert.Contains("retainer_sale 1 (2h ago)", line);
    Assert.Contains("duty_reward 1 (3d ago)", line);
    Assert.Contains("| never: ", line);
    Assert.Contains("teleport", line[line.IndexOf("never")..]);
    Assert.DoesNotContain("retainer_sale", line[line.IndexOf("never")..]);
  }

  [Fact]
  public void Legacy_rows_print_nowhere_on_the_line()
  {
    Insert("catchall_legacy", Now - 86400);
    Insert("catchall_legacy", Now - 86400);

    var line = CaptureCoverage.Read(_connection).Line(Now);

    Assert.DoesNotContain("unwitnessed", line); // a closed set never changes; a static number is noise (19:10 ruling)
    Assert.EndsWith("| catchall is zero", line);
    Assert.DoesNotContain("catchall_legacy", line);
    Assert.DoesNotContain("catchall,", line); // the queue is not a class to prove (19:06 sitrep receipt)
  }

  [Fact]
  public void Empty_book_reads_never_for_everything()
  {
    var line = CaptureCoverage.Read(_connection).Line(Now);
    Assert.StartsWith("seen:  | never: ", line);
    Assert.EndsWith("| catchall is zero", line);
    foreach (var s in GilSources.Known.Where(s => s != GilSources.CatchallLegacy && s != "catchall" && s != GilSources.PhantomRead)) Assert.Contains(s, line);
    Assert.DoesNotContain("phantom_read", line); // closed class, count cannot move (19:40 ruling)
    Assert.DoesNotContain("catchall_legacy", line);
    Assert.DoesNotContain("catchall,", line); // never-list never names the queue
  }
}
