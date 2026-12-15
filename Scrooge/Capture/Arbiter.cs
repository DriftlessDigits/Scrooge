using System.Collections.Generic;

namespace Scrooge.Capture;

/// <summary>
/// THE GIL BOOK'S ONE FRONT DOOR: every captured row in <c>transactions</c> enters through here
/// under a single set of rules:
/// <list type="bullet">
/// <item>A witnessed wallet change is offered to signed-in adapters in sign-in order; the first
/// claim books, and any later claimant on the same change is logged as a contest with both
/// claimants, the amount, and the witness context. An adapter that declares
/// <see cref="IClaimAdapter.Encloses"/> never contests a change another adapter already owns:
/// a finer claim inside an enclosing span provides a finer name for that change rather than a
/// contest (such as a vendor sale or quest reward inside a duty). Overlapping non-enclosing
/// spans still log as contests.</item>
/// <item>An unclaimed change waits <c>catchallWaitMs</c> (default one second) and then books as
/// <c>catchall</c> with its witness context, or as a retainer transfer while
/// <c>OccupiedSummoningBell</c> is set (the bell fallback is the door's final step, not an
/// adapter).</item>
/// <item>A line naming a change the door already booked (by a reward span on its frame, or by
/// the catchall or bell fallback) reclaims that row in place under the line's class
/// (<see cref="Reclaim"/>): one row, the same gil, a refined name - a rename rather than a
/// second booking, so no contest is counted and wallet-backing validation is skipped.</item>
/// </list>
/// Nothing races: each witnessed change has a single deterministic owner resolved by adapter
/// order, and explicit <c>nowMs</c> arguments keep all expiry and fallback rules replayable.
/// </summary>
internal sealed class Arbiter(AdapterRegistry registry, IBookingSink sink, ICaptureLog log, int catchallWaitMs = 1000)
{
  private readonly List<(WalletChange Change, long ArrivedMs)> _unclaimed = [];

  /// <summary>
  /// The classes a line may reclaim a row from: the reward spans, and the door's own fallback
  /// rows. Never a line adapter's row (a vendor sale of the amount is that sale), never the FC
  /// chest (a withdrawal of the amount is a chest row) and never a repair.
  /// </summary>
  private static readonly HashSet<string> Reclaimable =
  [
    GilSources.QuestReward, GilSources.FateReward, GilSources.DutyReward,
    GilSources.CustomDelivery, GilSources.WondrousTails,
    GilSources.Catchall, GilSources.RetainerTransfer,
  ];

  /// <summary>The <see cref="Reclaimable"/> rows booked within the last <c>catchallWaitMs</c>, oldest first: what <see cref="Reclaim"/> may rename.</summary>
  private readonly List<(long RowId, Booking Booking, long BookedMs)> _recent = [];

  /// <summary>Witnessed changes nobody has claimed, oldest first.</summary>
  internal IReadOnlyList<WalletChange> Unclaimed => _unclaimed.ConvertAll(u => u.Change);

  /// <summary>
  /// Contests logged since the plugin loaded: a second adapter claiming a change another
  /// already booked. An enclosing span answering inside a finer claim is no contest and is
  /// not counted. <see cref="Reset"/> leaves it - it is the session's running total.
  /// </summary>
  internal int Contests { get; private set; }

  /// <summary>True while the door still holds the unclaimed change with this witness id. Allocates nothing.</summary>
  internal bool Holds(long witnessId)
  {
    for (var i = 0; i < _unclaimed.Count; i++)
      if (_unclaimed[i].Change.Id == witnessId) return true;
    return false;
  }

  /// <summary>Offers a witnessed change to every adapter in sign-in order; the first claim books.</summary>
  internal void Witness(WalletChange change, long nowMs)
  {
    // The live witness never writes a zero delta; one would otherwise book as a zero catchall.
    if (change.Delta == 0) return;

    IClaimAdapter? owner = null;
    foreach (var adapter in registry.Adapters)
    {
      if (adapter.Claim(change) is not Booking booking) continue;
      // An enclosing span is the widest claim: a change a finer adapter owns is that span's
      // content under a finer name, not a contest. The span still answers, so the log line
      // speaks only when the change really landed inside it.
      if (owner is not null && adapter.Encloses)
      {
        log.Debug($"[Capture] witness #{change.Id} inside {adapter.Source}, booked by {owner.Source} - a finer name, not a contest");
        continue;
      }
      if (owner is null)
      {
        owner = adapter;
        var rowId = BookThrough(booking);
        Remember(rowId, booking, nowMs);
        adapter.Booked(booking, rowId, nowMs);
        continue;
      }
      Contests++;
      log.Warning($"[Capture] contest:{adapter.Source} also claimed witness #{change.Id} {change.Direction} {change.Amount:N0} "
        + $"already booked by {owner.Source} - first claim stands ({change.Context})");
    }
    if (owner is null) _unclaimed.Add((change, nowMs));
  }

  /// <summary>
  /// Books every unclaimed change that has waited out <c>catchallWaitMs</c> as a fallback row,
  /// then forgets it. The fallback is the door's final step rather than an adapter, so any named
  /// adapter always outranks it. Rows older than <c>catchallWaitMs</c> are also pruned from
  /// the reclaim window.
  /// </summary>
  internal void Tick(long nowMs)
  {
    for (var i = 0; i < _unclaimed.Count; i++)
    {
      var (change, arrived) = _unclaimed[i];
      if (nowMs - arrived < catchallWaitMs) continue;
      _unclaimed.RemoveAt(i--);
      var fallback = Fallback(change);
      Remember(BookThrough(fallback), fallback, nowMs);
    }
    for (var i = 0; i < _recent.Count; i++)
      if (nowMs - _recent[i].BookedMs > catchallWaitMs) _recent.RemoveAt(i--);
  }

