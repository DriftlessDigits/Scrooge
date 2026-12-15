namespace Scrooge.Capture;

/// <summary>
/// One change the game made to the wallet as observed on a frame: matches the shape of a
/// <c>gil_witness</c> row plus the active retainer name when the change lands at the summoning
/// bell. This is the unit the capture door arbitrates: adapters claim it, the catchall/bell
/// fallback takes it when unclaimed, and wallet-backed bookings must match one or be refused.
/// <see cref="Ts"/> is unix seconds, matching the table.
/// </summary>
internal readonly record struct WalletChange(
  long Id, long Ts, long OldGil, long NewGil, long Delta,
  uint Territory, string Flags, string Addons, string LastLine,
  string RetainerAtBell = "")
{
  /// <summary>
  /// The bell test: checks the condition flag alone. The retainer manager's active retainer
  /// stays populated away from the bell, so the retainer name is metadata only, never the test.
  /// </summary>
  internal bool AtBell => Flags.Contains("OccupiedSummoningBell");

  /// <summary>
  /// "spent" when the wallet went down, "earned" when it went up - the
  /// <c>transactions.direction</c> a booking for this change carries.
  /// </summary>
  internal string Direction => Delta < 0 ? "spent" : "earned";

  /// <summary>The size of the change, always positive; <see cref="Direction"/> carries the sign.</summary>
  internal long Amount => Delta < 0 ? -Delta : Delta;

  /// <summary>
  /// Witness context carried by catchall rows so they can be inspected later:
  /// "chat &lt;line&gt;; territory &lt;n&gt;; flags &lt;flags&gt;; retainer &lt;name&gt;".
  /// The retainer clause is included only when a retainer name is present.
  /// </summary>
  internal string Context =>
    $"chat {LastLine}; territory {Territory}; flags {Flags}"
    + (RetainerAtBell.Length > 0 ? $"; retainer {RetainerAtBell}" : "");
}
