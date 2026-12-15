using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// CRUD layer for desynth_runs and desynth_yields. Mirrors GilStorage's
/// pattern (single shared connection owned by GilStorage). Methods use
/// the borrowed connection directly - they do not dispose it.
/// </summary>
internal sealed class DesynthYieldStore
{
  private readonly SqliteConnection _connection;

  internal DesynthYieldStore(SqliteConnection connection)
  {
    _connection = connection;
  }

  /// <summary>Fires after a yield row is inserted. Subscribed to by PinchRunLog for live sub-row rendering.</summary>
  internal event Action<DesynthYield>? YieldCaptured;

  /// <summary>Invoked by DesynthYieldTracker right after InsertYield succeeds.</summary>
  internal void PublishYieldCaptured(DesynthYield yield) => YieldCaptured?.Invoke(yield);

  /// <summary>Inserts a new run row. Returns the auto-generated id.</summary>
  internal long StartRun(string mode, int totalItems, DateTimeOffset startedAt)
  {
    using var cmd = new SqliteCommand(
      @"INSERT INTO desynth_runs (started_at, mode, total_items)
        VALUES (@started, @mode, @total);
        SELECT last_insert_rowid();",
      _connection);
    cmd.Parameters.AddWithValue("@started", startedAt.ToUnixTimeSeconds());
    cmd.Parameters.AddWithValue("@mode", mode);
    cmd.Parameters.AddWithValue("@total", totalItems);
    return (long)(cmd.ExecuteScalar() ?? 0L);
  }

  /// <summary>
  /// Updates a run's total_items. Auto-continue refills the queue mid-run when
  /// the desynth window repopulates, so the total grows past the initial count.
  /// </summary>
  internal void UpdateTotalItems(long runId, int totalItems)
  {
    using var cmd = new SqliteCommand(
      @"UPDATE desynth_runs
        SET total_items = @total
        WHERE id = @id;",
      _connection);
    cmd.Parameters.AddWithValue("@total", totalItems);
    cmd.Parameters.AddWithValue("@id", runId);
    cmd.ExecuteNonQuery();
  }

  /// <summary>Marks a run as complete. Sets ended_at; aborted_reason left null.</summary>
  internal void EndRun(long runId, DateTimeOffset endedAt)
  {
    using var cmd = new SqliteCommand(
      @"UPDATE desynth_runs
        SET ended_at = @ended
        WHERE id = @id;",
      _connection);
    cmd.Parameters.AddWithValue("@ended", endedAt.ToUnixTimeSeconds());
    cmd.Parameters.AddWithValue("@id", runId);
    cmd.ExecuteNonQuery();
  }

  /// <summary>Marks a run as aborted with a reason string.</summary>
  internal void AbortRun(long runId, DateTimeOffset endedAt, string reason)
  {
    using var cmd = new SqliteCommand(
      @"UPDATE desynth_runs
        SET ended_at = @ended, aborted_reason = @reason
        WHERE id = @id;",
      _connection);
    cmd.Parameters.AddWithValue("@ended", endedAt.ToUnixTimeSeconds());
    cmd.Parameters.AddWithValue("@reason", reason);
    cmd.Parameters.AddWithValue("@id", runId);
    cmd.ExecuteNonQuery();
  }

  // desynth_yields serves as the melt receipt trail; the bell stage scans bags directly via the Hawk gate.

  /// <summary>
  /// Returns distinct item variants produced by the given melt runs so the bell stage can
  /// admit yields produced within a committed Round.
  ///
  /// <para>Reads <c>desynth_yields</c> via <c>ix_desynth_yields_run</c>. Run IDs are
  /// <c>long</c> values inlined into <c>IN (...)</c> (safe from injection); an empty list
  /// short-circuits cleanly without querying.</para>
  /// </summary>
  internal HashSet<(uint ItemId, bool IsHq)> YieldVariantsForRuns(IReadOnlyList<long> runIds)
  {
    var variants = new HashSet<(uint, bool)>();
    if (runIds.Count == 0) return variants;

    using var cmd = new SqliteCommand(
      $@"SELECT DISTINCT yield_item_id, yield_is_hq
         FROM desynth_yields
         WHERE run_id IN ({string.Join(",", runIds)});",
      _connection);

    using var reader = cmd.ExecuteReader();
    while (reader.Read())
      variants.Add(((uint)reader.GetInt64(0), reader.GetInt32(1) != 0));
    return variants;
  }

