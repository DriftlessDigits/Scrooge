using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// V20 routing-receipt DDL, extracted Dalamud-free for linked-source migration tests.
///
/// <c>routing_receipts</c> records one row per routing decision with the alternative
/// scores at decision time (counterfactual comparison across exits), the seal-rate and
/// venture context, and the evidence phase (community vs world). <c>executed_action</c>
/// stays null until an executor fires; <c>player_overrode</c> flips on a ruling.
///
/// <para><c>venture_stock</c> is a scoring operand (read by the seal S-curve), whereas
/// <c>weekly_burn</c> is diagnostic context only. <c>melt_grade</c> and
/// <c>skillup_color</c> (V44) distinguish measured yield values from band estimates
/// and skillup overrides.</para>
///
/// Every statement is <c>CREATE ... IF NOT EXISTS</c> so re-applying is idempotent.
///
/// <para>V22 adds <c>effective_seal_rate</c> and <c>seal_discounted</c> so discounted
/// turn-in rates from <see cref="SealRunway"/> are preserved directly rather than
/// reconstructed from <c>seal_rate</c>; pre-V22 rows keep 0 and 0.</para>
/// </summary>
internal static class RoutingReceiptSchema
{
  /// <summary>Creates the routing_receipts table and its indexes (idempotent).</summary>
  internal static void ApplyV20(SqliteConnection connection)
  {
    using var cmd = new SqliteCommand(
      @"CREATE TABLE IF NOT EXISTS routing_receipts (
          id                  INTEGER PRIMARY KEY AUTOINCREMENT,
          created_at          INTEGER NOT NULL,
          item_id             INTEGER NOT NULL,
          is_hq               INTEGER NOT NULL DEFAULT 0,
          ilvl                INTEGER NOT NULL DEFAULT 0,
          exit                TEXT NOT NULL,
          reason              TEXT NOT NULL DEFAULT '',
          is_review           INTEGER NOT NULL DEFAULT 0,
          confidence_tier     TEXT NOT NULL DEFAULT '',
          player_overrode     INTEGER NOT NULL DEFAULT 0,
          executed_action     TEXT,
          list_score          INTEGER,
          gc_score            INTEGER,
          melt_score          INTEGER,
          vendor_score        INTEGER,
          seal_rate           INTEGER NOT NULL DEFAULT 0,
          seal_rate_empirical INTEGER NOT NULL DEFAULT 0,
          venture_stock       INTEGER,
          weekly_burn         INTEGER,
          evidence_phase      TEXT NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS ix_routing_receipts_item
          ON routing_receipts(item_id, is_hq, created_at DESC);
        CREATE INDEX IF NOT EXISTS ix_routing_receipts_exit
          ON routing_receipts(exit, created_at DESC);
        CREATE INDEX IF NOT EXISTS ix_routing_receipts_unexecuted
          ON routing_receipts(item_id, is_hq) WHERE executed_action IS NULL;",
      connection);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// V22: the rate the GC score was ACTUALLY computed at, and whether the runway
  /// discount was in force when it was.
  ///
  /// <para>SQLite has no ADD COLUMN IF NOT EXISTS, so idempotency is a
  /// table_info read rather than a clause - same contract as every migration
  /// here (applying it twice is a clean no-op), just spelled out by hand.</para>
  ///
  /// <para>Defaults are 0 / 0 and nothing back-fills them. A pre-V22 row means
  /// "this wasn't recorded", and that reads honestly; a computed back-fill would
  /// be a guess about config values from a night nobody saved, wearing the same
  /// column as measured ones.</para>
  /// </summary>
  internal static void ApplyV22(SqliteConnection connection)
    // The table itself is V20's business; a DB that somehow has no receipts table
    // has nothing to widen, and V20 runs before this on any real ladder.
    => SchemaGuards.EnsureColumns(connection, "routing_receipts",
        "effective_seal_rate REAL NOT NULL DEFAULT 0",
        "seal_discounted INTEGER NOT NULL DEFAULT 0");

  /// <summary>
  /// V44: Persists melt score provenance (<c>melt_grade</c>) and skillup standing
  /// (<c>skillup_color</c>) so downstream analysis can distinguish measured yields,
  /// band estimates, and yellow vs. red skillup knob overrides.
  ///
  /// <para>A recorded row always carries a non-empty <see cref="MeltGrade"/> (even
  /// when pre-value exits set <c>None</c>), so non-empty <c>melt_grade</c> with null
  /// <c>skillup_color</c> means "not skillup-eligible", while empty <c>melt_grade</c>
  /// marks pre-V44 rows (nothing back-filled).</para>
  /// </summary>
  internal static void ApplyV44(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, "routing_receipts",
        "melt_grade TEXT NOT NULL DEFAULT ''",
        "skillup_color TEXT");
}
