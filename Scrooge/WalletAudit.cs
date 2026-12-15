using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// THE BOOK AUDITED AGAINST THE WALLET (V58). <c>gil_witness</c> is every change the
/// game made to the wallet; the book is what our writers claim. Joined on direction,
/// amount and a ten-second window. Retainer sales are OUT of this join - that gil lands
/// in the retainer, not the wallet, and <see cref="SaleAudit"/> covers them against
/// their own feed. Phantom reads are out too (never gil moving). Everything else that
/// moves the wallet - purchases, teleports, repairs, transfers, rewards - is owed a
/// wallet move within ten seconds, and every wallet move is owed a book row.
///
/// <para>"unexplained" rows are the chase list: each carries its territory, flags,
/// open addons and last system line so missing writers are diagnosed directly from
/// witnessed rows. "unwitnessed" book rows are claims the wallet never backed.</para>
///
/// <para>Counts from the V60 <see cref="AuditFloorSchema"/> floor forward (or all rows
/// when no floor exists); pre-floor rows remain in both tables but are excluded from
/// the audit totals and span.</para>
/// </summary>
internal readonly record struct WalletAudit(long Changes, long NetGil, long Unexplained, long UnexplainedGil, long Unwitnessed, long? Since)
{
  private const string WalletSideBook =
    "t.source <> 'retainer_sale' AND t.source <> 'phantom_read' AND t.is_pending = 0";

  /// <summary>
  /// A witness row <c>w</c> no wallet-side book row explains: none from the audit's bound
  /// (<c>@since</c>) forward with its direction and amount within ten seconds. The unexplained
  /// count and the unexplained gil both read it.
  /// </summary>
  private const string Unbooked =
    "NOT EXISTS (SELECT 1 FROM transactions t WHERE " + WalletSideBook + " AND t.timestamp >= @since"
    + " AND t.amount = ABS(w.delta)"
    + " AND t.direction = CASE WHEN w.delta < 0 THEN 'spent' ELSE 'earned' END"
    + " AND ABS(t.timestamp - w.ts) <= 10)";

  /// <summary>
  /// Reads the audit from its floor forward - the <c>wallet</c> row of <c>audit_floors</c> - or
  /// over all time when there is none. <see cref="Since"/> is the floor when one exists, else
  /// the first witnessed change.
  /// </summary>
  internal static WalletAudit Read(SqliteConnection connection)
  {
    var floor = AuditFloorSchema.Floor(connection, AuditFloorSchema.Wallet);
    long changes = 0, net = 0, unexplained = 0, unexplainedGil = 0, unwitnessed = 0; long? since = null;
    using (var cmd = new SqliteCommand("SELECT COUNT(*), COALESCE(SUM(delta), 0), MIN(ts) FROM gil_witness WHERE ts >= @floor", connection))
    {
      cmd.Parameters.AddWithValue("@floor", floor ?? long.MinValue);
      using var r = cmd.ExecuteReader();
      if (r.Read()) { changes = r.GetInt64(0); net = r.GetInt64(1); since = floor ?? (r.IsDBNull(2) ? null : r.GetInt64(2)); }
    }
    if (since is null) return new WalletAudit(0, 0, 0, 0, 0, null);

    // One bound for both sides from here: the floor, or the first witnessed change when there is none.
    using (var cmd = new SqliteCommand(
      $@"SELECT
          (SELECT COUNT(*) FROM gil_witness w WHERE w.ts >= @since AND {Unbooked}),
          (SELECT COALESCE(SUM(ABS(w.delta)), 0) FROM gil_witness w WHERE w.ts >= @since AND {Unbooked}),
          (SELECT COUNT(*) FROM transactions t WHERE {WalletSideBook} AND t.timestamp >= @since
             AND NOT EXISTS (
             SELECT 1 FROM gil_witness w WHERE w.ts >= @since AND ABS(w.delta) = t.amount
               AND (CASE WHEN w.delta < 0 THEN 'spent' ELSE 'earned' END) = t.direction
               AND ABS(w.ts - t.timestamp) <= 10))",
      connection))
    {
      cmd.Parameters.AddWithValue("@since", since.Value);
      using var r = cmd.ExecuteReader();
      if (r.Read()) { unexplained = r.GetInt64(0); unexplainedGil = r.GetInt64(1); unwitnessed = r.GetInt64(2); }
    }
    return new WalletAudit(changes, net, unexplained, unexplainedGil, unwitnessed, since);
  }

  /// <summary>"38 wallet changes over 2d (net -4,519) | unexplained 0 | book rows without a wallet move 0" or the empty message.</summary>
  internal string Line(long nowUnix)
  {
    if (Since is not long since) return "no wallet changes witnessed yet";
    var days = Durations.WholeDays(nowUnix - since);
    var span = days < 1 ? "today" : $"{days}d";
    var unexplained = Unexplained == 0 ? "unexplained 0" : $"unexplained {MoneyText.Gil(Unexplained)} rows / {MoneyText.Gil(UnexplainedGil)} gil";
    return $"{MoneyText.Gil(Changes)} wallet changes over {span} (net {MoneyText.SignedGil(NetGil, signZero: false)}) | {unexplained} | book rows without a wallet move {MoneyText.Gil(Unwitnessed)}";
  }
}
