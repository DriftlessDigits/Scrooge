namespace Scrooge.Capture;

/// <summary>
/// ONE BOOKING RECORD: every captured <c>transactions</c> row is constructed as one of these and
/// mapped directly onto <c>GilStorage.Book</c> so writers stay aligned on columns.
/// <see cref="WalletBacked"/> declares whether the wallet must show this gil moving: true for
/// wallet payouts/receipts, false for retainer sales (whose gil lands in the retainer rather than
/// the wallet). The door refuses any wallet-backed booking not backed by a witnessed change.
/// </summary>
internal sealed record Booking(
  long Timestamp, string Direction, string Source, long Amount,
  uint ItemId, string ItemName, string Category, int Quantity, int UnitPrice, bool IsHq,
  string RetainerName, string Counterparty, bool IsPending, string MarketCity, string Context,
  bool WalletBacked)
{
  /// <summary>
  /// Plain gil with no item behind it - quantity one, unit price equal to the amount - matching
  /// the shape booked by <see cref="GilSources.Catchall"/> rows.
  /// </summary>
  internal static Booking Gil(long timestamp, string direction, string source, long amount,
      string context = "", string retainerName = "", string counterparty = "", bool walletBacked = true) =>
    new(timestamp, direction, source, amount, 0, "", "", 1, (int)amount, false,
      retainerName, counterparty, false, "", context, walletBacked);

  /// <summary>
  /// Builds an item-backed booking with default empty metadata for retainer, pending state,
  /// market city, and context.
  /// </summary>
  internal static Booking Item(long timestamp, string direction, string source, long amount,
      uint itemId, string itemName, string category, int quantity, int unitPrice, bool isHq,
      string counterparty, string retainerName = "", bool walletBacked = true, bool isPending = false,
      string marketCity = "", string context = "") =>
    new(timestamp, direction, source, amount, itemId, itemName, category, quantity, unitPrice, isHq,
      retainerName, counterparty, isPending, marketCity, context, walletBacked);

  /// <summary>Plain gil for a witnessed change, under the claimant's capture class.</summary>
  internal static Booking For(WalletChange change, string source) =>
    Gil(change.Ts, change.Direction, source, change.Amount, change.Context);
}
