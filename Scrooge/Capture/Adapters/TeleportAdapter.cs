namespace Scrooge.Capture.Adapters;

/// <summary>
/// THE WRITER OF <c>teleport</c>: claims the "You spent X gil." line (<see cref="TeleportLine"/>)
/// through the capture seam. The line can arrive on either side of the wallet move, so it either
/// arms or books directly through the door. The row's destination is filled in later when the
/// zone change arrives; <see cref="LineAdapter.OnBooked"/> hands the listener the row id in either
/// arrival order.
/// </summary>
internal sealed class TeleportAdapter(Arbiter door, ICaptureLog log)
  : LineAdapter(door, GilSources.Teleport, log)
{
  /// <summary>Builds a <c>teleport</c> booking for the fee line: plain gil, spent.</summary>
  internal static Booking BookingFor(int amount, long timestamp) =>
    Booking.Gil(timestamp, "spent", GilSources.Teleport, amount);

  /// <summary>The fee line landed: books now when its wallet change is held, else arms. Returns the row id when booked now.</summary>
  internal long? Offer(int amount, long timestamp, long nowMs) => Offer(BookingFor(amount, timestamp), nowMs);
}
