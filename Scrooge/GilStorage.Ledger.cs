using System;
using System.Collections.Generic;
using System.Globalization;
using ECommons.DalamudServices;
using Microsoft.Data.Sqlite;
using Scrooge.Capture;

namespace Scrooge;

/// <summary>
/// The books: <c>gil_snapshots</c>, <c>retainer_snapshots</c>, <c>transactions</c>,
/// <c>market_snapshots</c>, <c>category_groups</c> and <c>quotes</c>.
///
/// <para>Every number the plugin quotes about where gil went comes from here - the
/// snapshot trail that records balances, the transaction trail that records movements,
/// and rollups over transactions. When snapshot deltas and transactions disagree, the gap
/// is logged via <see cref="GetLatestSnapshotGap"/> rather than added to Earned vs Spent;
/// Earned vs Spent aggregates transactions only, and per-account checks live on the sitrep
/// (<see cref="WalletAudit"/>, <see cref="SaleAudit"/>).</para>
/// </summary>
internal static partial class GilStorage
{
  // =========================================================================
  // Gil Tracking - Writes (called from GilTracker)
  // =========================================================================

  /// <summary>
  /// Inserts a gil balance snapshot. Returns the new row ID so retainer
  /// snapshots can be linked to it.
  /// </summary>
  internal static long InsertGilSnapshot(long timestamp, long playerGil, string source,
      SqliteTransaction? transaction = null, int? ventureTokens = null)
  {
    using var cmd = new SqliteCommand(
      @"INSERT INTO gil_snapshots (timestamp, player_gil, source, venture_tokens)
      VALUES (@ts, @gil, @src, @vt);
      SELECT last_insert_rowid();",
      _connection);
    cmd.Transaction = transaction;
    cmd.Parameters.AddWithValue("@ts", timestamp);
    cmd.Parameters.AddWithValue("@gil", playerGil);
    cmd.Parameters.AddWithValue("@src", source);
    cmd.Parameters.AddWithValue("@vt", (object?)ventureTokens ?? DBNull.Value);
    return (long)cmd.ExecuteScalar()!;
  }

