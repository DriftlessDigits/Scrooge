using System;
using System.Linq;

namespace Scrooge.Capture.Adapters;

/// <summary>
/// THE WRITER OF <c>fare</c> (NPC ferry, chocobo porter, airship): the SelectYesno whose
/// prompt names a gil amount (<see cref="FarePrompt"/>), in a territory whose Warp rows carry
/// a gil condition, ARMS a candidate; the wallet change that drops by exactly that amount
/// while <c>BetweenAreas</c> is set is the fare, claimed at that frame. The prompt always
/// comes before the payment, so this is the line-first shape only, with a thirty-second leash.
/// A fare-sized drop with no travel behind it (a vendor confirm in a port town) is not a
/// fare: it is declined, logged at info, and the candidate dropped. Any other wallet move leaves the
/// candidate waiting. The zone change that follows names the destination; <see cref="OnBooked"/>
/// hands the tracker the row id for that handshake.
/// </summary>
internal sealed class FareAdapter(ICaptureLog log) : IClaimAdapter
{
  /// <summary>How long a prompted fare waits for its wallet drop before it expires unpaid.</summary>
  internal const int LeashMs = 30_000;

  private (int Amount, string Prompt, uint Territory, long ArmedMs)? _candidate;

  public string Source => GilSources.Fare;

  /// <summary>True while a prompted fare waits for its wallet drop.</summary>
  internal bool IsArmed => _candidate is not null;

  /// <summary>Told the row id of every fare booked - the destination handshake's start.</summary>
  internal Action<long>? OnBooked { get; set; }

  /// <summary>A fare prompt opened: the amount it names is the candidate. A later prompt replaces an earlier one.</summary>
  internal void Arm(int amount, string prompt, uint territory, long nowMs) =>
    _candidate = (amount, prompt, territory, nowMs);

  /// <summary>
  /// Builds the <c>fare</c> booking: plain gil, spent, carrying the prompt, the territory it was
  /// paid from, and the condition flags at the drop as context.
  /// </summary>
  internal static Booking BookingFor(int amount, string prompt, uint territory, string flags, long timestamp) =>
    Booking.Gil(timestamp, "spent", GilSources.Fare, amount,
      context: $"prompt \"{prompt}\"; from territory {territory}; flags {flags}");

  public Booking? Claim(WalletChange change)
  {
    if (_candidate is not { } c) return null;
    if (change.Direction != "spent" || change.Amount != c.Amount)
    {
      log.Debug($"[Capture] fare candidate: wallet moved {MoneyText.SignedGil(change.Delta, signZero: false)} while waiting for {MoneyText.Gil(c.Amount)}g - still owed");
      return null;
    }
    _candidate = null;
    if (!change.Flags.Split('|').Contains("BetweenAreas"))
    {
      log.Info($"[Capture] fare candidate dropped {MoneyText.Gil(c.Amount)}g with no travel behind it - not a fare, not booked: {c.Prompt}");
      return null;
    }
    return BookingFor(c.Amount, c.Prompt, c.Territory, change.Flags, change.Ts);
  }

  /// <inheritdoc/>
  public void Booked(Booking booking, long rowId, long nowMs) => OnBooked?.Invoke(rowId);

  /// <summary>Drops a candidate older than the leash, with a debug line.</summary>
  public void Expire(long nowMs)
  {
    if (_candidate is not { } c || nowMs - c.ArmedMs <= LeashMs) return;
    _candidate = null;
    log.Debug($"[Capture] fare candidate expired unpaid: {MoneyText.Gil(c.Amount)}g ({c.Prompt})");
  }

  /// <summary>Forgets a prompted fare.</summary>
  public void Reset() => _candidate = null;
}
