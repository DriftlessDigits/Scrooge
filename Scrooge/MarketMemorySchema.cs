using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// Pure, Dalamud-free SQLite DDL and maintenance queries for the V19+ market-memory
/// schema (<c>market_board_snapshot</c>, <c>market_events</c>, <c>decision_receipts</c>),
/// shared by <c>GilStorageBootstrap</c> and migration idempotency tests.
///
/// <para>Every migration step is idempotent (<c>CREATE ... IF NOT EXISTS</c> or column-guarded
/// <c>ALTER TABLE</c> / <c>DROP COLUMN</c>). Also owns <see cref="PruneReceipts"/> and
/// <see cref="TrueUpReceipt"/> so retention and receipt update SQL stay directly testable.</para>
/// </summary>
internal static class MarketMemorySchema
{
  private const string ReceiptsTable = "decision_receipts";

  /// <summary>Creates the three market-memory tables (idempotent) and the scope column.</summary>
  internal static void ApplyV19(SqliteConnection connection)
  {
    EnsureTables(connection);
    EnsureStandingScopeColumn(connection);
  }

  /// <summary>The current-board snapshot, the append-only event log, and receipts.</summary>
  internal static void EnsureTables(SqliteConnection connection)
  {
    using var cmd = new SqliteCommand(
      @"CREATE TABLE IF NOT EXISTS market_board_snapshot (
          id            INTEGER PRIMARY KEY AUTOINCREMENT,
          item_id       INTEGER NOT NULL,
          is_hq         INTEGER NOT NULL DEFAULT 0,
          retainer_name TEXT NOT NULL DEFAULT '',
          quantity      INTEGER NOT NULL DEFAULT 1,
          unit_price    INTEGER NOT NULL,
          is_own        INTEGER NOT NULL DEFAULT 0,
          world_id      INTEGER NOT NULL DEFAULT 0,
          observer      TEXT NOT NULL DEFAULT 'own_scan',
          seen_at       INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_market_board_snapshot_item ON market_board_snapshot(item_id);
        -- Surrogate PK, NOT a natural (item,hq,retainer,qty) key: two twin listings
        -- share that soft identity, and a natural PK would silently drop one - which
        -- would then read as a phantom disappear/appear on the next scan. The write
        -- path deletes-all-for-item then inserts, so twins persist faithfully.
        CREATE TABLE IF NOT EXISTS market_events (
          id              INTEGER PRIMARY KEY AUTOINCREMENT,
          item_id         INTEGER NOT NULL,
          is_hq           INTEGER NOT NULL DEFAULT 0,
          retainer_name   TEXT NOT NULL DEFAULT '',
          quantity        INTEGER NOT NULL DEFAULT 1,
          kind            TEXT NOT NULL,
          old_price       INTEGER,
          new_price       INTEGER,
          is_own          INTEGER NOT NULL DEFAULT 0,
          observer        TEXT NOT NULL DEFAULT 'own_scan',
          certainty       TEXT NOT NULL DEFAULT 'observed',
          resolution      TEXT,
          ambiguous_match INTEGER NOT NULL DEFAULT 0,
          seen_after      INTEGER NOT NULL DEFAULT 0,
          seen_by         INTEGER NOT NULL,
          world_id        INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_market_events_item ON market_events(item_id, is_hq);
        CREATE INDEX IF NOT EXISTS ix_market_events_kind ON market_events(kind, seen_by DESC);
        CREATE INDEX IF NOT EXISTS ix_market_events_ambiguous ON market_events(ambiguous_match) WHERE ambiguous_match = 1;
        CREATE TABLE IF NOT EXISTS decision_receipts (
          id                     INTEGER PRIMARY KEY AUTOINCREMENT,
          created_at             INTEGER NOT NULL,
          item_id                INTEGER NOT NULL,
          is_hq                  INTEGER NOT NULL DEFAULT 0,
          retainer_name          TEXT NOT NULL DEFAULT '',
          item_category          TEXT NOT NULL DEFAULT '',
          arm_id                 TEXT,
          position_in_lane       REAL,   -- WRITER RETIRED 2026-08-15 (doctrine sweep): a price ratio on a queue-grading table. Column kept; pre-sweep rows keep their values, new rows are NULL.
          board_depth            INTEGER NOT NULL DEFAULT 0,
          undercut_target_ratio  REAL,   -- WRITER RETIRED 2026-08-15 (doctrine sweep): write-only since V19, never read.
          velocity_per_day       REAL,
          lane_n                 INTEGER NOT NULL DEFAULT 0,
          lane_spread            REAL,
          weighted_lane_age_days REAL NOT NULL DEFAULT 0,
          forecast_clearing_days REAL,
          quantity               INTEGER NOT NULL DEFAULT 1,
          lane_stack_norm        REAL,
          outcome                TEXT NOT NULL DEFAULT '',
          evidence               TEXT NOT NULL DEFAULT '',
          time_to_clear_days     INTEGER,
          outcome_state          TEXT NOT NULL DEFAULT 'open'
        );
        CREATE INDEX IF NOT EXISTS ix_decision_receipts_item ON decision_receipts(item_id, is_hq, created_at DESC);
        CREATE INDEX IF NOT EXISTS ix_decision_receipts_open ON decision_receipts(item_id, is_hq) WHERE outcome_state = 'open';",
      connection);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// Adds triage_flags.scope (board/inventory/'') for the zombie round. Guarded so a
  /// re-run - or a fresh DB whose CreateTables already ships the column - is a no-op.
  /// A missing triage_flags table (bare test DB) simply reads zero columns and skips.
  /// </summary>
  internal static void EnsureStandingScopeColumn(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, "triage_flags", "scope TEXT NOT NULL DEFAULT ''");

  /// <summary>
  /// V24: adds relative clearing-band ratio columns (<c>band_low_ratio</c>,
  /// <c>band_high_ratio</c>, both relative to lane median for cross-item comparison)
  /// plus legacy electorate columns (<c>segment_n</c>, <c>segment_cut</c>, dropped in V59).
  /// </summary>
  internal static void ApplyV24(SqliteConnection connection)
    // Skip safely if decision_receipts does not exist yet.
    => SchemaGuards.EnsureColumns(connection, ReceiptsTable,
        "band_low_ratio REAL",
        "band_high_ratio REAL",
        "segment_n INTEGER NOT NULL DEFAULT 0",
        "segment_cut TEXT NOT NULL DEFAULT ''");

  /// <summary>
  /// V25: adds queue-insertion coordinates (<c>queue_position</c> = cheaper foreign
  /// rows ahead, <c>cluster_size</c> = company at the anchor). Nullable so held/unlisted
  /// rows and pre-V25 rows remain NULL rather than claiming queue position 0.
  /// </summary>
  internal static void ApplyV25(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, ReceiptsTable,
        "queue_position INTEGER",
        "cluster_size INTEGER");

  /// <summary>
  /// V30: adds <c>competitor_position</c> (cheaper real foreign sellers ahead, excluding
  /// stepped-over crashers). Nullable with the same semantics as V25.
  /// </summary>
  internal static void ApplyV30(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, ReceiptsTable, "competitor_position INTEGER");

  /// <summary>
  /// V34: adds <c>board_total</c> (total listing count reported by the search proxy) so
  /// readers can identify censored decisions where <c>board_depth &lt; board_total</c>.
  /// Nullable when unknown or pre-V34.
  /// </summary>
  internal static void ApplyV34(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, ReceiptsTable, "board_total INTEGER");

  /// <summary>
  /// V35: adds absolute gil spans for stepped-over lowball prefixes
  /// (<c>crasher_floor</c>, <c>crasher_ceiling</c>) and the target cluster
  /// (<c>cluster_floor</c>, <c>cluster_ceiling</c>). Nullable when absent or pre-V35.
  /// </summary>
  internal static void ApplyV35(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, ReceiptsTable,
        "crasher_floor INTEGER",
        "crasher_ceiling INTEGER",
        "cluster_floor INTEGER",
        "cluster_ceiling INTEGER");

  /// <summary>
  /// V37: adds <c>crowd_behind</c> (total foreign competitors standing behind a
  /// stepped-over pack). Nullable when no pack step fired or pre-V37.
  /// </summary>
  internal static void ApplyV37(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, ReceiptsTable, "crowd_behind INTEGER");

  /// <summary>
  /// V41: adds <c>margin_donated</c>, measuring the highest quality-matched post-close
  /// settle price above our ask (floored at 0). Remains <c>NULL</c> until observed and
  /// closed; <c>0</c> means observed with no post-close premium.
  /// </summary>
  internal static void ApplyV41(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, ReceiptsTable, "margin_donated INTEGER");

  /// <summary>
  /// V45: adds compact <c>undercut_posture</c> text column capturing active undercut style,
  /// self-undercut, raise-cap, and seat-rail configuration (<see cref="UndercutPosture"/>)
  /// alongside the receipt. Nullable for pre-V45 rows.
  /// </summary>
  internal static void ApplyV45(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, ReceiptsTable, "undercut_posture TEXT");

  /// <summary>
  /// V47: adds <c>seat_at_write</c> (1-based rank over the entire foreign queue at the
  /// written ask) plus legacy shadow columns subsequently dropped by <see cref="ApplyV59"/>.
  /// Nullable for pre-V47 rows.
  /// </summary>
  internal static void ApplyV47(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, ReceiptsTable,
        "seat_at_write INTEGER",
        "shadow_price INTEGER",
        "shadow_seat INTEGER",
        "shadow_defense TEXT");

  /// <summary>Row counts captured before <see cref="ApplyV59"/> drops the five retired columns.</summary>
  internal readonly record struct V59Retired(int CutRows, int ShadowRows);

  /// <summary>
  /// V59: drops the five retired electorate-cut and shadow columns (<c>segment_n</c>,
  /// <c>segment_cut</c>, <c>shadow_price</c>, <c>shadow_seat</c>, <c>shadow_defense</c>),
  /// returning pre-drop counts for migration logging. Idempotent when columns are already absent.
  /// </summary>
  internal static V59Retired ApplyV59(SqliteConnection connection)
  {
    var columns = SchemaGuards.Columns(connection, ReceiptsTable);
    if (columns.Count == 0)
      return default;

    var cutRows = columns.Contains("segment_cut")
      ? CountReceipts(connection, "segment_cut IN ('Cliff', 'Glide')")
      : 0;
    var shadowRows = columns.Contains("shadow_price")
      ? CountReceipts(connection, "shadow_price IS NOT NULL")
      : 0;

    SchemaGuards.DropColumns(connection, ReceiptsTable,
      "segment_n", "segment_cut", "shadow_price", "shadow_seat", "shadow_defense");

    return new V59Retired(cutRows, shadowRows);
  }

  private static int CountReceipts(SqliteConnection connection, string where)
    => (int)SchemaGuards.Scalar(connection, $"SELECT COUNT(*) FROM {ReceiptsTable} WHERE {where};");

  /// <summary>
  /// V48: back-marks legacy open un-adopted Recon receipts with <c>arm_id = 'recon'</c>
  /// when referenced by <c>decision_cache</c> with no subsequent listing write for the
  /// lane, keeping unposted Recon rows distinct from active asks. Idempotent.
  /// </summary>
  internal static void ApplyV48(SqliteConnection connection)
  {
    using var cmd = new SqliteCommand(
      @"UPDATE decision_receipts
        SET arm_id = 'recon'
        WHERE outcome_state = 'open'
          AND id IN (SELECT receipt_id FROM decision_cache WHERE receipt_id IS NOT NULL)
          AND NOT EXISTS (
            SELECT 1 FROM own_listing_writes w
            WHERE w.item_id = decision_receipts.item_id
              AND w.is_hq = decision_receipts.is_hq
              AND w.written_at >= decision_receipts.created_at)",
      connection);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// V36: closes pre-V19 <c>lane_held</c> flags whose <c>scope</c> is empty as
  /// <c>legacy_unprovable</c>, since zombie-round cleanup requires a recorded container
  /// scope (<c>board</c> or <c>inventory</c>). Idempotent.
  /// </summary>
  internal static void ApplyV36(SqliteConnection connection)
  {
    if (!SchemaGuards.TableExists(connection, "triage_flags")) return;

    using var cmd = new SqliteCommand(@"
      UPDATE triage_flags SET status = 'legacy_unprovable'
      WHERE status = 'open' AND reason = 'lane_held' AND scope = '';", connection);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// V33: removes unresolved synthetic <c>market_events</c> bursts written prior to the
  /// armed-query gate cutoff (6+ mixed appear/disappear rows inside a sub-30s window).
  /// Preserves already-resolved events and rows after the cutoff. Idempotent.
  /// </summary>
  internal static void ApplyV33(SqliteConnection connection)
  {
    using var cmd = new SqliteCommand(@"
      DELETE FROM market_events
      WHERE resolution IS NULL
        AND seen_by < strftime('%s','2026-08-02 21:04:00')
        AND (item_id, seen_by) IN (
          SELECT item_id, seen_by FROM market_events
          GROUP BY item_id, seen_by
          HAVING COUNT(*) >= 6
             AND SUM(kind = 'appeared') > 0
             AND SUM(kind = 'disappeared') > 0
             AND MAX(seen_by - seen_after) < 30);", connection);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// V26: adds absolute <c>decided_price</c>, close timestamp <c>closed_at</c>, and
  /// grading stamps (<c>interim_grade</c>, <c>interim_graded_at</c>, <c>final_grade</c>,
  /// <c>final_graded_at</c>) to <c>decision_receipts</c>. Nullable for pre-V26 and
  /// ungraded rows.
  /// </summary>
  internal static void ApplyV26(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, ReceiptsTable,
        "decided_price INTEGER",
        "closed_at INTEGER",
        "interim_grade TEXT",
        "interim_graded_at INTEGER",
        "final_grade TEXT",
        "final_graded_at INTEGER");

  /// <summary>
  /// Trues up a receipt once a real ask stands on the market: updates <c>decided_price</c>
  /// to <paramref name="appliedPrice"/>, updates <c>retainer_name</c> when non-empty (so
  /// cached Hawk posts adopted from Recon carry the actual listing retainer), and clears
  /// <c>arm_id</c>. Leaves retired <c>position_in_lane</c> untouched.
  /// </summary>
  internal static int TrueUpReceipt(SqliteConnection connection, long receiptId,
      long appliedPrice, string? retainerName)
  {
    if (appliedPrice <= 0) return 0;

    using var update = new SqliteCommand(
      // Clear arm_id when a real listing is written against the receipt so Recon Looks promote to active asks.
      @"UPDATE decision_receipts
        SET decided_price = @price,
            retainer_name = CASE WHEN @ret <> '' THEN @ret ELSE retainer_name END,
            arm_id = NULL
        WHERE id = @id",
      connection);
    update.Parameters.AddWithValue("@price", appliedPrice);
    update.Parameters.AddWithValue("@ret", retainerName ?? "");
    update.Parameters.AddWithValue("@id", receiptId);
    return update.ExecuteNonQuery();
  }

  /// <summary>
  /// Retains the newest <paramref name="keep"/> receipts per listing lane
  /// <c>(item_id, is_hq, retainer_name)</c> and deletes older rows regardless of grade,
  /// keeping retention bounded per retainer listing rather than per item across retainers.
  /// Delegates selection to <see cref="DecisionReceipts.ReceiptsToPrune"/>.
  /// </summary>
  internal static int PruneReceipts(SqliteConnection connection, SqliteTransaction? tx,
      uint itemId, bool isHq, string retainerName, int keep)
  {
    var ids = new System.Collections.Generic.List<long>();
    using (var read = new SqliteCommand(
      @"SELECT id FROM decision_receipts
        WHERE item_id = @iid AND is_hq = @hq AND retainer_name = @ret
        ORDER BY created_at DESC, id DESC",
      connection, tx))
    {
      read.Parameters.AddWithValue("@iid", (long)itemId);
      read.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
      read.Parameters.AddWithValue("@ret", retainerName);
      using var reader = read.ExecuteReader();
      while (reader.Read()) ids.Add(reader.GetInt64(0));
    }

    var pruned = 0;
    foreach (var id in DecisionReceipts.ReceiptsToPrune(ids, keep))
    {
      using var del = new SqliteCommand("DELETE FROM decision_receipts WHERE id = @id", connection, tx);
      del.Parameters.AddWithValue("@id", id);
      pruned += del.ExecuteNonQuery();
    }
    return pruned;
  }
}
