using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Capture.Adapters;

/// <summary>
/// A repair row's completed count, as the live side writes it: the row, its quantity and its
/// unit price. Named so the two ints cannot be passed in each other's place.
/// </summary>
internal readonly record struct RepairCount(long RowId, int Quantity, int UnitPrice);

/// <summary>
/// THE WRITER OF <c>repair</c>: the Repairs window span (one row per wallet change inside it),
/// with "N items repaired." lines (<see cref="RepairLine"/>) supplying each repair row's quantity.
/// The mender prints one line per container touched, so a single Repair All deduction can emit
/// several lines whose counts sum into the row's quantity ("1 item repaired." + "3 items repaired."
/// on 245 gil = quantity 4, unit 61), while repairing one item at a time produces one deduction and
/// one line each. Because count lines can land on either side of the wallet deduction, one rule
/// handles both orders:
/// <list type="bullet">
/// <item>Line first: with no live repair row, a line inside the open span accrues into a
/// pending tally, and the next repair change in the span books with quantity = the tally.</item>
/// <item>Line after: a line within <see cref="CountLeashMs"/> of the last booked repair row,
/// before the next repair change, completes that row - the first line replaces the default
/// quantity one, further lines add - through <see cref="OnCountCompleted"/>, updating the booked
/// row asynchronously once the count arrives. Closing the window ends the span, not the leash:
/// a line landing just after the close still completes the row.</item>
/// </list>
/// A row's leash ends when it runs out (<see cref="Expire"/>, every frame), when the next
/// repair row books, or when a later line finds it expired; a row no line reached by then keeps
/// quantity one and logs a warning. A tally still pending at close is dropped (self-repair costs
/// no gil). Every line logs either an info line with its signed offset from the nearest repair
/// wallet change, or a debug line when unmatched. Only a wallet drop is a repair; a rise inside
/// the window books as a plain span row and leaves the count alone. Composition over
/// <see cref="SpanAdapter"/>: the span keeps open, close, and the one-row-per-change claim;
/// this class adds only the count.
/// </summary>
internal sealed class RepairAdapter(ICaptureLog log) : IClaimAdapter, ISpan
{
  /// <summary>How long after a repair row books a count line may still complete it; a later line starts the next row's tally.</summary>
  internal const int CountLeashMs = 2_000;

  /// <summary>A count line waiting in the tally: its count, when it landed, and the repair row booked before it, if any.</summary>
  private readonly record struct TallyLine(int Count, long AtMs, BookedRow? Before);

  /// <summary>A repair row this span booked: its id, its change's seam time, its gil, its quantity, and whether a count line reached it.</summary>
  private readonly record struct BookedRow(long RowId, long AtMs, long Amount, int Quantity, bool Heard);

  private readonly SpanAdapter _span = new(GilSources.Repair);
  private readonly List<TallyLine> _tally = [];

  /// <summary>The row a count line may still complete: the last repair row booked, until its leash ends.</summary>
  private BookedRow? _live;

  /// <summary>The span's last repair row, leash ended or not - what a tally line's offset is measured from. Cleared at close.</summary>
  private BookedRow? _previous;

  /// <inheritdoc/>
  public string Source => _span.Source;

  /// <inheritdoc/>
  public bool IsOpen => _span.IsOpen;

  /// <summary>The count the next repair change books with; zero when no line is waiting.</summary>
  internal int Tally => _tally.Sum(t => t.Count);

  /// <summary>
  /// Told a booked repair row's completed count when a count line reaches it - the live side
  /// updates that <c>transactions</c> row, the tests record it - and answers whether the book
  /// took it. Only a taken count is logged as a completion; a refused one, or one with no
  /// writer wired, is logged at warning and the row stays unheard.
  /// </summary>
  internal Func<RepairCount, bool>? OnCountCompleted { get; set; }

  /// <inheritdoc/>
  public void Open(string name = "", string counterparty = "") => _span.Open(name, counterparty);

  /// <summary>
  /// The window closed: the span ends, so later changes pass on, and a tally still pending is
  /// dropped with a debug line. The last booked row stays completable until its leash runs out.
  /// </summary>
  public void Close()
  {
    if (_tally.Count > 0)
    {
      foreach (var t in _tally)
        log.Info($"[Capture] repair count {t.Count} went to the tally, dropped at close - {Offset(t, null)}");
      log.Debug($"[Capture] repair tally of {Tally} dropped at close - no repair deduction followed (a self-repair, or a line with no deduction)");
      _tally.Clear();
    }
    _previous = null;
    _span.Close();
  }

  /// <summary>
  /// Logout or unload: an unheard row is named at warning before it is forgotten, a pending
  /// tally is dropped with a debug line, and the span closes. Nothing is booked.
  /// </summary>
  public void Reset()
  {
    if (_live is { Heard: false } live)
      log.Warning($"[Capture] repair row #{live.RowId} count not heard - booked at quantity 1, forgotten at reset");
    if (_tally.Count > 0)
      log.Debug($"[Capture] repair tally of {Tally} dropped at reset");
    _tally.Clear();
    _live = null;
    _previous = null;
    _span.Reset();
  }

