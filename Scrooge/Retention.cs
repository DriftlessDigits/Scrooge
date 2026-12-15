using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>What one startup sweep removed, so the caller can log it and a test can pin it.</summary>
internal readonly record struct RetentionReport(int GilSnapshotsThinned, int MarketSnapshotsThinned, int DecisionsDropped, int RoundsDropped);

/// <summary>
/// Startup database retention sweep. Dalamud-free so retention rules are unit-tested
/// directly against real SQLite files.
///
/// <para>The <c>transactions</c> table is the permanent income book and is never
/// pruned. Only sample series and caches are thinned or expired:</para>
/// <list type="bullet">
/// <item>Gil snapshots older than 30 days thin to one per day (child retainer
/// snapshots first so foreign keys stay valid).</item>
/// <item>Market snapshots older than 30 days thin to one per day.</item>
/// <item>Banked recon decisions older than 90 days drop.</item>
/// <item>Round headers older than 90 days drop with any attached transcript rows.</item>
/// </list>
/// Every other table is append-only.
/// </summary>
internal static class Retention
{
  internal static RetentionReport Run(SqliteConnection connection, long nowUnix)
  {
    var ninetyDays = Durations.DaysAgo(nowUnix, 90);
    var thirtyDays = Durations.DaysAgo(nowUnix, 30);

    // Thin old gil snapshots: keep one per day for entries older than 30 days.
    const string thinFilter = @"timestamp < @cutoff
      AND id NOT IN (
        SELECT MAX(id) FROM gil_snapshots
        WHERE timestamp < @cutoff
        GROUP BY DATE(timestamp, 'unixepoch')
      )";

    Exec(connection,
      $@"DELETE FROM retainer_snapshots
      WHERE snapshot_id IN (SELECT id FROM gil_snapshots WHERE {thinFilter})",
      thirtyDays);

    var gilThinned = Exec(connection,
      $"DELETE FROM gil_snapshots WHERE {thinFilter}",
      thirtyDays);

    var marketThinned = Exec(connection,
      @"DELETE FROM market_snapshots
      WHERE timestamp < @cutoff
      AND id NOT IN (
        SELECT MAX(id) FROM market_snapshots
        WHERE timestamp < @cutoff
        GROUP BY DATE(timestamp, 'unixepoch')
      )",
      thirtyDays);

    var decisionsDropped = DecisionCacheSchema.PruneStale(connection, ninetyDays);
    var roundsDropped = RoundLogSchema.PruneOldRuns(connection, ninetyDays);

    return new RetentionReport(gilThinned, marketThinned, decisionsDropped, roundsDropped);
  }

  private static int Exec(SqliteConnection connection, string sql, long cutoff)
  {
    using var cmd = new SqliteCommand(sql, connection);
    cmd.Parameters.AddWithValue("@cutoff", cutoff);
    return cmd.ExecuteNonQuery();
  }
}
