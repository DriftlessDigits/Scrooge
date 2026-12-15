using System;
using System.Collections.Generic;
using System.IO;
using ECommons.DalamudServices;
using Microsoft.Data.Sqlite;
using Scrooge.Capture;

namespace Scrooge;

/// <summary>
/// SQLite-backed persistent storage for gil tracking data and quotes. All database access
/// goes through this class - no other file touches SQL. The class is split
/// across <c>GilStorage.*.cs</c> partials, one per table family; this file
/// holds the connection itself and the lifecycle that opens, resets, prunes
/// and closes it.
/// </summary>
internal static partial class GilStorage
{
  private static SqliteConnection? _connection;

  internal static string DbPath => Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "scrooge.db");

  /// <summary>The shared SQLite connection. Borrowers must not Dispose it.</summary>
  internal static SqliteConnection Connection =>
    _connection ?? throw new InvalidOperationException(
      "GilStorage is not initialized — Initialize() failed or Dispose() already ran");

  /// <summary>
  /// Whether storage is open and migrated. False before <c>Initialize()</c>, after a failed
  /// <c>Initialize()</c>, and after <c>Dispose()</c>.
  ///
  /// <para>Failed initialization disposes and nulls the connection so <see cref="Connection"/>
  /// throws rather than serving a half-migrated schema, allowing startup to skip dependent
  /// subsystems cleanly. Also queried via reflection by <c>Scrooge.Bench</c> as an entry-point
  /// invariant - preserve the property name and signature.</para>
  /// </summary>
  internal static bool StorageAvailable => _connection != null;

  // =========================================================================
  // Lifecycle
  // =========================================================================

  /// <summary>
  /// Opens the database, runs bootstrap (tables, migration, seeds), and prunes.
  /// Called once from Plugin constructor.
  ///
  /// <para>FAIL CLOSED: if the climb or the prune throws, the connection is disposed
  /// and dropped before the exception leaves. A half-migrated database is not a
  /// degraded database to read around - it is one whose shape no longer matches what
  /// the queries believe, and every read off it is a wrong answer wearing numbers.</para>
  /// </summary>
  internal static void Initialize()
  {
    Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
    _connection = new SqliteConnection($"Data Source={DbPath}");

    try
    {
      _connection.Open();

      // WAL mode prevents SQLITE_BUSY when the hook writes on the game thread while the UI reads on the draw thread
      using (var walCmd = new SqliteCommand("PRAGMA journal_mode=WAL;", _connection))
        walCmd.ExecuteNonQuery();

      // All first-time setup lives in the bootstrap file; the ladder is Dalamud-free
      // and receives its live logging and JSON-import hooks explicitly per run.
      GilStorageBootstrap.Run(_connection, Plugin.Clock, options: LiveBootstrapOptions());

      Prune();
    }
    catch
    {
      try { _connection.Dispose(); } catch { /* the failure that matters is the one on its way out */ }
      _connection = null;
      throw;
    }
  }

  /// <summary>
  /// Legacy JSON v1 importer invoked by <see cref="GilStorageBootstrap"/> through the
  /// <c>JsonImporter</c> seam: reads <c>gil_data.json</c> and inserts via this class while
  /// bootstrap owns the transaction, <c>.bak</c> rename, and retry semantics.
  /// </summary>
  private sealed class LegacyGilData
  {
    public System.Collections.Generic.List<SaleRecord> Sales { get; set; } = [];
    public System.Collections.Generic.List<GilSnapshot> GilHistory { get; set; } = [];
    public System.Collections.Generic.List<MarketSnapshot> MarketHistory { get; set; } = [];
    public System.Collections.Generic.List<ListingRecord> CurrentListings { get; set; } = [];
  }

  private static BootstrapOptions LiveBootstrapOptions() => new(
    LogInfo: m => Svc.Log.Info(m),
    LogDebug: m => Svc.Log.Debug(m),
    LogError: (m, ex) => Svc.Log.Error(ex, m),
    JsonDirProvider: () => Plugin.PluginInterface.GetPluginConfigDirectory(),
    JsonImporter: ImportLegacyJson);

  private static bool ImportLegacyJson(string jsonPath)
  {
    var json = File.ReadAllText(jsonPath);
    var data = System.Text.Json.JsonSerializer.Deserialize<LegacyGilData>(json);
    if (data == null) return false; // Corrupt/empty - fail, retry next time

    foreach (var sale in data.Sales)
      Book(Booking.Item(sale.SaleTimestamp, "earned", GilSources.RetainerSale, sale.TotalGil,
          itemId: sale.ItemId, itemName: sale.ItemName, category: sale.Category,
          quantity: sale.Quantity, unitPrice: sale.UnitPrice, isHq: sale.IsHQ,
          counterparty: sale.BuyerName, retainerName: sale.RetainerName, walletBacked: false));

    foreach (var snap in data.GilHistory)
    {
      var snapshotId = InsertGilSnapshot(snap.Timestamp, snap.PlayerGil, "pinch_run");
      foreach (var (name, gil) in snap.RetainerGil)
        InsertRetainerSnapshot(snapshotId, name, gil);
    }

    foreach (var ms in data.MarketHistory)
      InsertMarketSnapshot(ms.Timestamp, ms.ItemCount,
          ms.TotalListingValue, ms.AverageListingAgeDays, "full");

    foreach (var listing in data.CurrentListings)
      UpsertListing(listing.RetainerName, listing.SlotIndex,
          listing.ItemId, listing.ItemName, listing.Category,
          listing.UnitPrice, listing.Quantity, listing.IsHQ,
          listing.FirstSeenTimestamp, listing.LastUpdatedTimestamp);

    Svc.Log.Info($"[GilTrack] Migrated {data.Sales.Count} sales, " +
        $"{data.GilHistory.Count} snapshots from JSON to SQLite. Backup: gil_data.json.bak");
    return true;
  }

  /// <summary>Begins a transaction. Caller must Commit() or Dispose() to rollback.</summary>
  internal static SqliteTransaction BeginTransaction() => _connection!.BeginTransaction();

  /// <summary>Drops all tables, restores JSON backup if available, and re-runs bootstrap. Debug only.</summary>
  internal static void ResetDatabase()
  {
    // Derive the drop list from the live schema - a hardcoded list goes stale
    // every migration, leaving orphan tables at user_version 0 that make the
    // re-run migrations throw.
    var tables = SchemaGuards.UserTables(Connection);

    foreach (var table in tables)
    {
      using var cmd = new SqliteCommand($"DROP TABLE IF EXISTS {table}", _connection);
      cmd.ExecuteNonQuery();
    }
    using var pragma = new SqliteCommand("PRAGMA user_version = 0;", _connection);
    pragma.ExecuteNonQuery();

    // Restore JSON backup so migration can re-run
    var jsonPath = Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "gil_data.json");
    var bakPath = jsonPath + ".bak";
    if (!File.Exists(jsonPath) && File.Exists(bakPath))
      File.Move(bakPath, jsonPath);

    GilStorageBootstrap.Run(_connection!, Plugin.Clock, options: LiveBootstrapOptions());
    _categoryGroupCache = null;
    Prune();
  }

  /// <summary>Closes the database connection. Called from Plugin.Dispose().</summary>
  internal static void Dispose()
  {
    _connection?.Close();
    _connection?.Dispose();
    _connection = null;
  }

  // =========================================================================
  // Sitrep - one-paste diagnostics
  // =========================================================================

  /// <summary>
  /// Reads every scalar count quoted in the sitrep diagnostic dump in one pass so all SQL
  /// stays inside <see cref="GilStorage"/>.
  /// </summary>
  internal static SitrepCounts ReadSitrepCounts() => new(
    Scalar("SELECT COUNT(*) FROM listings"),
    Scalar("SELECT SUM(unit_price * MAX(quantity, 1)) FROM listings"),
    Scalar("SELECT venture_tokens FROM gil_snapshots WHERE venture_tokens IS NOT NULL ORDER BY timestamp DESC LIMIT 1"),
    Scalar("SELECT COUNT(*) FROM routing_receipts"),
    Scalar("SELECT COUNT(*) FROM routing_receipts WHERE executed_action IS NOT NULL"),
    Scalar("SELECT COUNT(*) FROM routing_receipts WHERE player_overrode = 1"),
    Scalar("SELECT COUNT(*) FROM routing_overrides"),
    Scalar("SELECT COUNT(*) FROM triage_flags WHERE status = 'open'"),
    Scalar("SELECT COUNT(*) FROM desynth_runs"),
    Scalar("SELECT COUNT(*) FROM market_events"));

  /// <summary>Returns 0 on NULL (empty table aggregate, or no row at all).</summary>
  private static long Scalar(string sql) => SchemaGuards.Scalar(Connection, sql);

  // =========================================================================
  // Maintenance - the retention sweep (runs on every startup)
  // =========================================================================

  /// <summary>
  /// Runs <see cref="Retention"/> against the open connection and logs what it shed.
  /// Retention rules live in <see cref="Retention"/> (Dalamud-free, tested).
  /// <c>transactions</c> is never pruned; the income ledger retains full history.
  /// </summary>
  private static void Prune()
  {
    var r = Retention.Run(Connection, Plugin.Clock.UnixSeconds());
    if (r.GilSnapshotsThinned + r.MarketSnapshotsThinned + r.DecisionsDropped + r.RoundsDropped > 0)
      Svc.Log.Info($"[Prune] Thinned {r.GilSnapshotsThinned} gil and {r.MarketSnapshotsThinned} market snapshots past 30 days; "
                 + $"dropped {r.DecisionsDropped} banked decisions and {r.RoundsDropped} round headers past 90 days");
  }
}
