using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Capture;

/// <summary>
/// A CHAT LINE'S CLAIM ON A WALLET CHANGE, IN EITHER ORDER. A line-driven capture (a vendor
/// sale, a teleport, an NPC purchase) knows its booking as soon as its chat line lands, but the
/// line and the wallet move can arrive in either order. One mechanism covers both orders:
/// <list type="bullet">
/// <item>Wallet first: the change is already held in <see cref="Arbiter.Unclaimed"/>, so
/// <see cref="Offer"/> books through the direct door (<see cref="Arbiter.Book"/>), which
/// consumes the held change.</item>
/// <item>Line first: <see cref="Offer"/> arms the booking, and when the door offers the
/// change of the same direction and amount, <see cref="Claim"/> claims it. An armed booking
/// that no change matches within the leash expires (<see cref="Expire"/>) with a debug line and
/// books nothing; any later change falls through to the catchall.</item>
/// </list>
/// Armed bookings are held oldest first, so concurrent lines of the same kind each claim their
/// own move. Held changes are checked before arming so wallet-first arrivals book immediately.
/// </summary>
internal sealed class ArmedClaim(Arbiter door, string source, ICaptureLog log, int leashMs = ArmedClaim.LineLeashMs)
{
  /// <summary>How long an armed line waits for its wallet change before it expires.</summary>
  internal const int LineLeashMs = 2_000;

  private readonly List<(Booking Booking, long ArmedMs)> _armed = [];

  /// <summary>The capture class this claim books under.</summary>
  internal string Source { get; } = source;

  /// <summary>How many bookings are armed and waiting for their wallet change.</summary>
  internal int Armed => _armed.Count;

  /// <summary>
  /// Told the row id of every booking this claim produced, on either order - the hook a
  /// capture with a follow-up write (a teleport's destination) hangs its handshake on.
  /// </summary>
  internal Action<long>? OnBooked { get; set; }

  /// <summary>
  /// The line landed: books now through the door when a held change matches (returns the row
  /// id), else arms the booking to claim the change when it comes (returns null).
  /// </summary>
  internal long? Offer(Booking booking, long nowMs)
  {
    if (door.Unclaimed.Any(c => c.Direction == booking.Direction && c.Amount == booking.Amount)
        && door.Book(booking) is long id)
    {
      OnBooked?.Invoke(id);
      return id;
    }
    _armed.Add((booking, nowMs));
    return null;
  }

  /// <summary>Claims the change for the oldest armed booking of the same direction and amount; null when none is armed for it.</summary>
  internal Booking? Claim(WalletChange change)
  {
    var i = _armed.FindIndex(a => a.Booking.Direction == change.Direction && a.Booking.Amount == change.Amount);
    if (i < 0) return null;
    var booking = _armed[i].Booking;
    _armed.RemoveAt(i);
    return booking;
  }

  /// <summary>The door booked this claim's change as the given row.</summary>
  internal void Booked(long rowId) => OnBooked?.Invoke(rowId);

  /// <summary>Forgets every armed booking, booking none.</summary>
  internal void Reset() => _armed.Clear();

  /// <summary>Forgets every armed booking older than the leash, one debug line each.</summary>
  internal void Expire(long nowMs)
  {
    for (var i = 0; i < _armed.Count; i++)
    {
      var (booking, armedMs) = _armed[i];
      if (nowMs - armedMs <= leashMs) continue;
      _armed.RemoveAt(i--);
      log.Debug($"[Capture] {Source} armed {booking.Direction} {booking.Amount:N0} expired unclaimed after {leashMs:N0} ms - no wallet change matched");
    }
  }
}
