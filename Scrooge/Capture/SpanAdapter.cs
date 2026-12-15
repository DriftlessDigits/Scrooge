namespace Scrooge.Capture;

/// <summary>
/// A writer whose gil arrives over a stretch of time rather than on one line - such as a duty's
/// rewards or a window taking multiple deductions. Declares a span (<see cref="Open"/> to
/// <see cref="Close"/>) and claims every witnessed change inside it, one booking row per
/// change, tagged with its capture class and named for the span so readers can aggregate rows
/// while keeping the book joinable row-for-row with wallet witness records. Leaving a span open
/// mislabels only its own changes without siloing the catchall. The duty, quest, FATE, FC chest,
/// custom delivery, and Wondrous Tails spans are all instances, and <c>RepairAdapter</c> wraps
/// one to add item-count lines; only the duty span sets <see cref="Encloses"/> so the
/// <see cref="Arbiter"/> never lets it contest a finer claim inside a duty.
/// </summary>
internal sealed class SpanAdapter(string source, bool encloses = false) : IClaimAdapter, ISpan
{
  public string Source { get; } = source;

  /// <inheritdoc/>
  public bool Encloses { get; } = encloses;

  /// <summary>True between <see cref="Open"/> and <see cref="Close"/>; while it is, every change offered here is claimed.</summary>
  public bool IsOpen { get; private set; }

  /// <summary>What each row's <c>item_name</c> says: the duty, the quest, the FATE, the window.</summary>
  internal string Name { get; private set; } = "";

  /// <summary>Who each row's gil went to or came from; the exchange windows name their addon, the rewards leave it empty.</summary>
  internal string Counterparty { get; private set; } = "";

  /// <summary>Starts the span: from here on this adapter claims every change it is offered, under this name.</summary>
  public void Open(string name = "", string counterparty = "")
  {
    Name = name;
    Counterparty = counterparty;
    IsOpen = true;
  }

  /// <summary>
  /// Names the open span when its name is read after it opened (a FATE's title is on the
  /// window at PostSetup, after PreSetup opened the span). Rows already booked keep their name.
  /// </summary>
  internal void Rename(string name) => Name = name;

  /// <summary>Ends the span: later changes pass to the next adapter, or to the catchall.</summary>
  public void Close()
  {
    IsOpen = false;
    Name = "";
    Counterparty = "";
  }

  /// <summary>Closes the span: a span left open across a logout or unload would claim the next session's changes under a stale name.</summary>
  public void Reset() => Close();

  public Booking? Claim(WalletChange change) => IsOpen ? BookingFor(change) : null;

  /// <summary>
  /// Builds one span booking: the span's name, quantity one, unit price equal to the amount,
  /// direction from the change's sign, and the change's witness context for later inspection.
  /// </summary>
  internal Booking BookingFor(WalletChange change) =>
    Booking.Item(change.Ts, change.Direction, Source, change.Amount,
      itemId: 0, itemName: Name, category: "", quantity: 1, unitPrice: (int)change.Amount,
      isHq: false, counterparty: Counterparty, context: change.Context);
}