  /// <summary>Inserts a yield event. Called by DesynthYieldTracker.</summary>
  internal void InsertYield(DesynthYield yield)
  {
    using var cmd = new SqliteCommand(
      @"INSERT INTO desynth_yields
          (run_id, attempt_seq, source_item_id, source_is_hq,
           yield_item_id, yield_qty, yield_is_hq, captured_at)
        VALUES
          (@run, @seq, @src, @srchq,
           @yield, @qty, @yieldhq, @captured);",
      _connection);
    cmd.Parameters.AddWithValue("@run", yield.RunId);
    cmd.Parameters.AddWithValue("@seq", yield.AttemptSeq);
    cmd.Parameters.AddWithValue("@src", yield.SourceItemId);
    cmd.Parameters.AddWithValue("@srchq", yield.SourceIsHq ? 1 : 0);
    cmd.Parameters.AddWithValue("@yield", yield.YieldItemId);
    cmd.Parameters.AddWithValue("@qty", yield.YieldQty);
    cmd.Parameters.AddWithValue("@yieldhq", yield.YieldIsHq ? 1 : 0);
    cmd.Parameters.AddWithValue("@captured", yield.CapturedAt.ToUnixTimeSeconds());
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// Reads recent yield rows, joined with their run's started_at for the
  /// Desynth Yields tab. Sorted captured_at DESC. Paginated by limit/offset.
  /// </summary>
  internal List<DesynthYieldRow> ReadRecent(int limit, int offset)
  {
    var results = new List<DesynthYieldRow>();
    using var cmd = new SqliteCommand(
      @"SELECT y.id, y.run_id, y.attempt_seq,
               y.source_item_id, y.source_is_hq,
               y.yield_item_id, y.yield_qty, y.yield_is_hq,
               y.captured_at, r.started_at
        FROM desynth_yields y
        JOIN desynth_runs r ON r.id = y.run_id
        ORDER BY y.captured_at DESC
        LIMIT @limit OFFSET @offset;",
      _connection);
    cmd.Parameters.AddWithValue("@limit", limit);
    cmd.Parameters.AddWithValue("@offset", offset);

    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      results.Add(new DesynthYieldRow
      {
        Id = reader.GetInt64(0),
        RunId = reader.GetInt64(1),
        AttemptSeq = reader.GetInt32(2),
        SourceItemId = (uint)reader.GetInt64(3),
        SourceIsHq = reader.GetInt32(4) != 0,
        YieldItemId = (uint)reader.GetInt64(5),
        YieldQty = reader.GetInt32(6),
        YieldIsHq = reader.GetInt32(7) != 0,
        CapturedAt = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(8)),
        RunStartedAt = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(9)),
      });
    }
    return results;
  }

  /// <summary>Total yield row count - for the tab's pagination footer.</summary>
  internal long Count()
  {
    using var cmd = new SqliteCommand("SELECT COUNT(*) FROM desynth_yields;", _connection);
    return (long)(cmd.ExecuteScalar() ?? 0L);
  }

  /// <summary>
  /// One yield row's realizable gil: the best market evidence (local, then
  /// community) floored by what the counter pays. The tab's rollup and the
  /// tribunal's per-attempt spread both price a melt with this, so they cannot
  /// disagree about what a melt was worth.
  /// </summary>
  private const string YieldValueExpr =
    @"MAX(COALESCE(p.unit_price, c.unit_price, 0),
                     COALESCE(v.unit_price, 0))";

  /// <summary>The three price rungs <see cref="YieldValueExpr"/> reads, in its order.</summary>
  private const string YieldPriceJoins =
    @"LEFT JOIN last_sale_prices p ON p.item_id = y.yield_item_id AND p.is_hq = y.yield_is_hq
        LEFT JOIN community_mat_prices c ON c.item_id = y.yield_item_id AND c.is_hq = y.yield_is_hq
        LEFT JOIN vendor_mat_prices v ON v.item_id = y.yield_item_id";

  /// <summary>
  /// Per-source-item rollup for the Desynth tab: how many times each item
  /// was desynthed and what the yields were worth. An attempt = one
  /// (run_id, attempt_seq) pair.
  ///
  /// <para><b>Market evidence is local, then community.</b> Our own boards price what
  /// we have actually sold; <see cref="MeltYieldPrices"/> fills the rest from
  /// Universalis DC sales. Local wins wherever it exists - the community weight is a
  /// fallback, never an override.</para>
  ///
  /// <para><b>Vendor floor.</b> Realizable value is <c>MAX(best market evidence,
  /// vendor price)</c> because vendor gil is guaranteed whether or not a material trades on
  /// the market board; items with neither read 0.</para>
  ///
  /// <para><b>Elemental catalysts stay 0 gil.</b> Shards, crystals, and clusters (item IDs
  /// 2-19) are excluded from community fetches and vendor worklists and carry PriceLow 0,
  /// so they evaluate to 0 intentionally. Any other yield reading 0 is awaiting community
  /// pricing in <see cref="MeltYieldPrices.MaterialsNeedingPrice"/>.</para>
  /// </summary>
  internal List<DesynthSourceSummary> ReadSourceSummary(long sinceUnixSeconds)
  {
    var results = new List<DesynthSourceSummary>();
    using var cmd = new SqliteCommand(
      $@"SELECT y.source_item_id, y.source_is_hq,
               COUNT(DISTINCT y.run_id || '-' || y.attempt_seq) AS attempts,
               SUM(y.yield_qty * {YieldValueExpr}) AS yield_value,
               SUM(CASE WHEN p.unit_price IS NOT NULL
                         AND COALESCE(p.unit_price, 0) >= COALESCE(v.unit_price, 0)
                        THEN y.yield_qty * {YieldValueExpr} ELSE 0 END) AS own_value,
               SUM(CASE WHEN p.unit_price IS NULL AND c.unit_price IS NOT NULL
                         AND COALESCE(c.unit_price, 0) >= COALESCE(v.unit_price, 0)
                        THEN y.yield_qty * {YieldValueExpr} ELSE 0 END) AS community_value,
               SUM(CASE WHEN COALESCE(v.unit_price, 0) > COALESCE(p.unit_price, c.unit_price, 0)
                        THEN y.yield_qty * {YieldValueExpr} ELSE 0 END) AS vendor_value
        FROM desynth_yields y
        {YieldPriceJoins}
        WHERE y.captured_at >= @since
        GROUP BY y.source_item_id, y.source_is_hq
        ORDER BY attempts DESC;",
      _connection);
    cmd.Parameters.AddWithValue("@since", sinceUnixSeconds);

    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      results.Add(new DesynthSourceSummary
      {
        SourceItemId = (uint)reader.GetInt64(0),
        SourceIsHq = reader.GetInt32(1) != 0,
        Attempts = reader.GetInt32(2),
        YieldValue = reader.IsDBNull(3) ? 0 : reader.GetInt64(3),
        OwnValue = reader.IsDBNull(4) ? 0 : reader.GetInt64(4),
        CommunityValue = reader.IsDBNull(5) ? 0 : reader.GetInt64(5),
        VendorValue = reader.IsDBNull(6) ? 0 : reader.GetInt64(6),
      });
    }
    return results;
  }

  /// <summary>
  /// Per-source-item melt rollup with min/max spread across individual attempts.
  /// Uses the same price joins and <c>MAX(market, vendor)</c> floor as
  /// <see cref="ReadSourceSummary"/> so summary cells and case pages agree; returns all
  /// zeroes when no attempts exist.
  /// </summary>
  internal (int Attempts, long Average, long Low, long High) SourceRollup(uint itemId, bool isHq)
  {
    var perAttempt = new List<long>();
    using (var cmd = new SqliteCommand(
      $@"SELECT SUM(y.yield_qty * {YieldValueExpr}) AS attempt_value
        FROM desynth_yields y
        {YieldPriceJoins}
        WHERE y.source_item_id = @iid AND y.source_is_hq = @hq
        GROUP BY y.run_id, y.attempt_seq;",
      _connection))
    {
      cmd.Parameters.AddWithValue("@iid", (long)itemId);
      cmd.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
      using var reader = cmd.ExecuteReader();
      while (reader.Read())
        perAttempt.Add(reader.IsDBNull(0) ? 0 : reader.GetInt64(0));
    }

    if (perAttempt.Count == 0) return (0, 0, 0, 0);
    var total = 0L;
    var low = long.MaxValue;
    var high = long.MinValue;
    foreach (var v in perAttempt)
    {
      total += v;
      if (v < low) low = v;
      if (v > high) high = v;
    }
    return (perAttempt.Count, total / perAttempt.Count, low, high);
  }

  /// <summary>
  /// Yield materials still missing a weight - the community fetch's worklist.
  /// The rule lives in <see cref="MeltYieldPrices"/>; this only lends the
  /// connection.
  /// </summary>
  internal List<(uint ItemId, bool IsHq)> MaterialsNeedingCommunityPrice(long nowUnixSeconds)
    => MeltYieldPrices.MaterialsNeedingPrice(_connection, nowUnixSeconds);

  /// <summary>Records one material's community weight. See <see cref="MeltYieldPrices"/>.</summary>
  internal void UpsertCommunityPrice(uint itemId, bool isHq, long unitPrice, long fetchedAt)
    => MeltYieldPrices.UpsertPrice(_connection, itemId, isHq, unitPrice, fetchedAt);

  /// <summary>
  /// Yield materials with no counter price yet - the sheet fill's worklist. The rule
  /// lives in <see cref="MeltYieldPrices"/>; this only lends the connection.
  /// </summary>
  internal List<uint> MaterialsNeedingVendorPrice()
    => MeltYieldPrices.MaterialsNeedingVendorPrice(_connection);

  /// <summary>Records one material's counter price - the melt scale's floor rung.</summary>
  internal void UpsertVendorPrice(uint itemId, long unitPrice, long filledAt)
    => MeltYieldPrices.UpsertVendorPrice(_connection, itemId, unitPrice, filledAt);
}

