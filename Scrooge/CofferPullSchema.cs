using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// V43: <c>coffer_pulls</c> - records Materiel Container 3.0/4.0 openings (which container
/// was opened and what mount or minion dropped) so seal-to-gil valuation can weigh
/// coffer pulls alongside venture tokens.
///
/// <para>No seal-cost column is stored per row because the quartermaster cost is a fixed
/// vendor constant rather than a property of the pull. Dalamud-free and linked into
/// <c>Scrooge.Tests</c>; <see cref="GilStorageBootstrap"/> owns versioning and logging.</para>
/// </summary>
internal static class CofferPullSchema
{
  internal static void ApplyV43(SqliteConnection connection)
  {
    string[] statements =
    [
      @"CREATE TABLE IF NOT EXISTS coffer_pulls (
          id                INTEGER PRIMARY KEY AUTOINCREMENT,
          opened_at         INTEGER NOT NULL,   -- unix seconds
          container_item_id INTEGER NOT NULL,   -- which Materiel Container was opened
          pulled_item_id    INTEGER NOT NULL,
          quantity          INTEGER NOT NULL,
          is_hq             INTEGER NOT NULL DEFAULT 0
        );",
      // Every read this table will ever serve is "the last N days of pulls" - the
      // window is the access pattern, so the index is on the window's column.
      "CREATE INDEX IF NOT EXISTS ix_coffer_pulls_opened ON coffer_pulls(opened_at DESC);",
    ];

    foreach (var sql in statements)
    {
      using var cmd = new SqliteCommand(sql, connection);
      cmd.ExecuteNonQuery();
    }
  }

  /// <summary>
  /// V49: adds <c>kept_at</c> (unix seconds, NULL when not kept) to record when the player
  /// claimed a mount or minion instead of selling it, preventing un-sold collection items
  /// from reading as zero-value pulls.
  /// </summary>
  internal static void ApplyV49(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, "coffer_pulls", "kept_at INTEGER");
}
