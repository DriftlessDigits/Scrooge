using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE LADDER CLIMBS FOR REAL (Drift, 08-22 pre-ship: "can we test the migrations?
/// and the behavior on both an empty and decently filled db?"). The bootstrap went
/// Dalamud-free for exactly this file: these tests run the ACTUAL ladder - every
/// rung, real DDL, real data migrations - against a real temp SQLite database.
///
/// <para>The two shapes v3.0.0.0 will actually land on:</para>
/// <list type="bullet">
/// <item>A FRESH INSTALL - user_version 0, no JSON, nothing. The whole ladder must
/// climb in one Run and produce the complete current schema.</item>
/// <item>A 2.6.2.0-ERA DATABASE (the household's second install) - user_version 12,
/// months of transactions and quality-blind last_sale_prices. One leap of 34 rungs,
/// with the destructive V13 quality split and V23's phantom sweep in the middle, and
/// every row of that history must come out the far side.</item>
/// </list>
///
/// <para>The era fixture is built by the ladder ITSELF (Run with a ceiling of 12):
/// the rungs are append-only history, so rungs 1..12 of today's ladder ARE the
/// schema 2.6.2.0 shipped. No hand-maintained DDL snapshot to rot.</para>
/// </summary>
public class MigrationClimbTests : IDisposable
{
  /// <summary>The ladder's top rung. Bump when a migration lands - the climb tests
  /// asserting this is what catches a rung added without a stamp.</summary>
  private const int CurrentVersion = 61;

  /// <summary>The schema version v2.6.2.0 stamped (read from the tag's bootstrap).</summary>
  private const int V262Version = 12;

  private readonly string _path = Path.Combine(Path.GetTempPath(), $"scrooge_climb_{Guid.NewGuid():N}.db");
  private readonly SqliteConnection _connection;

  public MigrationClimbTests()
  {
    _connection = new SqliteConnection($"Data Source={_path}");
    _connection.Open();
  }

  public void Dispose()
  {
    _connection.Dispose();
    SqliteConnection.ClearAllPools();
    try { File.Delete(_path); } catch { /* temp file */ }
    GC.SuppressFinalize(this);
  }

  private void Exec(string sql)
  {
    using var cmd = new SqliteCommand(sql, _connection);
    cmd.ExecuteNonQuery();
  }

  private string ScalarText(string sql) =>
    new SqliteCommand(sql, _connection).ExecuteScalar()?.ToString() ?? "";

  private long Scalar(string sql)
  {
    using var cmd = new SqliteCommand(sql, _connection);
    return Convert.ToInt64(cmd.ExecuteScalar());
  }

  private int SchemaVersion() => (int)Scalar("PRAGMA user_version;");

  private bool TableExists(string name)
  {
    using var cmd = new SqliteCommand(
      "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @n;", _connection);
    cmd.Parameters.AddWithValue("@n", name);
    return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
  }

  private bool ColumnExists(string table, string column)
  {
    using var cmd = new SqliteCommand($"PRAGMA table_info({table});", _connection);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
      if (string.Equals(reader.GetString(1), column, StringComparison.Ordinal))
        return true;
    return false;
  }

  /// <summary>Every table the current machine reads or writes. A rung that forgets
  /// one fails here by name instead of as a runtime SqliteException in the field.</summary>
  private static readonly string[] CurrentTables =
  [
    "transactions", "listings", "gil_snapshots", "retainer_snapshots",
    "market_snapshots", "category_groups", "quotes", "last_sale_prices",
    "desynth_runs", "desynth_yields", "triage_flags", "routing_overrides",
    "venture_returns", "universalis_stats", "market_board_snapshot",
    "market_events", "decision_receipts", "routing_receipts",
    "own_listing_writes", "sale_history", "community_history",
    "community_history_sales", "pull_intents", "contest_receipts",
    "decision_cache", "round_runs", "round_log", "coffer_pulls",
    "community_mat_prices", "vendor_mat_prices", "audit_floors",
  ];

  // ==========================================================================
  // The fresh install
  // ==========================================================================

  [Fact]
  public void EmptyDb_TheWholeLadderClimbsToTheCurrentSchema()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock());

    Assert.Equal(CurrentVersion, SchemaVersion());
    foreach (var table in CurrentTables)
      Assert.True(TableExists(table), $"table missing after fresh climb: {table}");

    // V50: the retainer sale's city rides on the transactions row.
    Assert.True(ColumnExists("transactions", "market_city"), "V50 market_city missing");
    Assert.True(ColumnExists("transactions", "context"), "V52 context missing");

    // The fresh install is not a blank stare: the quote board seeds on rung 1.
    Assert.True(Scalar("SELECT COUNT(*) FROM quotes") > 0, "quotes did not seed");
  }

  [Fact]
  public void EmptyDb_ASecondRunIsANoOp()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock());
    var quotes = Scalar("SELECT COUNT(*) FROM quotes");

    GilStorageBootstrap.Run(_connection, new SystemClock()); // startup number two

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.Equal(quotes, Scalar("SELECT COUNT(*) FROM quotes")); // no double seed
  }

  // ==========================================================================
  // The 2.6.2.0-era one-leap (the second install's upgrade)
  // ==========================================================================

  /// <summary>Builds the v2.6.2.0 shape and fills it like a lived-in install.</summary>
  private void BuildV262EraDb()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock(), ceiling: V262Version);
    Assert.Equal(V262Version, SchemaVersion());

    // FIXTURE FIDELITY: today's base rungs create tables in their MODERN shape
    // (the base DDL is current-at-birth, and V13's rebuild tolerates either),
    // but a real 2.6-era database was born under old DLLs and carries the
    // genuinely quality-blind last_sale_prices. Restore that truth so the leap
    // exercises the destructive V13 split the way that live upgrade will.
    Exec("DROP TABLE last_sale_prices;");
    Exec(@"CREATE TABLE last_sale_prices (
             item_id INTEGER PRIMARY KEY,
             unit_price INTEGER NOT NULL,
             timestamp INTEGER NOT NULL);");
    Assert.False(ColumnExists("last_sale_prices", "is_hq"),
      "fixture is not 2.6-era: last_sale_prices already split");

    // A lived-in book: sales both qualities, a legacy last-sale row whose
    // transactions were pruned (V13 must carry it as NQ), and an open flag from
    // a producer that died with the lane rewrite (V17 must close it).
    Exec(@"INSERT INTO transactions (timestamp, direction, source, amount, item_id,
             item_name, category, quantity, unit_price, is_hq, retainer_name, counterparty)
           VALUES (1750000000, 'earned', 'retainer_sale', 12299, 21770,
             'Silvergrace Ring', 'Ring', 1, 12299, 1, 'Kif', 'Buyer'),
                  (1750000100, 'earned', 'retainer_sale', 78, 12567,
             'Griffin Leather', 'Leather', 1, 78, 0, 'Kif', 'Buyer'),
                  (1750000200, 'spent', 'market_purchase', 5000, 0,
             '', '', 0, 0, 0, '', '');");
    Exec("INSERT INTO last_sale_prices (item_id, unit_price, timestamp) VALUES (99001, 4444, 1749000000);");
    Exec(@"INSERT INTO triage_flags (created_at, item_id, retainer_name, slot_index,
             reason, detail, old_price, flagged_price, status)
           VALUES (1750000300, 21770, 'Kif', 1, 'upward_held', 'legacy producer', 100, 200, 'open');");
    Exec("INSERT INTO gil_snapshots (timestamp, player_gil, source) VALUES (1750000400, 1000000, 'pinch_run');");
  }

  [Fact]
  public void V51_TheVendorSaleDoubleBookCollapsesToOneSource()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock(), ceiling: 50);
    // A sale both witnesses booked: the executor's row (stack of 2) and the chat row (read as 1).
    Exec("INSERT INTO transactions (timestamp, direction, source, amount, item_id, quantity) VALUES (1000, 'earned', 'vendor_sale', 24, 5057, 2);");
    Exec("INSERT INTO transactions (timestamp, direction, source, amount, item_id, quantity) VALUES (1001, 'earned', 'npc_sale', 24, 5057, 1);");
    // A hand-vendored sale only the chat saw.
    Exec("INSERT INTO transactions (timestamp, direction, source, amount, item_id, quantity) VALUES (2000, 'earned', 'npc_sale', 4, 4321, 1);");
    // Same item and gil, but a different sale hours later - not a twin.
    Exec("INSERT INTO transactions (timestamp, direction, source, amount, item_id, quantity) VALUES (9000, 'earned', 'npc_sale', 24, 5057, 1);");

    GilStorageBootstrap.Run(_connection, new SystemClock());

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.Equal(0, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'npc_sale'"));
    Assert.Equal(3, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'vendor_sale'"));
    Assert.Equal(52, Scalar("SELECT SUM(amount) FROM transactions"));
    Assert.Equal(2, Scalar("SELECT quantity FROM transactions WHERE timestamp = 1000"));
  }

  [Fact]
  public void V53_OnlyBellSizedCatchallRowsBesideARetainerSnapshotBecomeTransfers()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock(), ceiling: 52);
    Exec("INSERT INTO gil_snapshots (id, timestamp, player_gil, source) VALUES (1, 10000, 5, 'pinch_run');");
    Exec("INSERT INTO retainer_snapshots (snapshot_id, retainer_name, gil) VALUES (1, 'Holder', 1);");
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (10100, 'earned', 'catchall', 6554001);"); // the sweep
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (10120, 'spent', 'catchall', 303);");     // a teleport right after the bell
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (20000, 'spent', 'catchall', 13374460);"); // big, but no bell near it
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (10200, 'earned', 'vendor_sale', 9000);");  // named already

    GilStorageBootstrap.Run(_connection, new SystemClock());

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'retainer_transfer'"));
    Assert.Equal(6554001, Scalar("SELECT amount FROM transactions WHERE source = 'retainer_transfer'"));
    Assert.Equal(2, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'catchall_legacy'")); // V55 shelves the unwitnessed leftovers
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'retainer_transfer' AND context LIKE 'V53 re-file%'"));
  }

  [Fact]
  public void V54_AWalletSizedCatchallRowBesideAMatchingSnapshotIsAPhantom()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock(), ceiling: 53);
    Exec("INSERT INTO gil_snapshots (timestamp, player_gil, source) VALUES (50000, 13374460, 'logout');");
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (50001, 'spent', 'catchall', 13374460);"); // the zero read
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (50002, 'spent', 'catchall', 752);");      // a real fee
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (90000000, 'spent', 'catchall', 13374460);"); // same amount, no snapshot near

    GilStorageBootstrap.Run(_connection, new SystemClock());

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'phantom_read'"));
    Assert.Equal(50001, Scalar("SELECT timestamp FROM transactions WHERE source = 'phantom_read'"));
    Assert.Equal(2, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'catchall_legacy'")); // V55 shelves the unwitnessed leftovers
  }

  [Fact]
  public void V55_ZonedSpendsBecomeTeleportsAndTheUnwitnessedRestLeavesTheQueue()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock(), ceiling: 54);
    Exec("INSERT INTO gil_snapshots (timestamp, player_gil, source) VALUES (60001, 500000, 'zone_change');");
    Exec("INSERT INTO gil_snapshots (timestamp, player_gil, source) VALUES (70000, 500000, 'summoning_bell');");
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (60000, 'spent', 'catchall', 376);");   // zoned 1s later: teleport
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (60001, 'spent', 'catchall', 25);");    // zoned 0s later: teleport too - amount is not consulted
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (59990, 'spent', 'catchall', 752);");   // zoned 11s later: not close enough
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (60000, 'earned', 'catchall', 1000);"); // an earn beside a zone change is not a teleport
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (69999, 'spent', 'catchall', 303);");   // a bell, not a zone
    Exec("INSERT INTO transactions (timestamp, direction, source, amount, context) VALUES (80000, 'spent', 'catchall', 303, 'chat [57] You spent 303 gil.');"); // witnessed: stays in the queue

    GilStorageBootstrap.Run(_connection, new SystemClock());

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.Equal(2, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'teleport'"));
    Assert.Equal(2, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'teleport' AND context LIKE 'V55 re-file: zone_change%'"));
    Assert.Equal(3, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'catchall_legacy'"));
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'catchall'"));
    Assert.Equal(80000, Scalar("SELECT timestamp FROM transactions WHERE source = 'catchall'"));
  }

  [Fact]
  public void V56_OneSaleUnderTwoRetainerNamesKeepsTheEarlierRow()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock(), ceiling: 55);
    const string Sale = "INSERT INTO transactions (timestamp, direction, source, amount, item_id, quantity, retainer_name, counterparty, is_pending) VALUES ";
    Exec(Sale + "(70000, 'earned', 'retainer_sale', 1900, 5000, 1, 'Merchant', 'Togami', 0);");   // the sale
    Exec(Sale + "(70000, 'earned', 'retainer_sale', 1900, 5000, 1, 'Keeper', 'Togami', 0);");     // re-read under a stale name
    Exec(Sale + "(80000, 'earned', 'retainer_sale', 3832, 6000, 2, 'Seeker', 'Nightfox', 0);");   // the sale
    Exec(Sale + "(80000, 'earned', 'retainer_sale', 3832, 6000, 2, '', 'Nightfox', 0);");         // re-read under a blank name
    Exec(Sale + "(90000, 'earned', 'retainer_sale', 500, 7000, 1, 'Finder', 'Buyer', 0);");       // two stacks, one buyer, one second, one retainer
    Exec(Sale + "(90000, 'earned', 'retainer_sale', 500, 7000, 1, 'Finder', 'Buyer', 0);");       // - both real, both stay
    Exec(Sale + "(90000, 'earned', 'retainer_sale', 500, 7000, 1, '', 'Buyer', 1);");             // a pending chat row is not this rule's business

    GilStorageBootstrap.Run(_connection, new SystemClock());

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM transactions WHERE item_id = 5000"));
    Assert.Equal("Merchant", ScalarText("SELECT retainer_name FROM transactions WHERE item_id = 5000"));
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM transactions WHERE item_id = 6000"));
    Assert.Equal("Seeker", ScalarText("SELECT retainer_name FROM transactions WHERE item_id = 6000"));
    Assert.Equal(3, Scalar("SELECT COUNT(*) FROM transactions WHERE item_id = 7000"));
  }

  [Fact]
  public void V57_WitnessTableIgnoresRereadsAndKeepsGenuineRepeats()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock());
    const string W = "INSERT OR IGNORE INTO sale_witness (received_at, sale_ts, item_id, is_hq, quantity, total_gil, buyer, retainer_seen, repeat_no) VALUES ";
    Exec(W + "(100, 90000, 7000, 0, 1, 500, 'Buyer', 'Finder', 0);");
    Exec(W + "(100, 90000, 7000, 0, 1, 500, 'Buyer', 'Finder', 1);");   // second identical stack in the same packet
    Exec(W + "(200, 90000, 7000, 0, 1, 500, 'Buyer', '', 0);");         // the same history read again, blank name: ignored
    Exec(W + "(200, 90000, 7000, 0, 1, 500, 'Buyer', '', 1);");

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.Equal(2, Scalar("SELECT COUNT(*) FROM sale_witness"));
    Assert.Equal("Finder", ScalarText("SELECT retainer_seen FROM sale_witness WHERE repeat_no = 0"));
  }

  [Fact]
  public void V58_WalletWitnessTableTakesARow()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock());
    Exec("INSERT INTO gil_witness (ts, old_gil, new_gil, delta, territory, flags, addons, last_line) VALUES (100, 1000, 893, -107, 129, 'NormalConditions', 'ItemSearch', '[57] You purchase an island wolf fang.');");

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.Equal(-107, Scalar("SELECT delta FROM gil_witness"));
  }

  [Fact]
  public void V60_TheWalletAuditFloorIsWrittenOnceOnTheMigrationsOwnClock()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock(), ceiling: 59);
    // Pre-seam history the floor closes: a move nobody booked and a net row the wallet never backed.
    Exec("INSERT INTO gil_witness (ts, old_gil, new_gil, delta) VALUES (1000, 5000, 4893, -107);");
    Exec("INSERT INTO transactions (timestamp, direction, source, amount) VALUES (2000, 'earned', 'duty_reward', 5550);");
    var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
    var clock = FakeClock.AtUnix(1_700_000_000);
    GilStorageBootstrap.Run(_connection, clock, options: new BootstrapOptions(LogInfo: lines.Enqueue));

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM audit_floors"));
    var since = Scalar("SELECT since FROM audit_floors WHERE audit = 'wallet'");
    Assert.Equal(1_700_000_000, since);
    Assert.Contains(lines, l => l.StartsWith("[GilTrack] V60: wallet audit floor set at 1700000000 ")
      && l.Contains("closed 1 unexplained witness rows (107 gil) and 1 book rows without a wallet move, over 1 witnessed changes"));
    // The closed set stays in its tables and is judged nowhere.
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM gil_witness"));
    Assert.Equal((0L, 0L, 0L), (WalletAudit.Read(_connection).Changes, WalletAudit.Read(_connection).Unexplained, WalletAudit.Read(_connection).Unwitnessed));

    // A second startup, a day later, is a no-op: the stamp holds, the floor does not move.
    clock.Advance(TimeSpan.FromDays(1));
    GilStorageBootstrap.Run(_connection, clock);
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM audit_floors"));
    Assert.Equal(since, Scalar("SELECT since FROM audit_floors WHERE audit = 'wallet'"));
  }

  [Fact]
  public void V60_ReappliedSchemaKeepsTheFirstFloor()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock());
    var since = Scalar("SELECT since FROM audit_floors WHERE audit = 'wallet'");

    AuditFloorSchema.ApplyV60(_connection);
    Assert.False(AuditFloorSchema.SetFloor(_connection, AuditFloorSchema.Wallet, since + 86_400));

    Assert.Equal(since, AuditFloorSchema.Floor(_connection, AuditFloorSchema.Wallet));
  }

  /// <summary>Witness contexts from the real rows: Venture Capital at the bell (rows 9896 and 10712), My Big Break mid-melt (row 10746).</summary>
  private const string BellGilLine = "chat [62] You obtain 1,000 gil.; territory 649; flags NormalConditions|OccupiedSummoningBell";
  private const string BellItemLine = "chat [62] You obtain a pair of imperial boots of scouting.; territory 649; flags NormalConditions|OccupiedSummoningBell";
  private const string CrystalLine = "chat [57] You obtain an ice crystal.; territory 649; flags NormalConditions|Occupied39";

  /// <summary>Tuesday 2026-10-27 18:19:05 local, row 10712's second; inside the reset week that opened 10-27 08:00 UTC.</summary>
  private const long Oct27 = 1_793_143_145;

  private void Txn(long ts, string source, long amount, string context, string direction = "earned") =>
    Exec($"INSERT INTO transactions (timestamp, direction, source, amount, context) VALUES ({ts}, '{direction}', '{source}', {amount}, '{context}');");

  [Fact]
  public void V61_TheFirstWeeklyVentureCapitalAndMyBigBreakRefileAsChallengeLog()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock(), ceiling: 60);
    Txn(Oct27 - 7 * 86_400, "retainer_transfer", 1_000, BellGilLine);   // the week before: its own first
    Txn(Oct27, "retainer_transfer", 1_000, BellItemLine);                // the gil line came after the item line
    Txn(Oct27 + 1_273, "catchall", 2_000, CrystalLine);
    var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
    GilStorageBootstrap.Run(_connection, new SystemClock(), options: new BootstrapOptions(LogInfo: lines.Enqueue));

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.Equal(3, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'challenge_log'"));
    Assert.Equal(2, Scalar("SELECT COUNT(*) FROM transactions WHERE counterparty = 'Venture Capital'"));
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM transactions WHERE counterparty = 'My Big Break'"));
    Assert.Equal(1, Scalar($"SELECT COUNT(*) FROM transactions WHERE context = 'V61 re-file (My Big Break): {CrystalLine}'"));
    Assert.Contains(lines, l => l.Contains("V61: 3 rows re-filed as challenge_log (2 Venture Capital, 1 My Big Break)"));
    Assert.Contains(lines, l => l.Contains(" catchall -> challenge_log, 2,000; counterparty '' -> 'My Big Break', retainer '' -> ''"));

    // A second startup re-files nothing.
    Assert.Empty(ChallengeLogRefile.ApplyV61(_connection));
  }

  [Fact]
  public void V61_LeavesWhatIsNotTheFirstOfItsWeekOrNotTheSignature()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock());
    Txn(Oct27, "retainer_transfer", 1_000, BellGilLine);
    Txn(Oct27 + 600, "retainer_transfer", 1_000, BellGilLine);            // a second one that week: something else
    Txn(Oct27 + 900, "retainer_transfer", 1_000, "chat ; territory 649; flags NormalConditions|OccupiedSummoningBell"); // no obtain line
    Txn(Oct27 + 1_200, "retainer_transfer", 1_000, BellGilLine, "spent"); // a deposit
    Txn(Oct27 + 1_500, "catchall", 2_000, "chat [57] You obtain a potion.; territory 649; flags NormalConditions"); // not a crystal
    Txn(Oct27 + 1_800, "catchall", 2_500, CrystalLine);                  // not the reward

    var moved = ChallengeLogRefile.ApplyV61(_connection);

    Assert.Equal("Venture Capital", Assert.Single(moved).Entry);
    Assert.Equal(1, Scalar("SELECT COUNT(*) FROM transactions WHERE source = 'challenge_log'"));
  }

  [Fact]
  public void V61_TheWeekTurnsAtTuesdayEightUtc()
  {
    GilStorageBootstrap.Run(_connection, new SystemClock());
    // Tuesday 2026-10-27 07:59:59 UTC is the last second of the old week; 08:00:00 opens the new one.
    const long reset = 1_793_088_000;
    Assert.Equal(0, (reset - ChallengeLogRefile.ResetAnchor) % ChallengeLogRefile.Week);
    Txn(reset - 1, "catchall", 2_000, CrystalLine);
    Txn(reset, "catchall", 2_000, CrystalLine);

    Assert.Equal(2, ChallengeLogRefile.ApplyV61(_connection).Count);
  }

  [Fact]
  public void V262EraDb_OneLeapClimbsAndTheHistorySurvives()
  {
    BuildV262EraDb();

    var clock = FakeClock.AtUnix(1_760_000_000);
    GilStorageBootstrap.Run(_connection, clock); // the leap: 12 -> current, one startup

    Assert.Equal(CurrentVersion, SchemaVersion());
    foreach (var table in CurrentTables)
      Assert.True(TableExists(table), $"table missing after era climb: {table}");

    // The lived-in book came through whole.
    Assert.Equal(3, (int)Scalar("SELECT COUNT(*) FROM transactions"));
    Assert.Equal(1, (int)Scalar("SELECT COUNT(*) FROM gil_snapshots"));

    // V13 rebuilt last_sale_prices quality-aware FROM the transactions...
    Assert.Equal(12299, (int)Scalar(
      "SELECT unit_price FROM last_sale_prices WHERE item_id = 21770 AND is_hq = 1"));
    Assert.Equal(78, (int)Scalar(
      "SELECT unit_price FROM last_sale_prices WHERE item_id = 12567 AND is_hq = 0"));
    // ...and carried the pruned-history row as NQ (V23's phantom sweep only
    // removes NQ rows that exactly mirror an HQ twin - this one has none).
    Assert.Equal(4444, (int)Scalar(
      "SELECT unit_price FROM last_sale_prices WHERE item_id = 99001 AND is_hq = 0"));

    // V17 closed the dead-producer flag instead of leaving it immortal, dated on the
    // clock the climb was handed (the migration's own clock), not the machine's.
    Assert.Equal(0, (int)Scalar(
      "SELECT COUNT(*) FROM triage_flags WHERE reason = 'upward_held' AND status = 'open'"));
    Assert.Equal(1_760_000_000, Scalar(
      "SELECT acted_at FROM triage_flags WHERE reason = 'upward_held' AND status = 'resolved'"));
  }

  [Fact]
  public void V262EraDb_TheLeapIsCrashSafe_AResumedClimbFinishes()
  {
    BuildV262EraDb();

    // The mid-leap crash: the climb dies partway up (simulated by a ceiling), the
    // next startup runs the full ladder. Rungs are transactional, so the resume
    // starts exactly where the stamp says and the result is identical.
    GilStorageBootstrap.Run(_connection, new SystemClock(), ceiling: 23);
    Assert.Equal(23, SchemaVersion());
    Assert.True(TableExists("sale_history"));
    Assert.False(TableExists("round_log"));

    GilStorageBootstrap.Run(_connection, new SystemClock()); // "next startup"

    Assert.Equal(CurrentVersion, SchemaVersion());
    Assert.True(TableExists("round_log"));
    Assert.Equal(3, (int)Scalar("SELECT COUNT(*) FROM transactions"));
    Assert.Equal(12299, (int)Scalar(
      "SELECT unit_price FROM last_sale_prices WHERE item_id = 21770 AND is_hq = 1"));
  }
}