/// <summary>
/// Per-source-item rollup row for the Desynth tab.
/// </summary>
internal sealed class DesynthSourceSummary
{
  public uint SourceItemId { get; init; }
  public bool SourceIsHq { get; init; }
  public int Attempts { get; init; }
  /// <summary>Total yield value across all attempts (cached prices, 0 = unknown).</summary>
  public long YieldValue { get; init; }
  /// <summary>The slice of <see cref="YieldValue"/> priced by your own sale book.</summary>
  public long OwnValue { get; init; }
  /// <summary>The slice priced by the DC community rung (the "~" witness).</summary>
  public long CommunityValue { get; init; }
  /// <summary>The slice priced by the vendor floor - realizable, never a valuation.</summary>
  public long VendorValue { get; init; }
}

/// <summary>
/// Provenance formatting for per-source desynth yield values across Own, Community, and
/// Vendor price rungs. Chooses the dominant contributing rung (ties prefer stronger
/// witnesses: Own &gt; Community &gt; Vendor) and formats the hover breakdown.
/// </summary>
internal static class DesynthWitness
{
  internal enum Rung { None, Own, Community, Vendor }

  /// <summary>Which rung priced the most of the value. Ties keep the stronger witness.</summary>
  internal static Rung Dominant(long own, long community, long vendor)
  {
    if (own <= 0 && community <= 0 && vendor <= 0) return Rung.None;
    if (own >= community && own >= vendor) return Rung.Own;
    return community >= vendor ? Rung.Community : Rung.Vendor;
  }

