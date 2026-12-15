using System;

namespace Scrooge;

/// <summary>
/// Auto-clearing gate for the GC seal-wallet-full halt.
///
/// <para>Turn-in walks past heavier overflowing rows and stops only when no displayed
/// approved row fits under the seal cap. Unlike server timeouts, stuck dialogs, or
/// unreadable bags (which lack a reliable clearance sensor), the seal balance and cap are
/// exact, directly sensed numbers: once enough room opens for the cheapest pending item to
/// fit under the cap, the halt clears and turn-in re-offers.</para>
///
/// <para><b>Initiation still stands.</b> The round was already pressed; clearing the
/// gap once the wallet drains acts like arriving at the counter.</para>
///
/// <para>Pure and Dalamud-free: callers supply wallet balance, cap, and pending floor.</para>
/// </summary>
internal static class WalletHalt
{
  /// <summary>
  /// The phrase the turn-in writes into its wallet-full stop reason, and the ONE place
  /// either side spells it. A halt carries its reason as prose (RoundHalt is a message,
  /// by design - it is composed for a human to read), so recognizing this one halt means
  /// matching that prose. Keeping the literal here rather than at both ends is what stops
  /// the recognizer and the writer from drifting apart silently.
  /// </summary>
  internal const string Marker = "seal wallet nearly full";

  /// <summary>Is the round frozen on the wallet, specifically?</summary>
  internal static bool IsWalletHalt(RoundStage? haltStage, string? haltMessage)
    => haltStage == RoundStage.TurnIn
    && haltMessage != null
    && haltMessage.Contains(Marker, StringComparison.Ordinal);

  /// <summary>
  /// Should the wallet halt be cleared and the turn-in re-offered?
  /// </summary>
  /// <param name="roundActive">A round is underway (a cancelled round has no stage to re-offer).</param>
  /// <param name="haltStage">The halted stage, or null when flowing.</param>
  /// <param name="haltMessage">The halt's verbatim message.</param>
  /// <param name="current">Seals held, or null when the wallet is unreadable.</param>
  /// <param name="max">Seal cap for the player's rank, or null when unreadable.</param>
  /// <param name="cheapestPending">
  /// The SMALLEST seal reward among the rows still waiting at the turn-in, or 0 when
  /// there are none. Cheapest rather than "the next one in the list": the stage re-reads
  /// the delivery list at the counter and works whatever it finds, so the honest question
  /// is whether the wallet can hold ANY of the waiting work - if the cheapest fits, the
  /// stage has something to do. A pile whose every row is too big keeps the halt, which
  /// is the same answer the run would reach on its own a second later.
  /// </param>
  /// <param name="lastAutoResumeSeals">
  /// The seal balance anchored at the last wallet halt or auto-resume, or null when unanchored.
  ///
  /// <para>THE ANTI-SPIN. A pending item missing from the delivery list can be cheaper than
  /// every displayed row, so a resume can legitimately end in the same halt without turning
  /// anything in. Requiring either the seal balance or the seal cap to have moved since the
  /// last halt or auto-resume breaks the frame-rate loop without timers or retry counters.</para>
  /// </param>
  /// <param name="lastAutoResumeMax">
  /// The seal cap anchored alongside <paramref name="lastAutoResumeSeals"/>, or null when
  /// comparing balance only. A rank-up that raises the cap clears the anchor even if the
  /// held balance did not move.
  /// </param>
  internal static bool ShouldReoffer(
    bool roundActive,
    RoundStage? haltStage,
    string? haltMessage,
    uint? current,
    uint? max,
    int cheapestPending,
    uint? lastAutoResumeSeals = null,
    uint? lastAutoResumeMax = null)
  {
    if (!roundActive) return false;
    if (!IsWalletHalt(haltStage, haltMessage)) return false;
    if (current is not uint held || max is not uint cap) return false; // unreadable = stay put
    if (cheapestPending <= 0) return false;                            // nothing waiting to fit
    var sameBalance = lastAutoResumeSeals == held;
    var sameCap = lastAutoResumeMax is null || lastAutoResumeMax == cap;
    if (sameBalance && sameCap) return false;                          // wallet unchanged - don't spin
    return held + (uint)cheapestPending <= cap;
  }
}
