using System;
using System.Collections.Generic;

namespace Scrooge.Capture.Adapters;

/// <summary>
/// THE WRITER OF <c>mb_purchase</c>: a span from the board's ItemSearch open to its close,
/// claiming every wallet drop inside it as one purchase row (fee included, matching what the
/// wallet lost). The "You purchase [N ][item]." line (<see cref="MarketPurchaseLine"/>) names the
/// row - item, count, HQ - and the line and drop arrive in either order, so one rule covers both:
/// <list type="bullet">
/// <item>Line first: the line waits, and the next drop books named by the oldest waiting line
/// (two buys are never folded into one row).</item>
/// <item>Wallet first (when the last line was empty at the drop): the drop is held unclaimed on
/// the door; a line arriving within <see cref="LineWaitMs"/> books it through the door, consuming
/// the held change.</item>
/// </list>
/// A drop no line names within the wait, or still held when the board closes, books as
/// "unknown item" - claimed, never left to the catchall. A wallet rise inside the span is no
/// purchase and is declined. Lines still waiting at close are logged and dropped.
/// </summary>
internal sealed class BoardPurchaseAdapter(Arbiter door, ICaptureLog log, Func<uint, string> categoryOf) : IClaimAdapter
{
  /// <summary>A "You purchase" line waiting for its wallet drop: the item, count and HQ it names.</summary>
  internal readonly record struct PendingLine(uint ItemId, string Name, int Quantity, bool IsHq);

  /// <summary>
  /// How long a held drop waits for its purchase line before booking as "unknown item", bounded
  /// below the door's catchall wait so the board names its own drops.
  /// </summary>
  internal const int LineWaitMs = 500;

  private readonly List<PendingLine> _lines = [];
  private readonly List<(WalletChange Drop, long? SeenMs)> _held = [];

  public string Source => GilSources.MbPurchase;

  /// <summary>True between <see cref="Open"/> and <see cref="Close"/>; while it is, every drop offered here is the board's.</summary>
  internal bool IsOpen { get; private set; }

  /// <summary>Purchase lines waiting for their wallet drop.</summary>
  internal int Waiting => _lines.Count;

  /// <summary>
  /// The row a board purchase books: spent, the drop's amount (fee included), the line's item,
  /// count and HQ, the unit price the amount over the count, bought from "Market Board".
  /// </summary>
  internal static Booking PurchaseRow(long timestamp, long amount, uint itemId, string itemName, string category, int quantity, bool isHq) =>
    Booking.Item(timestamp, "spent", GilSources.MbPurchase, amount,
      itemId: itemId, itemName: itemName, category: category, quantity: quantity,
      unitPrice: (int)(amount / Math.Max(1, quantity)), isHq: isHq, counterparty: "Market Board");

  /// <summary>The row a drop no line named books: "unknown item", quantity one.</summary>
  internal static Booking Unnamed(WalletChange drop) => PurchaseRow(drop.Ts, drop.Amount, 0, "unknown item", "", 1, false);

  private Booking Named(WalletChange drop, PendingLine line) =>
    PurchaseRow(drop.Ts, drop.Amount, line.ItemId, line.Name, line.ItemId != 0 ? categoryOf(line.ItemId) : "", line.Quantity, line.IsHq);

  /// <summary>The board opened: from here every wallet drop is a purchase.</summary>
  internal void Open() => IsOpen = true;

  /// <summary>
  /// A "You purchase" line landed: books a drop already held for it through the door (returns
  /// the row id), else waits for the next drop (returns null). A line with the board shut is
  /// logged and dropped.
  /// </summary>
  internal long? OnPurchaseLine(uint itemId, string itemName, int quantity, bool isHq)
  {
    var line = new PendingLine(itemId, itemName, quantity, isHq);
    if (!IsOpen)
    {
      log.Info($"[Capture] board purchase line with the board shut - not booked: {itemName} x{quantity}");
      return null;
    }
    ForgetClaimed();
    if (_held.Count == 0)
    {
      _lines.Add(line);
      return null;
    }
    var drop = _held[0].Drop;
    _held.RemoveAt(0);
    return door.Book(Named(drop, line));
  }

  public Booking? Claim(WalletChange change)
  {
    if (!IsOpen || change.Direction != "spent") return null;
    if (_lines.Count == 0)
    {
      _held.Add((change, null));
      return null;
    }
    var line = _lines[0];
    _lines.RemoveAt(0);
    return Named(change, line);
  }

  /// <summary>A purchase row is complete when it books; nothing lands on it later.</summary>
  public void Booked(Booking booking, long rowId, long nowMs) { }

  /// <summary>
  /// Books every held drop that has waited out <see cref="LineWaitMs"/> as "unknown item". A
  /// drop's wait starts on the first pass after it was witnessed (the witness carries no
  /// clock of the seam's).
  /// </summary>
  public void Expire(long nowMs)
  {
    if (_held.Count == 0) return;
    ForgetClaimed();
    for (var i = 0; i < _held.Count; i++)
    {
      var (drop, seen) = _held[i];
      if (seen is null) { _held[i] = (drop, nowMs); continue; }
      if (nowMs - seen.Value < LineWaitMs) continue;
      _held.RemoveAt(i--);
      door.Book(Unnamed(drop));
    }
  }

  /// <summary>
  /// The board closed: a drop still held books as "unknown item", a line still waiting is
  /// logged and dropped, and later changes pass on.
  /// </summary>
  internal void Close()
  {
    ForgetClaimed();
    foreach (var (drop, _) in _held) door.Book(Unnamed(drop));
    _held.Clear();
    foreach (var l in _lines)
      log.Info($"[Capture] board closed with a purchase line no wallet drop paid - dropped: {l.Name} x{l.Quantity}");
    _lines.Clear();
    IsOpen = false;
  }

  /// <summary>
  /// Forgets held drops and waiting lines and shuts the board, booking nothing - unlike
  /// <see cref="Close"/>, which books a held drop as "unknown item": the door's held changes
  /// are cleared in the same reset, so a drop booked here would be a row no change backs.
  /// </summary>
  public void Reset()
  {
    _held.Clear();
    _lines.Clear();
    IsOpen = false;
  }

  /// <summary>Lets go of held drops the door no longer holds (booked by another claimant, or by the catchall).</summary>
  private void ForgetClaimed()
  {
    for (var i = _held.Count - 1; i >= 0; i--)
      if (!door.Holds(_held[i].Drop.Id)) _held.RemoveAt(i);
  }
}