  /// <summary>The house provenance grammar: bare = your sale, "~" = DC, "(vendor)" = the floor.</summary>
  internal static string Mark(long perAttempt, long own, long community, long vendor)
    => Dominant(own, community, vendor) switch
    {
      Rung.Community => $"~{perAttempt:N0}",
      Rung.Vendor => $"{perAttempt:N0} (vendor)",
      Rung.Own => $"{perAttempt:N0}",
      _ => "?",
    };

  /// <summary>One hover line naming every price source that contributed.</summary>
  internal static string Hover(long own, long community, long vendor)
  {
    var parts = new List<string>(3);
    if (own > 0) parts.Add($"your sales ({own:N0}g)");
    if (community > 0) parts.Add($"DC sales (~{community:N0}g)");
    if (vendor > 0) parts.Add($"vendor ({vendor:N0}g)");
    return parts.Count == 0
      ? "No price data for these materials yet."
      : $"Priced from: {string.Join(", ", parts)}.";
  }
}

/// <summary>
/// Joined row used by the Desynth Yields tab - yield + run start time.
/// </summary>
internal sealed class DesynthYieldRow
{
  public long Id { get; init; }
  public long RunId { get; init; }
  public int AttemptSeq { get; init; }
  public uint SourceItemId { get; init; }
  public bool SourceIsHq { get; init; }
  public uint YieldItemId { get; init; }
  public int YieldQty { get; init; }
  public bool YieldIsHq { get; init; }
  public DateTimeOffset CapturedAt { get; init; }
  public DateTimeOffset RunStartedAt { get; init; }
}
