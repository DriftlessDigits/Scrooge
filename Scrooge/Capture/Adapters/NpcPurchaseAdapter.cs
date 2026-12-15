namespace Scrooge.Capture.Adapters;

/// <summary>
/// THE WRITER OF <c>npc_purchase</c>: claims a "You purchase ... for X gil." line
/// (<see cref="NpcPurchaseLine"/>) through the capture seam. Supports either arrival order:
/// if the wallet moved first, it books the held change through the door; if the line arrives
/// first, it arms and claims the matching change on arrival.
/// </summary>
internal sealed class NpcPurchaseAdapter(Arbiter door, ICaptureLog log)
  : LineAdapter(door, GilSources.NpcPurchase, log)
{
  /// <summary>
  /// Builds an <c>npc_purchase</c> booking for a priced purchase: spent, the total amount,
  /// line quantity, unit price as total over quantity, bought from "NPC".
  /// </summary>
  internal static Booking BookingFor(int amount, uint itemId, string itemName, string category, int quantity, bool isHq, long timestamp) =>
    Booking.Item(timestamp, "spent", GilSources.NpcPurchase, amount,
      itemId: itemId, itemName: itemName, category: category, quantity: quantity,
      unitPrice: quantity > 0 ? amount / quantity : amount, isHq: isHq, counterparty: "NPC");

  /// <summary>The purchase line landed: books now when its wallet change is held, else arms. Returns the row id when booked now.</summary>
  internal long? Offer(int amount, uint itemId, string itemName, string category, int quantity, bool isHq, long timestamp, long nowMs) =>
    Offer(BookingFor(amount, itemId, itemName, category, quantity, isHq, timestamp), nowMs);
}