  /// <summary>Inserts a single retainer's gil balance, linked to a snapshot.</summary>
  internal static void InsertRetainerSnapshot(long snapshotId, string retainerName, long gil,
      SqliteTransaction? transaction = null)
  {
    using var cmd = new SqliteCommand(
      @"INSERT INTO retainer_snapshots (snapshot_id, retainer_name, gil)
      VALUES (@sid, @name, @gil)",
      _connection);
    cmd.Transaction = transaction;
    cmd.Parameters.AddWithValue("@sid", snapshotId);
    cmd.Parameters.AddWithValue("@name", retainerName);
    cmd.Parameters.AddWithValue("@gil", gil);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// Single write entry point for <c>transactions</c>: creates a row from one
  /// <see cref="Booking"/> record. <see cref="Booking.WalletBacked"/> rides on the record
  /// and is not stored. Returns the new row id.
  /// </summary>
  internal static long Book(Booking booking, SqliteTransaction? transaction = null) =>
    InsertTransaction(booking.Timestamp, booking.Direction, booking.Source, booking.Amount,
      booking.ItemId, booking.ItemName, booking.Category, booking.Quantity, booking.UnitPrice,
      booking.IsHq, booking.RetainerName, booking.Counterparty, transaction,
      isPending: booking.IsPending, marketCity: booking.MarketCity, context: booking.Context);

  /// <summary>
  /// Inserts a gil transaction (sale, purchase, etc.). Private: <see cref="Book"/> is the
  /// only way in. <paramref name="marketCity"/>
  /// (V50) is known only on the chat-captured retainer sale - the history hook's
  /// packet carries no city, so a hook-first row books it empty and the promote
  /// path leaves the chat row's city standing. <paramref name="context"/> (V52) is the
  /// catchall's witness - what the game was doing when an unnamed delta landed.
  /// </summary>
  private static long InsertTransaction(long timestamp, string direction, string source,
      long amount, uint itemId, string itemName, string category, int quantity,
      int unitPrice, bool isHq, string retainerName, string counterparty,
      SqliteTransaction? transaction = null, bool isPending = false, string marketCity = "", string context = "")
  {
    using var cmd = new SqliteCommand(
      @"INSERT INTO transactions (timestamp, direction, source, amount, item_id, item_name, category, quantity, unit_price, is_hq, retainer_name, counterparty, is_pending, market_city, context)
      VALUES (@ts, @dir, @src, @amt, @iid, @iname, @cat, @qty, @up, @hq, @ret, @cpty, @pending, @city, @ctx);
      SELECT last_insert_rowid();",
      _connection);
    cmd.Transaction = transaction;
    cmd.Parameters.AddWithValue("@ts", timestamp);
    cmd.Parameters.AddWithValue("@dir", direction);
    cmd.Parameters.AddWithValue("@src", source);
    cmd.Parameters.AddWithValue("@amt", amount);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@iname", itemName);
    cmd.Parameters.AddWithValue("@cat", category);
    cmd.Parameters.AddWithValue("@qty", quantity);
    cmd.Parameters.AddWithValue("@up", unitPrice);
    cmd.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
    cmd.Parameters.AddWithValue("@ret", retainerName);
    cmd.Parameters.AddWithValue("@cpty", counterparty);
    cmd.Parameters.AddWithValue("@pending", isPending ? 1 : 0);
    cmd.Parameters.AddWithValue("@city", marketCity);
    cmd.Parameters.AddWithValue("@ctx", context);
    return (long)cmd.ExecuteScalar()!;
  }

  /// <summary>
  /// Completes a teleport or fare row with its destination once ZoneInit fires:
  /// <c>item_name</c> stores the territory place name and <c>counterparty</c> stores its
  /// <c>PlaceNameZone</c> so split districts group as one city. Returns updated row count
  /// (0 is logged as a warning by the caller).
  /// </summary>
  internal static int SetTeleportDestination(long rowId, string place, string zone)
  {
    using var cmd = new SqliteCommand(
      "UPDATE transactions SET item_name = @place, counterparty = @zone WHERE id = @id AND source IN (@teleport, @fare)",
      _connection);
    cmd.Parameters.AddWithValue("@place", place);
    cmd.Parameters.AddWithValue("@zone", zone);
    cmd.Parameters.AddWithValue("@id", rowId);
    cmd.Parameters.AddWithValue("@teleport", GilSources.Teleport);
    cmd.Parameters.AddWithValue("@fare", GilSources.Fare);
    return cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// Completes a repair row with the item count from "N items repaired." lines
  /// (<c>RepairAdapter</c>): sets <c>quantity</c> and integer-floored <c>unit_price</c>.
  /// Returns updated row count (0 is logged as a warning by the caller).
  /// </summary>
  internal static int SetRepairCount(long rowId, int quantity, int unitPrice)
  {
    using var cmd = new SqliteCommand(
      "UPDATE transactions SET quantity = @qty, unit_price = @up WHERE id = @id AND source = 'repair'",
      _connection);
    cmd.Parameters.AddWithValue("@qty", quantity);
    cmd.Parameters.AddWithValue("@up", unitPrice);
    cmd.Parameters.AddWithValue("@id", rowId);
    return cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// Reclaims a booked row in place (the capture door's reclaim, <c>Arbiter.Reclaim</c>; not a
  /// migration re-file): a row that a later line names - a Challenge Log payout inside a FATE,
  /// or at the bell after the catchall wait - takes the line's class, counterparty and context,
  /// its retainer cleared, and keeps its gil, time, direction and item name. Only a row still
  /// under <paramref name="fromSource"/> moves. Returns the rows it changed: zero when the id
  /// names no such row, which the door logs at warning.
  /// </summary>
  internal static int ReclaimRow(long rowId, string fromSource, string source, string counterparty, string context)
  {
    using var cmd = new SqliteCommand(
      "UPDATE transactions SET source = @src, counterparty = @cpty, context = @ctx, retainer_name = '' WHERE id = @id AND source = @from",
      _connection);
    cmd.Parameters.AddWithValue("@src", source);
    cmd.Parameters.AddWithValue("@cpty", counterparty);
    cmd.Parameters.AddWithValue("@ctx", context);
    cmd.Parameters.AddWithValue("@id", rowId);
    cmd.Parameters.AddWithValue("@from", fromSource);
    return cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// Counts finalized <c>retainer_sale</c> rows matching <c>(item, second, quantity, gil)</c>.
  /// Excludes <c>retainer_name</c> intentionally because manual history reads carry whatever
  /// retainer name was last active (stale or blank), which would otherwise fail to dedup.
  /// Returns a count so two genuine identical-second sales in one history list both book.
  /// </summary>
  internal static int CountSaleRows(uint itemId, long timestamp, int quantity, long amount)
  {
    using var cmd = new SqliteCommand(
      @"SELECT COUNT(*) FROM transactions
      WHERE source = 'retainer_sale' AND is_pending = 0
        AND item_id = @iid AND timestamp = @ts AND quantity = @qty AND amount = @amt",
      _connection);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@ts", timestamp);
    cmd.Parameters.AddWithValue("@qty", quantity);
    cmd.Parameters.AddWithValue("@amt", amount);
    return Convert.ToInt32(cmd.ExecuteScalar());
  }

  /// <summary>
  /// The raw feed, verbatim (V57). INSERT OR IGNORE on the packet's own identity: a
  /// re-read of the same history adds nothing, a genuine repeat (repeat_no) is kept.
  /// retainer_seen is recorded for the record and is NOT part of the key - it is the
  /// executor's name, stale or blank outside a pinch. Returns 1 when the row is new.
  /// </summary>
  internal static int InsertSaleWitness(long receivedAt, long saleTs, uint itemId, bool isHq, int quantity,
      long totalGil, string buyer, string retainerSeen, int repeatNo)
  {
    using var cmd = new SqliteCommand(
      @"INSERT OR IGNORE INTO sale_witness (received_at, sale_ts, item_id, is_hq, quantity, total_gil, buyer, retainer_seen, repeat_no)
        VALUES (@at, @ts, @iid, @hq, @qty, @gil, @buyer, @seen, @rep)",
      _connection);
    cmd.Parameters.AddWithValue("@at", receivedAt);
    cmd.Parameters.AddWithValue("@ts", saleTs);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
    cmd.Parameters.AddWithValue("@qty", quantity);
    cmd.Parameters.AddWithValue("@gil", totalGil);
    cmd.Parameters.AddWithValue("@buyer", buyer);
    cmd.Parameters.AddWithValue("@seen", retainerSeen);
    cmd.Parameters.AddWithValue("@rep", repeatNo);
    return cmd.ExecuteNonQuery();
  }

  /// <summary>The wallet witness (V58): one row per change the game made to the wallet, with the state around it. Returns the new row id.</summary>
  internal static long InsertGilWitness(long ts, long oldGil, long newGil, uint territory, string flags, string addons, string lastLine)
  {
    using var cmd = new SqliteCommand(
      @"INSERT INTO gil_witness (ts, old_gil, new_gil, delta, territory, flags, addons, last_line)
        VALUES (@ts, @old, @new, @delta, @terr, @flags, @addons, @line);
        SELECT last_insert_rowid();",
      _connection);
    cmd.Parameters.AddWithValue("@ts", ts);
    cmd.Parameters.AddWithValue("@old", oldGil);
    cmd.Parameters.AddWithValue("@new", newGil);
    cmd.Parameters.AddWithValue("@delta", newGil - oldGil);
    cmd.Parameters.AddWithValue("@terr", (long)territory);
    cmd.Parameters.AddWithValue("@flags", flags);
    cmd.Parameters.AddWithValue("@addons", addons);
    cmd.Parameters.AddWithValue("@line", lastLine);
    return (long)cmd.ExecuteScalar()!;
  }

  /// <summary>A sale booked under a blank name learns its retainer when the same sale is read again with one.</summary>
  internal static int BackfillRetainerName(uint itemId, long timestamp, int quantity, long amount, string retainerName)
  {
    if (string.IsNullOrEmpty(retainerName)) return 0;
    using var cmd = new SqliteCommand(
      @"UPDATE transactions SET retainer_name = @ret
      WHERE source = 'retainer_sale' AND retainer_name = ''
        AND item_id = @iid AND timestamp = @ts AND quantity = @qty AND amount = @amt",
      _connection);
    cmd.Parameters.AddWithValue("@ret", retainerName);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@ts", timestamp);
    cmd.Parameters.AddWithValue("@qty", quantity);
    cmd.Parameters.AddWithValue("@amt", amount);
    return cmd.ExecuteNonQuery();
  }

  /// <summary>Checks if a transaction already exists (for deduplication).</summary>
  internal static bool TransactionExists(uint itemId, long timestamp, string retainerName)
  {
    using var cmd = new SqliteCommand(
      @"SELECT COUNT(*) FROM transactions
      WHERE item_id = @iid AND timestamp = @ts AND retainer_name = @ret",
      _connection);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@ts", timestamp);
    cmd.Parameters.AddWithValue("@ret", retainerName);
    return (long)cmd.ExecuteScalar()! > 0;
  }

  /// <summary>
  /// Deletes one pending retainer_sale row that duplicates an already-finalized sale.
  /// Called when a hook entry matches an existing finalized row - the oldest pending
  /// row with the same (item_id, quantity, amount) is the chat-captured twin of that
  /// finalized sale and should be dropped rather than left as an orphan.
  /// FIFO to match TryPromotePendingSale's 1:1 semantics: one hook entry resolves
  /// exactly one pending row, whether by promotion or deduplication. Returns true
  /// if a row was removed.
  /// </summary>
  internal static bool DeleteDuplicatePendingSale(uint itemId, int quantity, long amount)
  {
    using var cmd = new SqliteCommand(
      @"DELETE FROM transactions
        WHERE id = (
          SELECT id FROM transactions
          WHERE is_pending = 1
            AND direction  = 'earned'
            AND source     = 'retainer_sale'
            AND item_id    = @iid
            AND quantity   = @qty
            AND amount     = @amt
          ORDER BY timestamp ASC
          LIMIT 1
        )",
      _connection);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@qty", quantity);
    cmd.Parameters.AddWithValue("@amt", amount);
    return cmd.ExecuteNonQuery() > 0;
  }

  /// <summary>
  /// Tries to promote a pending retainer_sale row (inserted by the chat parser)
  /// to a finalized row using authoritative data from RetainerHistoryHook.
  /// Match key: (item_id, quantity, amount). FIFO on collision - oldest pending
  /// promotes first. Returns true if a pending row was promoted, false if none matched.
  /// </summary>
  internal static bool TryPromotePendingSale(
    uint itemId, int quantity, long amount,
    long serverTimestamp, string retainerName, string buyerName)
  {
    using var cmd = new SqliteCommand(
      @"UPDATE transactions
        SET timestamp     = @ts,
            retainer_name = @ret,
            counterparty  = @buyer,
            is_pending    = 0
        WHERE id = (
          SELECT id FROM transactions
          WHERE is_pending = 1
            AND item_id  = @iid
            AND quantity = @qty
            AND amount   = @amt
          ORDER BY timestamp ASC
          LIMIT 1
        )",
      _connection);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@qty", quantity);
    cmd.Parameters.AddWithValue("@amt", amount);
    cmd.Parameters.AddWithValue("@ts", serverTimestamp);
    cmd.Parameters.AddWithValue("@ret", retainerName);
    cmd.Parameters.AddWithValue("@buyer", buyerName);
    return cmd.ExecuteNonQuery() > 0;
  }

  /// <summary>Inserts aggregate market stats for a pinch run.</summary>
  internal static void InsertMarketSnapshot(long timestamp, int itemCount,
      long totalValue, double avgAge, string source, SqliteTransaction? transaction = null)
  {
    using var cmd = new SqliteCommand(
      @"INSERT INTO market_snapshots (timestamp, item_count, total_listing_value, avg_listing_age_days, source)
      VALUES (@ts, @cnt, @val, @avg, @src)",
      _connection);
    cmd.Transaction = transaction;
    cmd.Parameters.AddWithValue("@ts", timestamp);
    cmd.Parameters.AddWithValue("@cnt", itemCount);
    cmd.Parameters.AddWithValue("@val", totalValue);
    cmd.Parameters.AddWithValue("@avg", avgAge);
    cmd.Parameters.AddWithValue("@src", source);
    cmd.ExecuteNonQuery();
  }

  // =========================================================================
  // Gil Tracking - Reads (called from GilWindow)
  // =========================================================================

  /// <summary>
  /// Returns the latest snapshot for the Portfolio summary: latest known player gil
  /// paired with the latest known retainer balances. Player gil comes from the most
  /// recent gil_snapshots row (including zone_change captures). Retainer balances come
  /// from the most recent snapshot that actually has retainer_snapshots rows - zone
  /// changes only record player gil, so the latest snapshot and the latest retainer
  /// snapshot are not always the same row.
  /// </summary>
  internal static GilSnapshot? GetLatestSnapshot()
  {
    // Latest snapshot (any source) - may be a zone_change row with no retainer data.
    if (GetLatestPlayerGilAndTimestamp() is not var (timestamp, playerGil))
      return null;

    // Retainer balances from the most recent snapshot that has retainer rows.
    var retainerGil = new Dictionary<string, long>();
    using var retCmd = new SqliteCommand(
      @"SELECT retainer_name, gil FROM retainer_snapshots
        WHERE snapshot_id = (
          SELECT s.id FROM gil_snapshots s
          WHERE EXISTS (SELECT 1 FROM retainer_snapshots r WHERE r.snapshot_id = s.id)
          ORDER BY s.timestamp DESC LIMIT 1
        )",
      _connection);
    using var retReader = retCmd.ExecuteReader();
    while (retReader.Read())
    {
      retainerGil[retReader.GetString(0)] = retReader.GetInt64(1);
    }

    return new GilSnapshot
    {
      Timestamp = timestamp,
      PlayerGil = playerGil,
      RetainerGil = retainerGil
    };
  }

  /// <summary>Gets the most recent snapshot's timestamp and player gil for dedup checks.</summary>
  internal static (long Timestamp, long Gil)? GetLatestPlayerGilAndTimestamp()
  {
    using var cmd = new SqliteCommand(
      "SELECT timestamp, player_gil FROM gil_snapshots ORDER BY timestamp DESC LIMIT 1",
      _connection);
    using var reader = cmd.ExecuteReader();
    if (!reader.Read()) return null;
    return (reader.GetInt64(0), reader.GetInt64(1));
  }

  /// <summary>
  /// Returns per-snapshot player gil and (optional) retainer gil sum, ordered by timestamp ascending.
  /// RetainerGil is null when the snapshot has no retainer_snapshots rows (e.g. zone_change captures).
  /// Caller decides how to handle gaps (carry-forward, filter, etc.).
  /// </summary>
  internal static IReadOnlyList<(long Timestamp, long PlayerGil, long? RetainerGil)> GetTotalGilHistory()
  {
    var rows = new List<(long, long, long?)>();
    using var cmd = new SqliteCommand(
      @"SELECT s.timestamp, s.player_gil, SUM(r.gil) AS retainer_gil
        FROM gil_snapshots s
        LEFT JOIN retainer_snapshots r ON r.snapshot_id = s.id
        GROUP BY s.id
        ORDER BY s.timestamp ASC",
      _connection);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      long? retainer = reader.IsDBNull(2) ? null : reader.GetInt64(2);
      rows.Add((reader.GetInt64(0), reader.GetInt64(1), retainer));
    }
    return rows;
  }

  /// <summary>Gets the N most recent retainer sales as SaleRecord objects, backed by <c>transactions</c>.</summary>
  internal static List<SaleRecord> GetRecentSales(int limit, int offset = 0, long? since = null)
    => RetainerSalesQuery.Read(Connection, limit, offset, since);

  /// <summary>Counts retainer sales backed by <c>transactions</c>.</summary>
  internal static int GetRecentSaleCount(long? since = null)
    => RetainerSalesQuery.Count(Connection, since);

  /// <summary>
  /// Count of retainer_sale rows still marked pending (not yet reconciled).
  /// Safe to call from draw loops: returns 0 if the connection isn't open yet
  /// (plugin startup race) or has been closed (teardown).
  /// </summary>
  internal static int GetPendingSaleCount()
  {
    if (_connection is null || _connection.State != System.Data.ConnectionState.Open)
      return 0;
    using var cmd = new SqliteCommand(
      @"SELECT COUNT(*) FROM transactions
        WHERE direction = 'earned' AND source = 'retainer_sale' AND is_pending = 1",
      _connection);
    return Convert.ToInt32(cmd.ExecuteScalar());
  }

  /// <summary>
  /// Returns all transactions with optional direction/source filters, most recent first.
  /// </summary>
  internal static List<TransactionRecord> GetTransactions(string? direction = null, string? source = null,
      long? since = null, int limit = -1, int offset = 0)
  {
    var results = new List<TransactionRecord>();
    var where = BuildTransactionWhere(direction, source, since);
    var whereClause = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";
    var limitClause = limit > 0 ? $"LIMIT {limit} OFFSET {offset}" : "";

    using var cmd = new SqliteCommand(
      $@"SELECT timestamp, direction, source, amount, item_name, category, quantity, unit_price
         FROM transactions {whereClause}
         ORDER BY timestamp DESC
         {limitClause}",
      _connection);
    AddTransactionParams(cmd, direction, source, since);

    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      results.Add(new TransactionRecord
      {
        Timestamp = reader.GetInt64(0),
        Direction = reader.GetString(1),
        Source = reader.GetString(2),
        Amount = reader.GetInt64(3),
        ItemName = reader.GetString(4),
        Category = reader.GetString(5),
        Quantity = reader.GetInt32(6),
        UnitPrice = reader.GetInt32(7),
      });
    }
    return results;
  }

  /// <summary>Returns total count of transactions matching the given filters.</summary>
  internal static int GetTransactionCount(string? direction = null, string? source = null, long? since = null)
  {
    var where = BuildTransactionWhere(direction, source, since);
    var whereClause = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";

    using var cmd = new SqliteCommand(
      $"SELECT COUNT(*) FROM transactions {whereClause}", _connection);
    AddTransactionParams(cmd, direction, source, since);
    return Convert.ToInt32(cmd.ExecuteScalar());
  }

  private static List<string> BuildTransactionWhere(string? direction, string? source, long? since)
  {
    var where = new List<string>();
    if (direction != null) where.Add("direction = @dir");
    if (source != null) where.Add("source = @src");
    if (since != null) where.Add("timestamp >= @since");
    return where;
  }

  private static void AddTransactionParams(SqliteCommand cmd, string? direction, string? source, long? since)
  {
    if (direction != null) cmd.Parameters.AddWithValue("@dir", direction);
    if (source != null) cmd.Parameters.AddWithValue("@src", source);
    if (since != null) cmd.Parameters.AddWithValue("@since", since.Value);
  }

  /// <summary>
  /// Returns earned/spent totals grouped by source for a given time range.
  /// </summary>
  internal static List<(string Direction, string Source, long Total, int Count)>
      GetEarnedVsSpent(long? since = null)
  {
    var results = new List<(string, string, long, int)>();
    var whereClause = since.HasValue ? "WHERE timestamp >= @since" : "";

    using var cmd = new SqliteCommand(
      $@"SELECT direction, source, SUM(amount) AS total, COUNT(*) AS cnt
         FROM transactions {whereClause}
         GROUP BY direction, source
         ORDER BY direction, total DESC",
      _connection);
    if (since.HasValue) cmd.Parameters.AddWithValue("@since", since.Value);

    using var reader = cmd.ExecuteReader();
    while (reader.Read())
      results.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt32(3)));
    return results;
  }

