using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// V60: audit_floors - where a sitrep audit starts counting. One row per audit, keyed by
/// its name, holding the unix second the audit's set opens at; everything before it is a
/// closed set, kept in its tables and excluded from judgment so the <c>wallet</c>
/// line counts from the floor forward. Like <c>catchall_legacy</c>, a closed set
/// is not a status. The floor is written by the migration on its own clock, never a literal
/// date, so every install closes its own history at the moment it climbs.
///
/// <para>Dalamud-free, linked into Scrooge.Tests. GilStorageBootstrap owns the version gate
/// and the logging; this class owns the statements. CREATE ... IF NOT EXISTS and INSERT OR
/// IGNORE: re-running moves nothing.</para>
/// </summary>
internal static class AuditFloorSchema
{
  /// <summary>The floor the sitrep <c>wallet</c> line (<see cref="WalletAudit"/>) reads.</summary>
  internal const string Wallet = "wallet";

  /// <summary>Creates the table.</summary>
  internal static void ApplyV60(SqliteConnection connection)
  {
    using var cmd = new SqliteCommand(
      @"CREATE TABLE IF NOT EXISTS audit_floors (
          audit TEXT    PRIMARY KEY,
          since INTEGER NOT NULL   -- unix seconds; the audit judges rows at or after it
        );",
      connection);
    cmd.ExecuteNonQuery();
  }

  /// <summary>Records an audit's floor; an audit that already has one keeps it. True when this call wrote the row.</summary>
  internal static bool SetFloor(SqliteConnection connection, string audit, long since)
  {
    using var cmd = new SqliteCommand("INSERT OR IGNORE INTO audit_floors (audit, since) VALUES (@audit, @since);", connection);
    cmd.Parameters.AddWithValue("@audit", audit);
    cmd.Parameters.AddWithValue("@since", since);
    return cmd.ExecuteNonQuery() == 1;
  }

  /// <summary>
  /// An audit's floor, or null when it has none - including a database whose ladder has not
  /// reached V60 yet, where the audit reads all time as it did before the floor existed.
  /// </summary>
  internal static long? Floor(SqliteConnection connection, string audit)
  {
    if (!SchemaGuards.TableExists(connection, "audit_floors")) return null;
    using var cmd = new SqliteCommand("SELECT since FROM audit_floors WHERE audit = @audit;", connection);
    cmd.Parameters.AddWithValue("@audit", audit);
    return cmd.ExecuteScalar() is long since ? since : null;
  }
}
