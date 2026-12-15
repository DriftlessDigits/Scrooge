namespace Scrooge.Capture.Adapters;

/// <summary>
/// THE ONE WRITER OF <c>vendor_sale</c>: claims the "You sell [N ][item] for X gil." line
/// (<see cref="VendorSaleLine"/>) through the capture seam. Supports either arrival order:
/// line-first arms and claims the matching wallet move; wallet-first books the held change
/// directly through the door. Because vendor sales rank ahead of the catchall bell fallback, a
/// sale made at the summoning bell's sell list books as a sale rather than a retainer transfer.
/// </summary>
internal sealed class VendorSaleAdapter(Arbiter door, ICaptureLog log)
  : LineAdapter(door, GilSources.VendorSale, log)
{
  /// <summary>
  /// Builds a <c>vendor_sale</c> booking for a sale line: earned, total amount, line quantity,
  /// unit price as total over quantity, sold to "NPC Vendor".
  /// </summary>
  internal static Booking BookingFor(VendorSaleLine sale, uint itemId, string itemName, string category, bool isHq, long timestamp) =>
    Booking.Item(timestamp, "earned", GilSources.VendorSale, sale.TotalGil,
      itemId: itemId, itemName: itemName, category: category,
      quantity: sale.Quantity, unitPrice: sale.Quantity > 0 ? sale.TotalGil / sale.Quantity : sale.TotalGil, isHq: isHq,
      counterparty: "NPC Vendor");

  /// <summary>The sale line landed: books now when its wallet change is held, else arms. Returns the row id when booked now.</summary>
  internal long? Offer(VendorSaleLine sale, uint itemId, string itemName, string category, bool isHq, long timestamp, long nowMs) =>
    Offer(BookingFor(sale, itemId, itemName, category, isHq, timestamp), nowMs);
}