  /// <summary>Ends the last row's leash once it has run out, naming the row at warning when no count line reached it.</summary>
  public void Expire(long nowMs)
  {
    if (_live is { } live && nowMs - live.AtMs > CountLeashMs) EndLeash();
  }

  /// <summary>
  /// The span's row for the change; a repair change books with the pending tally as its
  /// quantity when one is waiting. Claiming changes nothing here - the tally is spent in
  /// <see cref="Booked"/>, so a claim that loses a contest leaves it waiting.
  /// </summary>
  public Booking? Claim(WalletChange change)
  {
    if (_span.Claim(change) is not Booking row) return null;
    if (change.Direction != "spent" || _tally.Count == 0) return row;
    var quantity = Tally;
    return row with { Quantity = quantity, UnitPrice = UnitPrice(change.Amount, quantity) };
  }

  /// <summary>
  /// The door booked a repair change at <paramref name="nowMs"/>: the previous row's leash
  /// ends, the tally it carried is spent (one information line per line in it), and the row
  /// becomes the one later lines complete. A row booked with no tally waits to be heard.
  /// </summary>
  public void Booked(Booking booking, long rowId, long nowMs)
  {
    if (booking.Direction != "spent") return;
    EndLeash();
    var row = new BookedRow(rowId, nowMs, booking.Amount, booking.Quantity, Heard: _tally.Count > 0);
    foreach (var t in _tally)
      log.Info($"[Capture] repair count {t.Count} went to the tally, booked on row #{rowId} at quantity {booking.Quantity} - {Offset(t, row)}");
    _tally.Clear();
    _live = row;
    _previous = row;
  }

  /// <summary>
  /// An "N items repaired." line landed. Inside the leash of the last repair row it completes
  /// that row, window open or not; otherwise, with the window open, it waits in the tally for
  /// the next repair change. With neither it is dropped with a debug line.
  /// </summary>
  internal void OnCountLine(int count, long nowMs)
  {
    if (_live is { } live)
    {
      if (nowMs - live.AtMs <= CountLeashMs)
      {
        Complete(live, count, nowMs);
        return;
      }
      EndLeash();
    }
    if (!_span.IsOpen)
    {
      log.Debug($"[Capture] repair count {count} with no Repairs window open and no repair row inside its leash - dropped");
      return;
    }
    _tally.Add(new TallyLine(count, nowMs, _previous));
  }

  /// <summary>The unit price a repair row carries: the gil over the count, integer floor (245 over 4 = 61).</summary>
  internal static int UnitPrice(long amount, int quantity) => (int)(amount / Math.Max(1, quantity));

  /// <summary>
  /// Hands the row's new count to the book. Only a count the book took moves the row and logs
  /// the completion; a refused one is a warning and the row stays as it was.
  /// </summary>
  private void Complete(BookedRow live, int count, long nowMs)
  {
    var quantity = live.Heard ? live.Quantity + count : count;
    var completed = new RepairCount(live.RowId, quantity, UnitPrice(live.Amount, quantity));
    var offset = $"line {Signed(nowMs - live.AtMs)} ms from its wallet change";
    if (OnCountCompleted?.Invoke(completed) != true)
    {
      log.Warning($"[Capture] repair count {count} for row #{live.RowId} not written - the book took no row "
        + $"(quantity {quantity}, unit {completed.UnitPrice:N0}) - {offset}");
      return;
    }
    _live = live with { Quantity = quantity, Heard = true };
    log.Info($"[Capture] repair count {count} completed row #{live.RowId}: quantity {quantity}, unit {completed.UnitPrice:N0} - {offset}");
  }

  /// <summary>Ends the last row's leash: a row no count line reached is named at warning, then forgotten.</summary>
  private void EndLeash()
  {
    if (_live is { Heard: false } live)
      log.Warning($"[Capture] repair row #{live.RowId} count not heard - booked at quantity 1, left as is");
    _live = null;
  }

  /// <summary>
  /// A tally line's offset from the nearest repair wallet change: the row booked before it or
  /// the row it booked on, whichever is closer in time (the earlier row on a tie); "no repair
  /// wallet change" when neither exists.
  /// </summary>
  private static string Offset(TallyLine line, BookedRow? after)
  {
    var nearest = line.Before is not { } before ? after
      : after is not { } next ? before
      : Math.Abs(line.AtMs - next.AtMs) < Math.Abs(line.AtMs - before.AtMs) ? next : before;
    return nearest is { } n
      ? $"line {Signed(line.AtMs - n.AtMs)} ms from row #{n.RowId}'s wallet change"
      : "no repair wallet change in the span";
  }

  /// <summary>A millisecond offset with its sign: negative when the line came before the change.</summary>
  private static string Signed(long ms) => ms.ToString("+#,0;-#,0;0");
}
