namespace Scrooge.Capture.Adapters;

/// <summary>
/// THE ONE WRITER OF <c>retainer_sale</c>: both entry points book here - the chat line's
/// pending row ("... has sold for X gil (after fees).", parsed by <see cref="RetainerSaleLine"/>)
/// and the sale history's direct row when no pending row matched. A retainer sale's gil lands in
/// the retainer rather than the player wallet, so it never claims a wallet change and both bookings
/// bypass wallet matching (<see cref="Booking.WalletBacked"/> false). Pending row promotion and
/// sale deduplication stay in <c>GilTracker.ProcessSaleHistory</c>, which delegates inserts here.
/// </summary>
internal sealed class RetainerSaleAdapter(Arbiter door) : IClaimAdapter
{
  public string Source => GilSources.RetainerSale;

  /// <summary>
  /// Builds the pending <c>retainer_sale</c> booking from a chat line: earned, net total,
  /// item quantity, unit price as total over quantity, and market city; retainer and buyer are
  /// empty until sale history promotes the row.
  /// </summary>
  internal static Booking PendingBooking(RetainerSaleLine line, uint itemId, string itemName, string category, bool isHq, long timestamp) =>
    Booking.Item(timestamp, "earned", GilSources.RetainerSale, line.TotalGil,
      itemId: itemId, itemName: itemName, category: category, quantity: line.Quantity,
      unitPrice: line.Quantity > 0 ? line.TotalGil / line.Quantity : line.TotalGil, isHq: isHq,
      counterparty: "", walletBacked: false, isPending: true, marketCity: line.City);

  /// <summary>
  /// Builds a <c>retainer_sale</c> booking from sale history when no pending row matched:
  /// uses the server sale timestamp, buyer, and retainer.
  /// </summary>
  internal static Booking HistoryBooking(uint itemId, string itemName, string category, int quantity, long totalGil,
      int unitPrice, bool isHq, string buyerName, string retainerName, long saleTimestamp) =>
    Booking.Item(saleTimestamp, "earned", GilSources.RetainerSale, totalGil,
      itemId: itemId, itemName: itemName, category: category, quantity: quantity, unitPrice: unitPrice, isHq: isHq,
      counterparty: buyerName, retainerName: retainerName, walletBacked: false);

  /// <summary>Books the chat line's pending row through the door. Returns the row id.</summary>
  internal long? BookPending(RetainerSaleLine line, uint itemId, string itemName, string category, bool isHq, long timestamp) =>
    door.Book(PendingBooking(line, itemId, itemName, category, isHq, timestamp));

  /// <summary>Books a sale the history named and no pending row matched. Returns the row id.</summary>
  internal long? BookFromHistory(uint itemId, string itemName, string category, int quantity, long totalGil,
      int unitPrice, bool isHq, string buyerName, string retainerName, long saleTimestamp) =>
    door.Book(HistoryBooking(itemId, itemName, category, quantity, totalGil, unitPrice, isHq, buyerName, retainerName, saleTimestamp));

  /// <summary>Never: a retainer sale moves the retainer's gil, not the wallet's.</summary>
  public Booking? Claim(WalletChange change) => null;
}
