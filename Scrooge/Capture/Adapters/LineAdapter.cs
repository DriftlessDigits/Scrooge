using System;

namespace Scrooge.Capture.Adapters;

/// <summary>
/// THE SHELL EVERY CHAT-LINE ADAPTER SHARES: one <see cref="ArmedClaim"/> under the adapter's
/// capture class and leash, and the seam's side of it - <see cref="Source"/>,
/// <see cref="Claim"/>, <see cref="Booked"/>, <see cref="Expire"/> and the
/// <see cref="OnBooked"/> callback. A derived adapter keeps only what is its own: the row it
/// books (its <c>BookingFor</c>) and the line's entry point (its <c>Offer</c>), which hands
/// that row to <see cref="Offer(Booking, long)"/>.
/// </summary>
internal abstract class LineAdapter(Arbiter door, string source, ICaptureLog log, int leashMs = ArmedClaim.LineLeashMs)
  : IClaimAdapter
{
  private readonly ArmedClaim _line = new(door, source, log, leashMs);

  /// <summary>The door this adapter books through, for an adapter whose line has a step of its own before it arms (the Challenge Log's reclaim).</summary>
  protected Arbiter Door { get; } = door;

  public string Source => _line.Source;

  /// <summary>Told the row id of every booking this adapter produced, line first or wallet first, and of every row the door reclaimed for it (<see cref="Arbiter.Reclaim"/>).</summary>
  internal Action<long>? OnBooked
  {
    get => _line.OnBooked;
    set => _line.OnBooked = value;
  }

  /// <summary>The line landed: books now when its wallet change is held, else arms. Returns the row id when booked now.</summary>
  protected long? Offer(Booking booking, long nowMs) => _line.Offer(booking, nowMs);

  public Booking? Claim(WalletChange change) => _line.Claim(change);

  /// <inheritdoc/>
  public void Booked(Booking booking, long rowId, long nowMs) => _line.Booked(rowId);

  /// <summary>Forgets armed lines no wallet change matched within the leash.</summary>
  public void Expire(long nowMs) => _line.Expire(nowMs);

  /// <summary>Forgets every armed line.</summary>
  public void Reset() => _line.Reset();
}
