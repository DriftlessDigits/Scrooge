using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Pins FFXIV's HQ +10% vendor payout ceiling, stack totals, and zero-price refusal.
/// </summary>
public class VendorSalePricingTests
{
  [Theory]
  [InlineData(0, false, 0)]
  [InlineData(0, true, 0)]
  [InlineData(-5, false, 0)]
  [InlineData(-5, true, 0)]
  [InlineData(1, false, 1)]
  [InlineData(1, true, 2)]
  [InlineData(2, true, 3)]
  [InlineData(5, true, 6)]
  [InlineData(7, false, 7)]
  [InlineData(7, true, 8)]
  [InlineData(10, true, 11)]
  [InlineData(11, true, 13)]
  [InlineData(12, true, 14)]
  [InlineData(30, true, 33)]
  [InlineData(259, true, 285)]
  public void UnitPrice_AppliesHqCeiling(int basePriceLow, bool isHq, int expected)
  {
    Assert.Equal(expected, VendorSalePricing.UnitPrice(basePriceLow, isHq));
  }

  [Fact]
  public void TryComputeSale_ComputesStackTotal_UsingHqUnitPrice()
  {
    // Round 128 Aurum Regis Ingot HQ: PriceLow = 7 -> 8 gil each -> 10 x 8 = 80 gil.
    var ok = VendorSalePricing.TryComputeSale(basePriceLow: 7, isHq: true, qty: 10, out var unitPrice, out var totalGil);

    Assert.True(ok);
    Assert.Equal(8, unitPrice);
    Assert.Equal(80, totalGil);
  }

  [Theory]
  [InlineData(0, false, 48)]
  [InlineData(0, true, 10)]
  [InlineData(-1, false, 1)]
  public void TryComputeSale_RefusesZeroOrNegativeVendorPrice(int basePriceLow, bool isHq, int qty)
  {
    var ok = VendorSalePricing.TryComputeSale(basePriceLow, isHq, qty, out var unitPrice, out var totalGil);

    Assert.False(ok);
    Assert.Equal(0, unitPrice);
    Assert.Equal(0, totalGil);
  }

  [Fact]
  public void TryComputeSale_FloorsUnreadQuantityAtOne()
  {
    var ok = VendorSalePricing.TryComputeSale(basePriceLow: 7, isHq: true, qty: 0, out var unitPrice, out var totalGil);

    Assert.True(ok);
    Assert.Equal(8, unitPrice);
    Assert.Equal(8, totalGil);
  }
}