  /// <summary>
  /// Forgets every held change and every row the reclaim could rename, booking none - the
  /// logout and unload half of the seam's <c>Reset</c>. A change held across a logout belongs
  /// to a session that is over; booking it as catchall on the next frame would name it with
  /// the next session's state.
  /// </summary>
  internal void Reset()
  {
    _unclaimed.Clear();
    _recent.Clear();
  }

  /// <summary>
  /// THE RECLAIM: renames an already-booked row in place when a chat line arrives after the
  /// wallet change was already booked by a reward span on its frame or by the fallback after
  /// <c>catchallWaitMs</c> (catchall or bell transfer). When no held unclaimed change backs
  /// <paramref name="booking"/> (a held change belongs to the line and books through <see cref="Book"/>,
  /// which wins first), the door takes the oldest <see cref="Reclaimable"/> row booked within
  /// <c>catchallWaitMs</c> of the same direction and amount and renames it in place: updating
  /// class and counterparty, clearing retainer, and combining contexts. One row, the same gil:
  /// no contest is counted and wallet-backing validation is skipped. Guarded by exact amount,
  /// reclaimable class filter, and time window.
  /// <para>Returns the row id. Null with <paramref name="matched"/> false when a held change
  /// backs the booking or no row matches - the caller arms. Null with <paramref name="matched"/>
  /// true when the sink refused, logged at warning - the caller must NOT arm, since the gil is
  /// already booked and an armed claim could take an unrelated change.</para>
  /// </summary>
  internal long? Reclaim(Booking booking, long nowMs, out bool matched)
  {
    matched = false;
    if (_unclaimed.Exists(u => u.Change.Direction == booking.Direction && u.Change.Amount == booking.Amount)) return null;
    var i = _recent.FindIndex(r => r.Booking.Direction == booking.Direction && r.Booking.Amount == booking.Amount
      && nowMs - r.BookedMs <= catchallWaitMs);
    if (i < 0) return null;
    matched = true;
    var (rowId, prior, bookedMs) = _recent[i];
    _recent.RemoveAt(i);
    var reclaim = new RowReclaim(rowId, prior.Source, booking.Source, booking.Counterparty,
      $"{booking.Context}; reclaimed from {prior.Source}: {prior.Context}");
    if (!sink.Reclaim(reclaim))
    {
      log.Warning($"[Capture] reclaim refused: the book took no {prior.Source} row #{rowId} to name {booking.Source} \"{booking.Counterparty}\" "
        + $"{booking.Direction} {booking.Amount:N0} - the line books nothing and arms nothing");
      return null;
    }
    log.Info($"[Capture] reclaimed row #{rowId} from {prior.Source} to {booking.Source} \"{booking.Counterparty}\" {booking.Direction} {booking.Amount:N0} "
      + $"- the line {nowMs - bookedMs:N0} ms after the {prior.Source} row booked");
    return rowId;
  }

  /// <summary>
  /// Direct booking entry point for captures that do not claim on the wallet frame. A
  /// wallet-backed booking must match and consume a held unclaimed change of the same direction
  /// and amount so the catchall never double-books the same gil; if no matching change is held,
  /// the booking is refused and logged as a phantom guard. Non-wallet-backed bookings (retainer
  /// sales) pass straight through. Returns the new row id, or null when refused.
  /// </summary>
  internal long? Book(Booking booking)
  {
    // A retainer sale's gil lands in the retainer rather than the wallet, so wallet matching
    // cannot back it and it passes through unchecked.
    if (!booking.WalletBacked) return BookThrough(booking);

    var held = _unclaimed.FindIndex(u =>
      u.Change.Direction == booking.Direction && u.Change.Amount == booking.Amount);
    if (held < 0)
    {
      log.Warning($"[Capture] refused: no witnessed wallet change backs {booking.Source} {booking.Direction} {booking.Amount}");
      return null;
    }
    _unclaimed.RemoveAt(held);
    return BookThrough(booking);
  }

  /// <summary>Keeps a <see cref="Reclaimable"/> row for the reclaim's window.</summary>
  private void Remember(long rowId, Booking booking, long nowMs)
  {
    if (Reclaimable.Contains(booking.Source)) _recent.Add((rowId, booking, nowMs));
  }

  /// <summary>
  /// What an unclaimed change IS. At the bell (the condition flag, the ONLY bell test) it is
  /// gil changing accounts - a retainer transfer named for the retainer the witness carried,
  /// off Earned and Spent via <see cref="GilSources"/>; anywhere else it is <c>catchall</c>,
  /// a queue row carrying the witness that lets it be chased into a writer.
  /// </summary>
  private static Booking Fallback(WalletChange change) => change.AtBell
    ? Booking.Gil(change.Ts, change.Direction, GilSources.RetainerTransfer, change.Amount,
        change.Context, change.RetainerAtBell, change.RetainerAtBell)
    : Booking.For(change, GilSources.Catchall);

  private long BookThrough(Booking booking)
  {
    var id = sink.Book(booking);
    log.Debug($"[Capture] booked #{id}: {booking.Source} {booking.Direction} {booking.Amount:N0}");
    return id;
  }
}