  /// <summary>
  /// Returns daily gil totals (player + retainers) from the last snapshot of each day.
  /// Retainer balances carried forward from the most recent snapshot that has them.
  /// </summary>
  internal static List<(string Date, long TotalGil, long Delta)> GetDailyChanges()
  {
    var rows = GetTotalGilHistory();
    var daily = new List<(string Date, long TotalGil, long Delta)>();
    if (rows.Count == 0) return daily;

    // Walk through snapshots, carry forward retainer balance, track last total per day
    int firstWithRetainer = -1;
    for (int i = 0; i < rows.Count; i++)
      if (rows[i].RetainerGil.HasValue) { firstWithRetainer = i; break; }
    if (firstWithRetainer < 0) return daily;

    long lastRetainer = rows[firstWithRetainer].RetainerGil!.Value;
    string? currentDay = null;
    long dayTotal = 0;

    for (int i = firstWithRetainer; i < rows.Count; i++)
    {
      var r = rows[i];
      if (r.RetainerGil.HasValue) lastRetainer = r.RetainerGil.Value;
      var total = r.PlayerGil + lastRetainer;
      var day = TodayNet.DayKey(r.Timestamp);

      if (day != currentDay)
      {
        if (currentDay != null)
          daily.Add((currentDay, dayTotal, 0));
        currentDay = day;
      }
      dayTotal = total;
    }
    if (currentDay != null)
      daily.Add((currentDay, dayTotal, 0));

    // Compute deltas
    for (int i = daily.Count - 1; i > 0; i--)
      daily[i] = (daily[i].Date, daily[i].TotalGil, daily[i].TotalGil - daily[i - 1].TotalGil);

    return daily;
  }

