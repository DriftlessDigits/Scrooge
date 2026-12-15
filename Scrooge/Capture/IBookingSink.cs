namespace Scrooge.Capture;

/// <summary>
/// A booked row renamed in place by the door's reclaim (<see cref="Arbiter.Reclaim"/>): the
/// row, the class it must still carry (<see cref="From"/>), and its new class, counterparty
/// and context; its retainer is cleared. Named so the four strings cannot be passed in each
/// other's place.
/// </summary>
internal readonly record struct RowReclaim(long RowId, string From, string Source, string Counterparty, string Context);

/// <summary>
/// Persistence boundary for bookings approved by the door: maps a <see cref="Booking"/> onto
/// <c>GilStorage.Book</c> and returns the new row id. Behind an interface so door rules are
/// tested against an in-memory list without SQLite. Only the <see cref="Arbiter"/> calls it,
/// ensuring every written row passed the same validation.
/// </summary>
internal interface IBookingSink
{
  /// <summary>
  /// Writes one booking that already passed the door and returns its new row id. No check
  /// happens here - the <see cref="Arbiter"/> made them all before calling.
  /// </summary>
  long Book(Booking booking);

  /// <summary>
  /// Renames one booked row in place - its class, counterparty and context, its retainer
  /// cleared; its gil, time, direction and item stay - and answers whether the book took it:
  /// false when the id names no row still under <see cref="RowReclaim.From"/>. The door made
  /// every check before calling.
  /// </summary>
  bool Reclaim(RowReclaim reclaim);
}
