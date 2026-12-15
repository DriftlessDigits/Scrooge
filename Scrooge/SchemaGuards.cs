using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// Centralized SQLite schema inspection and column-guard helpers. Because SQLite lacks
/// <c>ADD COLUMN IF NOT EXISTS</c>, idempotent migrations inspect <c>PRAGMA table_info</c>
/// here before issuing <c>ALTER TABLE</c>.
///
/// <para>Dalamud-free by construction (a connection and strings, nothing else), so
/// schema files that depend on it stay linked-source testable.</para>
/// </summary>
internal static class SchemaGuards
{
  /// <summary>True when the named table exists in the connected database.</summary>
  internal static bool TableExists(SqliteConnection connection, string table)
  {
    using var cmd = new SqliteCommand(
      "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name;", connection);
    cmd.Parameters.AddWithValue("@name", table);
    return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
  }

  /// <summary>Executes <paramref name="sql"/> and returns the scalar as Int64, defaulting null/DBNull to 0.</summary>
  internal static long Scalar(SqliteConnection connection, string sql)
  {
    using var cmd = new SqliteCommand(sql, connection);
    var result = cmd.ExecuteScalar();
    return result is null or DBNull ? 0L : Convert.ToInt64(result);
  }

  /// <summary>Lists all user table names in <paramref name="connection"/>, excluding internal SQLite tables.</summary>
  internal static List<string> UserTables(SqliteConnection connection)
  {
    var tables = new List<string>();
    using var cmd = new SqliteCommand(
      "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'", connection);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
      tables.Add(reader.GetString(0));
    return tables;
  }

  /// <summary>
  /// The table's column names, case-insensitively. A missing table reads as an
  /// empty set rather than throwing - "nothing to widen" is the honest answer for
  /// a bare test DB, and it is the answer every caller here wants.
  /// </summary>
  internal static HashSet<string> Columns(SqliteConnection connection, string table)
  {
    var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    using (var info = new SqliteCommand($"PRAGMA table_info({table});", connection))
    using (var reader = info.ExecuteReader())
      while (reader.Read())
        columns.Add(reader.GetString(1));
    return columns;
  }

  /// <summary>
  /// Adds each column that is not already there, in order. Each entry is the DDL
  /// the ALTER takes verbatim ("band_low_ratio REAL"); the name is its first word.
  ///
  /// <para>A table with no columns is a table that does not exist, and this is a
  /// clean no-op on it - the birth migration creates the table before any widening
  /// runs, so an empty read means there is nothing to widen, never that a column
  /// is missing.</para>
  /// </summary>
  internal static void EnsureColumns(SqliteConnection connection, string table, params string[] columnDdl)
  {
    var existing = Columns(connection, table);
    if (existing.Count == 0) return;

    foreach (var ddl in columnDdl)
    {
      var name = ddl.Split(' ')[0];
      if (existing.Contains(name)) continue;
      using var alter = new SqliteCommand($"ALTER TABLE {table} ADD COLUMN {ddl};", connection);
      alter.ExecuteNonQuery();
    }
  }

  /// <summary>
  /// Drops each named column that is still there, in order - the retirement
  /// mirror of <see cref="EnsureColumns"/>. A missing table or an already
  /// dropped column is a clean no-op, so a rung built on this re-runs safely.
  /// SQLite's DROP COLUMN (3.35+) refuses a column that an index, constraint,
  /// view or trigger still names; the caller owes that check.
  /// </summary>
  internal static void DropColumns(SqliteConnection connection, string table, params string[] columns)
  {
    var existing = Columns(connection, table);
    foreach (var column in columns)
    {
      if (!existing.Contains(column)) continue;
      using var alter = new SqliteCommand($"ALTER TABLE {table} DROP COLUMN {column};", connection);
      alter.ExecuteNonQuery();
    }
  }
}