  /// <summary>SQL list of the sources that never touch total gil: moves (net zero across wallet + retainers) and phantom reads. The FC chest is outside the total, so its rows do touch it.</summary>
  private static readonly string OffTotalSources =
    $"'{GilSources.RetainerTransfer}', '{GilSources.PhantomRead}'";

  /// <summary>
  /// Computes untracked delta between the two most recent snapshots.
  /// Used for debug logging on zone change.
  /// </summary>
  internal static (long SnapshotDiff, long TrackedNet, long Untracked)? GetLatestSnapshotGap()
  {
    var history = GetTotalGilHistory();
    if (history.Count < 2) return null;

    // Find the last two snapshots with retainer data (carry-forward)
    long lastRetainer = 0;
    bool hasRetainer = false;
    long prevTotal = 0, currentTotal = 0;
    long prevTs = 0;

    for (int i = 0; i < history.Count; i++)
    {
      if (history[i].RetainerGil.HasValue)
      {
        lastRetainer = history[i].RetainerGil!.Value;
        hasRetainer = true;
      }
      if (!hasRetainer) continue;

      prevTotal = currentTotal;
      prevTs = i > 0 ? history[i - 1].Timestamp : history[i].Timestamp;
      currentTotal = history[i].PlayerGil + lastRetainer;
    }

    if (prevTotal == 0) return null;
    var snapshotDiff = currentTotal - prevTotal;
    if (snapshotDiff == 0) return null;

    // Sum tracked transactions between the two most recent snapshots
    var lastTs = history[history.Count - 1].Timestamp;
    var secondLastTs = history[history.Count - 2].Timestamp;

    using var cmd = new SqliteCommand(
      $@"SELECT
          COALESCE(SUM(CASE WHEN direction = 'earned' THEN amount ELSE 0 END), 0) -
          COALESCE(SUM(CASE WHEN direction = 'spent' THEN amount ELSE 0 END), 0)
        FROM transactions WHERE timestamp >= @from AND timestamp <= @to AND source NOT IN ({OffTotalSources})",
      _connection);
    cmd.Parameters.AddWithValue("@from", secondLastTs);
    cmd.Parameters.AddWithValue("@to", lastTs);
    using var reader = cmd.ExecuteReader();
    reader.Read();
    var trackedNet = reader.GetInt64(0);

    return (snapshotDiff, trackedNet, snapshotDiff - trackedNet);
  }

