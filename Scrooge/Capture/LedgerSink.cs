namespace Scrooge.Capture;

/// <summary>
/// The storage-side <see cref="IBookingSink"/>: hands a booking that already passed the door
/// to <see cref="GilStorage.Book"/>, the gil book's one write door, and returns the new row
/// id. The SQLite twin of <see cref="ListSink"/>; not linked into the tests, which prove the
/// door against the list instead.
/// </summary>
internal sealed class LedgerSink : IBookingSink
{
  /// <summary>Writes the booking into the <c>transactions</c> table and returns its row id.</summary>
  public long Book(Booking booking) => GilStorage.Book(booking);

  /// <summary>Renames the row in the <c>transactions</c> table; true when one row changed.</summary>
  public bool Reclaim(RowReclaim reclaim) =>
    GilStorage.ReclaimRow(reclaim.RowId, reclaim.From, reclaim.Source, reclaim.Counterparty, reclaim.Context) > 0;
}
