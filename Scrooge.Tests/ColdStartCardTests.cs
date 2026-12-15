using Microsoft.Data.Sqlite;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Pins the 3-line cold-start guidance card and the SQLite predicate that hides
/// it permanently once the first retainer scan lands in <c>market_snapshots</c>.
/// </summary>
public class ColdStartCardTests
{
  [Fact]
  public void ShouldShow_ReturnsTrueOnlyWhenNoRetainerScanExists()
  {
    Assert.True(ColdStartCard.ShouldShow(hasRetainerScan: false));
    Assert.False(ColdStartCard.ShouldShow(hasRetainerScan: true));
  }

  [Fact]
  public void CopyLines_MatchExactThreeColdStartSentences()
  {
    Assert.Equal("Start at a summoning bell.", ColdStartCard.Line1);
    Assert.Equal(
      "Scrooge will read your retainers and bags, then show you every decision before anything lists, desynths, or sells.",
      ColdStartCard.Line2);
    Assert.Equal("Nothing changes on the market board until you confirm.", ColdStartCard.Line3);
  }

  [Fact]
  public void HasAnyRetainerScan_IgnoresGilSnapshots_FlipsPermanentlyAfterMarketSnapshot()
  {
    using var conn = new SqliteConnection("Data Source=:memory:");
    conn.Open();
    GilStorageBootstrap.Run(conn, FakeClock.AtUnix(1_700_000_000));

    Assert.False(ColdStartCard.HasAnyRetainerScan(conn));
    Assert.True(ColdStartCard.ShouldShow(ColdStartCard.HasAnyRetainerScan(conn)));

    // Zone-change and wallet snapshots in gil_snapshots never count as a retainer scan.
    using (var gilCmd = new SqliteCommand(
      @"INSERT INTO gil_snapshots (timestamp, player_gil, source)
        VALUES (1700000100, 123456, 'zone_change'),
               (1700000200, 123456, 'logout');", conn))
      gilCmd.ExecuteNonQuery();

    Assert.False(ColdStartCard.HasAnyRetainerScan(conn));
    Assert.True(ColdStartCard.ShouldShow(ColdStartCard.HasAnyRetainerScan(conn)));

    // One retainer scan row in market_snapshots flips the predicate permanently to true.
    using (var scanCmd = new SqliteCommand(
      @"INSERT INTO market_snapshots (timestamp, item_count, total_listing_value, avg_listing_age_days, source)
        VALUES (1700000300, 1, 5000, 0, 'full');", conn))
      scanCmd.ExecuteNonQuery();

    Assert.True(ColdStartCard.HasAnyRetainerScan(conn));
    Assert.False(ColdStartCard.ShouldShow(ColdStartCard.HasAnyRetainerScan(conn)));
  }

  [Fact]
  public void HasAnyRetainerScan_ReturnsFalse_WhenConnectionNullOrMissingTable()
  {
    Assert.False(ColdStartCard.HasAnyRetainerScan(null));

    using var empty = new SqliteConnection("Data Source=:memory:");
    empty.Open();
    Assert.False(ColdStartCard.HasAnyRetainerScan(empty));
  }
}
