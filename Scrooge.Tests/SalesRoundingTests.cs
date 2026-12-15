using Microsoft.Data.Sqlite;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Tests for the Sales rounding fix: <see cref="SaleRecord.TotalGil"/> and the SQLite
/// <c>retainer_sale</c> query preserve exact net transaction <c>amount</c> (e.g., Ceiba Lumber x4
/// at 6,499 net gil with floored unit_price 1,624 displays 6,499, never 6,496).
/// </summary>
public class SalesRoundingTests
{
  [Fact]
  public void SaleRecord_TotalGil_UsesExactAmountWhenPresent_AndFallsBackWhenZero()
  {
    var ceibaLumber = new SaleRecord
    {
      ItemId = 5379,
      ItemName = "Ceiba Lumber",
      UnitPrice = 1624,
      Quantity = 4,
      Amount = 6499,
    };

    var legacyZeroAmount = new SaleRecord
    {
      ItemId = 5379,
      ItemName = "Ceiba Lumber",
      UnitPrice = 500,
      Quantity = 3,
      Amount = 0,
    };

    Assert.Equal(6499L, ceibaLumber.TotalGil);
    Assert.Equal(1500L, legacyZeroAmount.TotalGil);
  }

  [Fact]
  public void RetainerSalesQuery_ReadsExactAmountFromSqliteTransactions()
  {
    using var conn = new SqliteConnection("Data Source=:memory:");
    conn.Open();
    GilStorageBootstrap.Run(conn, new SystemClock());

    using (var cmd = new SqliteCommand(
      @"INSERT INTO transactions
        (timestamp, direction, source, amount, item_id, item_name, category, quantity, unit_price, is_hq, retainer_name, counterparty, is_pending)
        VALUES
        (1700000100, 'earned', 'retainer_sale', 6499, 5379, 'Ceiba Lumber', 'Lumber', 4, 1624, 0, 'Kif', 'Buyer', 0),
        (1700000200, 'earned', 'vendor_sale', 500, 100, 'Allagan Tin Piece', 'Other', 1, 500, 0, '', 'Vendor', 0);",
      conn))
    {
      cmd.ExecuteNonQuery();
    }

    var sales = RetainerSalesQuery.Read(conn, limit: 20);

    var sale = Assert.Single(sales);
    Assert.Equal("Ceiba Lumber", sale.ItemName);
    Assert.Equal(4, sale.Quantity);
    Assert.Equal(1624, sale.UnitPrice);
    Assert.Equal(6499L, sale.Amount);
    Assert.Equal(6499L, sale.TotalGil);
    Assert.Equal(1, RetainerSalesQuery.Count(conn));
  }
}
