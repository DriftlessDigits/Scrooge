using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// V32: <c>contest_receipts</c> - records every player verdict on a standing listing
/// contest (<c>upheld</c>, <c>overruled</c>, or <c>dismissed</c>) against its flag class
/// so flag calibration can be audited directly. Receipts grade decisions without
/// auto-tuning or feeding back into the bag exit model. Append-only and Dalamud-free.
/// </summary>
internal static class ContestReceiptSchema
{
  internal static void ApplyV32(SqliteConnection connection)
  {
    using var cmd = new SqliteCommand(@"
      CREATE TABLE IF NOT EXISTS contest_receipts (
        id                  INTEGER PRIMARY KEY AUTOINCREMENT,
        raised_at           INTEGER NOT NULL DEFAULT 0,  -- 0 = fresh this pinch (no held flag behind it)
        verdict_at          INTEGER NOT NULL,
        item_id             INTEGER NOT NULL,
        is_hq               INTEGER NOT NULL DEFAULT 0,
        retainer_name       TEXT    NOT NULL DEFAULT '',
        reason              TEXT    NOT NULL,            -- the flag class: a StandingFlag.Reason, or a PricingResult name for fresh rows
        proposal            TEXT    NOT NULL DEFAULT '', -- the router's proposed verb at verdict time
        verdict             TEXT    NOT NULL,            -- 'upheld' | 'overruled' | 'dismissed'
        answer              TEXT    NOT NULL DEFAULT '', -- the verb the player chose ('' on a dismissal)
        -- The evidence snapshot the verdict was rendered against (nullable: not
        -- every path holds every fact, and a receipt must never invent one).
        listing_price       INTEGER,
        cheapest_competitor INTEGER,
        sale_count          INTEGER,
        latest_sale_at      INTEGER
      );
      CREATE INDEX IF NOT EXISTS idx_contest_receipts_reason
        ON contest_receipts (reason, verdict);", connection);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// V38: adds <c>doubt_branch</c> to <c>contest_receipts</c> and indexes <c>(doubt_branch, verdict)</c>
  /// so Defer verdicts can be graded per doubt branch.
  ///
  /// <para>NULL and empty string mean no branch applied (legacy rows or non-doubt contests)
  /// and are filtered out by readers rather than grouped into a synthetic bucket.
  /// Values come from the stable keys in <see cref="DeferPlan"/> (<c>dead_heat</c>,
  /// <c>no_tape</c>, <c>unconvictable_hq</c>, <c>mixed_tier</c>). Idempotent via column guard.</para>
  /// </summary>
  internal static void ApplyV38(SqliteConnection connection)
  {
    if (!SchemaGuards.TableExists(connection, "contest_receipts")) return; // V32 creates the table before this runs

    SchemaGuards.EnsureColumns(connection, "contest_receipts", "doubt_branch TEXT");

    using var idx = new SqliteCommand(@"
      CREATE INDEX IF NOT EXISTS idx_contest_receipts_doubt
        ON contest_receipts (doubt_branch, verdict);", connection);
    idx.ExecuteNonQuery();
  }

  /// <summary>
  /// V38 data migration: rewrites legacy <c>'Watch'</c> verdict names in
  /// <c>routing_overrides</c> to <c>'Defer'</c> while preserving verdicts, items, and timestamps.
  /// Idempotent.
  /// </summary>
  internal static void MigrateWatchVerdictNames(SqliteConnection connection)
  {
    if (!SchemaGuards.TableExists(connection, "routing_overrides")) return;

    using var cmd = new SqliteCommand(
      "UPDATE routing_overrides SET router_verdict = 'Defer' WHERE router_verdict = 'Watch';", connection);
    cmd.ExecuteNonQuery();
  }
}