  /// <summary>Returns the timestamp of the earliest transaction, or null if none exist.</summary>
  internal static long? GetEarliestTransactionTimestamp()
  {
    using var cmd = new SqliteCommand(
      "SELECT MIN(timestamp) FROM transactions", _connection);
    var result = cmd.ExecuteScalar();
    return result is DBNull or null ? null : (long)result;
  }

  /// <summary>Returns distinct source values from the transactions table.</summary>
  internal static List<string> GetDistinctSources()
  {
    var sources = new List<string>();
    using var cmd = new SqliteCommand("SELECT DISTINCT source FROM transactions ORDER BY source", _connection);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
      sources.Add(reader.GetString(0));
    return sources;
  }

  /// <summary>
  /// Gets sales grouped by macro_group, display_group, and raw ui_category
  /// for the 3-level category tree in the Gil Dashboard.
  /// </summary>
  internal static List<(string MacroGroup, string MainGroup, string Category, int Count, long Gil)>
      GetCategoryTree(long sinceTimestamp)
  {
    var results = new List<(string MacroGroup, string MainGroup, string Category, int Count, long Gil)>();
    using var cmd = new SqliteCommand(
      @"SELECT COALESCE(cg.macro_group, '') as macro,
      COALESCE(cg.display_group, t.category) as main,
      t.category as micro,
      COUNT(*) as cnt, SUM(t.amount) as gil
      FROM transactions t
      LEFT JOIN category_groups cg ON t.category = cg.ui_category
      WHERE t.direction = 'earned' AND t.source = 'retainer_sale' AND t.timestamp > @since
      GROUP BY macro, main, micro
      ORDER BY macro, gil DESC",
      _connection);
    cmd.Parameters.AddWithValue("@since", sinceTimestamp);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      results.Add((
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetInt32(3),
        reader.GetInt64(4)));
    }
    return results;
  }

  /// <summary>
  /// Gets per-retainer summary: last sale, sale count, total gil, and average listing age.
  /// Sources retainer names from both transactions and listings so retainers appear
  /// regardless of which table has data.
  /// </summary>
  internal static List<RetainerSummary> GetRetainerSummary(long sinceTimestamp)
  {
    var results = new List<RetainerSummary>();
    var now = Plugin.Clock.UnixSeconds();

    // Pending rows (is_pending=1) have no retainer attribution yet - exclude them
    // from the per-retainer summary so they don't show up under a blank row.
    using var cmd = new SqliteCommand(
      @"SELECT
      r.retainer_name,
      COALESCE(t.last_sale, 0) as last_sale,
      COALESCE(t.sale_count, 0) as sale_count,
      COALESCE(t.total_gil, 0) as total_gil,
      COALESCE(la.avg_age, 0) as avg_age_days
      FROM (
        SELECT retainer_name FROM transactions
          WHERE direction = 'earned' AND source = 'retainer_sale' AND is_pending = 0
        UNION
        SELECT retainer_name FROM listings
      ) r
      LEFT JOIN (
        SELECT retainer_name,
          MAX(timestamp) as last_sale,
          COUNT(*) as sale_count,
          SUM(amount) as total_gil
        FROM transactions
        WHERE direction = 'earned' AND source = 'retainer_sale' AND is_pending = 0 AND timestamp > @since
        GROUP BY retainer_name
      ) t ON r.retainer_name = t.retainer_name
      LEFT JOIN (
        SELECT retainer_name, AVG((@now - first_seen) / 86400.0) as avg_age
        FROM listings
        GROUP BY retainer_name
      ) la ON r.retainer_name = la.retainer_name
      ORDER BY COALESCE(t.total_gil, 0) DESC",
      _connection);
    cmd.Parameters.AddWithValue("@since", sinceTimestamp);
    cmd.Parameters.AddWithValue("@now", now);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      results.Add(new RetainerSummary
      {
        RetainerName = reader.GetString(0),
        LastSaleTimestamp = reader.GetInt64(1),
        SaleCount = reader.GetInt32(2),
        TotalGil = reader.GetInt64(3),
        AvgListingAgeDays = reader.GetDouble(4),
      });
    }
    return results;
  }

  /// <summary>Returns the set of all ui_category values that have a mapping in category_groups.</summary>
  internal static HashSet<string> GetMappedCategories()
  {
    var categories = new HashSet<string>();
    using var cmd = new SqliteCommand("SELECT ui_category FROM category_groups", _connection);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
      categories.Add(reader.GetString(0));
    return categories;
  }

  private static Dictionary<string, (string Macro, string Display)>? _categoryGroupCache;

  /// <summary>
  /// Returns the (macro_group, display_group) pair for a given raw ui_category,
  /// or null if the category has no mapping. Cached on first access; cleared only
  /// on database reset.
  /// </summary>
  internal static (string Macro, string Display)? GetCategoryGroup(string uiCategory)
  {
    if (_categoryGroupCache == null)
    {
      var map = new Dictionary<string, (string Macro, string Display)>();
      using var cmd = new SqliteCommand(
        "SELECT ui_category, macro_group, display_group FROM category_groups",
        _connection);
      using var reader = cmd.ExecuteReader();
      while (reader.Read())
        map[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2));
      _categoryGroupCache = map;
    }

    return _categoryGroupCache.TryGetValue(uiCategory, out var group) ? group : null;
  }

  // =========================================================================
  // Quotes
  // =========================================================================

  /// <summary>
  /// Picks a random quote from the 10 least-recently-displayed,
  /// updates its last_displayed timestamp, and returns it.
  /// </summary>
  internal static QuoteRecord? GetRandomQuote()
  {
    var candidates = new List<QuoteRecord>();
    using var cmd = new SqliteCommand(
      "SELECT id, text, author FROM quotes ORDER BY last_displayed ASC LIMIT 10",
      _connection);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      candidates.Add(new QuoteRecord
      {
        Id = reader.GetInt32(0),
        Text = reader.GetString(1),
        Author = reader.GetString(2)
      });
    }

    if (candidates.Count == 0) return null;

    var pick = candidates[Random.Shared.Next(candidates.Count)];

    // Update last_displayed so this quote moves to the back of the queue
    using var updateCmd = new SqliteCommand(
      "UPDATE quotes SET last_displayed = @now WHERE id = @id",
      _connection);
    updateCmd.Parameters.AddWithValue("@now", Plugin.Clock.UnixSeconds());
    updateCmd.Parameters.AddWithValue("@id", pick.Id);
    updateCmd.ExecuteNonQuery();

    return pick;
  }
}
