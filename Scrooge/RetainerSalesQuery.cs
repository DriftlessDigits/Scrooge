using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// Pure SQLite reader for retainer sales from <c>transactions</c> (<c>source = 'retainer_sale'</c>).
/// Reads exact net transaction <c>amount</c> so stack sales avoid unit-price rounding drift.
/// </summary>
internal static class RetainerSalesQuery
{
  /// <summary>Reads the most recent <c>retainer_sale</c> rows from <paramref name="connection"/>.</summary>
  internal static List<SaleRecord> Read(SqliteConnection connection, int limit, int offset = 0, long? since = null)
  {
    var sales = new List<SaleRecord>();
    var sinceClause = since.HasValue ? " AND timestamp >= @since" : "";
    var limitClause = limit > 0 ? " LIMIT @limit OFFSET @offset" : "";

    using var cmd = new SqliteCommand(
      $@"SELECT item_id, item_name, category, unit_price, quantity, amount, is_hq,
                retainer_name, counterparty, timestamp, is_pending
         FROM transactions
         WHERE direction = 'earned' AND source = 'retainer_sale'{sinceClause}
         ORDER BY timestamp DESC{limitClause}",
      connection);
    if (since.HasValue) cmd.Parameters.AddWithValue("@since", since.Value);
    if (limit > 0)
    {
      cmd.Parameters.AddWithValue("@limit", limit);
      cmd.Parameters.AddWithValue("@offset", Math.Max(0, offset));
    }

    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      sales.Add(new SaleRecord
      {
        ItemId = (uint)reader.GetInt64(0),
        ItemName = reader.GetString(1),
        Category = reader.GetString(2),
        UnitPrice = reader.GetInt32(3),
        Quantity = reader.GetInt32(4),
        Amount = reader.GetInt64(5),
        IsHQ = reader.GetInt32(6) != 0,
        RetainerName = reader.GetString(7),
        BuyerName = reader.GetString(8),
        SaleTimestamp = reader.GetInt64(9),
        IsPending = reader.GetInt32(10) != 0,
      });
    }
    return sales;
  }

  /// <summary>Counts <c>retainer_sale</c> rows in <paramref name="connection"/>.</summary>
  internal static int Count(SqliteConnection connection, long? since = null)
  {
    var sinceClause = since.HasValue ? " AND timestamp >= @since" : "";
    using var cmd = new SqliteCommand(
      $"SELECT COUNT(*) FROM transactions WHERE direction = 'earned' AND source = 'retainer_sale'{sinceClause}",
      connection);
    if (since.HasValue) cmd.Parameters.AddWithValue("@since", since.Value);
    return Convert.ToInt32(cmd.ExecuteScalar());
  }
}
