using System.Collections.Generic;

namespace Scrooge.Capture;

/// <summary>
/// An in-memory <see cref="IBookingSink"/>: every booking the door let through, in the order
/// it was booked. <see cref="Replay"/> and the door's tests read it back, so the door's rules
/// are proven without SQLite; the row id is the booking's position, counting from one.
/// </summary>
internal sealed class ListSink : IBookingSink
{
  /// <summary>Every booking received, in booking order.</summary>
  internal List<Booking> Rows { get; } = [];

  /// <summary>Appends the booking and returns its one-based position as the row id.</summary>
  public long Book(Booking booking)
  {
    Rows.Add(booking);
    return Rows.Count;
  }

  /// <summary>Renames the row at the id's position in place; false when no row there still carries <see cref="RowReclaim.From"/>.</summary>
  public bool Reclaim(RowReclaim reclaim)
  {
    var i = (int)reclaim.RowId - 1;
    if (i < 0 || i >= Rows.Count || Rows[i].Source != reclaim.From) return false;
    Rows[i] = Rows[i] with
    {
      Source = reclaim.Source, Counterparty = reclaim.Counterparty, Context = reclaim.Context, RetainerName = "",
    };
    return true;
  }
}
