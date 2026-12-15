using System;

namespace Scrooge;

/// <summary>
/// Pure vendor-sale pricing arithmetic: FFXIV's HQ vendor payout (+10% ceiling) and
/// zero-price refusal. Linked into <c>Scrooge.Tests</c>.
/// </summary>
internal static class VendorSalePricing
{
  /// <summary>
  /// Returns the NPC vendor unit price for an item with base <paramref name="basePriceLow"/>,
  /// applying FFXIV's +10% HQ ceiling when <paramref name="isHq"/> is true; returns 0 when
  /// <paramref name="basePriceLow"/> is zero or negative.
  /// </summary>
  internal static int UnitPrice(int basePriceLow, bool isHq)
    => basePriceLow <= 0
      ? 0
      : isHq
        ? (int)(((long)basePriceLow * 11L + 9L) / 10L)
        : basePriceLow;

  /// <summary>
  /// Computes <paramref name="unitPrice"/> and <paramref name="totalGil"/> for a vendor sale,
  /// returning <c>false</c> when the unit price is zero or negative so zero-price sales are
  /// refused before booking.
  /// </summary>
  internal static bool TryComputeSale(
    int basePriceLow, bool isHq, int qty, out int unitPrice, out int totalGil)
  {
    unitPrice = UnitPrice(basePriceLow, isHq);
    if (unitPrice <= 0)
    {
      unitPrice = 0;
      totalGil = 0;
      return false;
    }

    var effectiveQty = qty > 0 ? qty : 1;
    totalGil = (int)Math.Min((long)unitPrice * effectiveQty, int.MaxValue);
    return true;
  }
}
