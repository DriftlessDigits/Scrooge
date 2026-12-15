using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// Audits finalized <c>transactions</c> (<c>retainer_sale</c>) against the raw
/// retainer-history packet witness log <c>sale_witness</c> (V57). <c>sale_witness</c>
/// stores each packet entry verbatim (<c>INSERT OR IGNORE</c> on packet identity) with no
/// reconciliation layer. Joining on sale fields (timestamp, item, HQ, quantity, gil)
/// identifies dropped sales (witness without book row) and invented sales (finalized
/// book row without witness, scoped per retainer to timestamps >= that retainer's
/// earliest witnessed packet).
/// </summary>
internal readonly record struct SaleAudit(long WitnessRows, long Matched, long WitnessOnly, long BookOnly, long? WitnessSince)
{
  internal static SaleAudit Read(SqliteConnection connection)
  {
    long witnessRows = 0, matched = 0, witnessOnly = 0, bookOnly = 0; long? since = null;
    using (var cmd = new SqliteCommand("SELECT COUNT(*), MIN(sale_ts) FROM sale_witness", connection))
    using (var r = cmd.ExecuteReader())
      if (r.Read()) { witnessRows = r.GetInt64(0); since = r.IsDBNull(1) ? null : r.GetInt64(1); }
    if (since is null) return new SaleAudit(0, 0, 0, 0, null);

    using (var cmd = new SqliteCommand(
      @"SELECT
          (SELECT COUNT(*) FROM sale_witness w WHERE EXISTS (
             SELECT 1 FROM transactions t WHERE t.source = 'retainer_sale' AND t.is_pending = 0
               AND t.timestamp = w.sale_ts AND t.item_id = w.item_id AND t.is_hq = w.is_hq
               AND t.quantity = w.quantity AND t.amount = w.total_gil)),
          (SELECT COUNT(*) FROM sale_witness w WHERE NOT EXISTS (
             SELECT 1 FROM transactions t WHERE t.source = 'retainer_sale' AND t.is_pending = 0
               AND t.timestamp = w.sale_ts AND t.item_id = w.item_id AND t.is_hq = w.is_hq
               AND t.quantity = w.quantity AND t.amount = w.total_gil)),
          (SELECT COUNT(*) FROM transactions t WHERE t.source = 'retainer_sale' AND t.is_pending = 0
             AND t.timestamp >= (SELECT MIN(w.sale_ts) FROM sale_witness w WHERE w.retainer_seen = t.retainer_name)
             AND NOT EXISTS (
             SELECT 1 FROM sale_witness w WHERE w.sale_ts = t.timestamp AND w.item_id = t.item_id
               AND w.is_hq = t.is_hq AND w.quantity = t.quantity AND w.total_gil = t.amount))",
      connection))
    {
      using var r = cmd.ExecuteReader();
      if (r.Read()) { matched = r.GetInt64(0); witnessOnly = r.GetInt64(1); bookOnly = r.GetInt64(2); }
    }
    return new SaleAudit(witnessRows, matched, witnessOnly, bookOnly, since);
  }

  /// <summary>Formats the audit summary line (or "no retainer-history packets witnessed yet").</summary>
  internal string Line(long nowUnix)
  {
    if (WitnessSince is not long since) return "no retainer-history packets witnessed yet";
    var days = Durations.WholeDays(nowUnix - since);
    var span = days < 1 ? "today" : $"{days}d";
    var verdict = WitnessOnly == 0 && BookOnly == 0
      ? "book matches the feed"
      : $"dropped {MoneyText.Gil(WitnessOnly)} | invented {MoneyText.Gil(BookOnly)}";
    return $"{MoneyText.Gil(WitnessRows)} raw sales over {span}, {MoneyText.Gil(Matched)} on the book | {verdict}";
  }
}
