namespace Scrooge.Capture;

/// <summary>
/// One gil writer, seen from the door: declares the capture class it owns and decides whether a
/// witnessed wallet change belongs to it. Adapters never write to the book directly - the
/// <see cref="Arbiter"/> books the first claim and logs any later claimant as a contest.
/// </summary>
internal interface IClaimAdapter
{
  /// <summary>The <c>transactions.source</c> this adapter owns (one writer per capture class).</summary>
  string Source { get; }

  /// <summary>
  /// An enclosing span within which finer captures occur (such as a duty containing vendor
  /// sales, quest rewards, or repairs). An enclosing span never contests a change already owned
  /// by another adapter; every other overlap is a contest.
  /// </summary>
  bool Encloses => false;

  /// <summary>
  /// The seam's contract: returning a <see cref="Booking"/> claims the change, and the door
  /// books it when this adapter is the first to claim; null declines, and the door asks the
  /// next adapter. Claiming writes nothing - only the door books.
  /// </summary>
  Booking? Claim(WalletChange change);

  /// <summary>
  /// Told the row id the door wrote for this adapter's claim, right after it booked, and the
  /// seam time of the witness it booked on - the hook for a capture whose row is completed
  /// later (a teleport's destination lands with the zone change; a repair row's count line
  /// lands within its leash of <paramref name="nowMs"/>). A claim that lost a contest is never
  /// told. Most adapters ignore it.
  /// </summary>
  void Booked(Booking booking, long rowId, long nowMs) { }

  /// <summary>
  /// Drops whatever this adapter holds past its leash (an armed line, a prompted fare), with
  /// a debug line each. The seam calls it on every signed-in adapter. Most adapters hold
  /// nothing and ignore it.
  /// </summary>
  void Expire(long nowMs) { }

  /// <summary>
  /// Forgets everything this adapter holds - armed lines, a prompted fare, held drops, an open
  /// span - with nothing booked. The seam calls it on logout and unload, when nothing held can
  /// still be paired with the change it was waiting for. An adapter that holds nothing ignores it.
  /// </summary>
  void Reset() { }
}
