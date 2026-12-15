namespace Scrooge;

/// <summary>
/// Pure gate and range constants for automatically interacting with a nearby summoning bell
/// during an active Round.
///
/// <para>Only ever permits interaction inside an active, un-halted Round when no run is busy
/// and no melt awaits confirmation. Pure and clock-injected for testing; object-table reads
/// and the interact call remain in Dalamud-bound code.</para>
/// </summary>
internal static class BellReach
{
  /// <summary>
  /// Maximum raw center-to-center distance in yalms within which the game accepts an
  /// interact on a standard summoning bell (matching AutoRetainer's measured origin range).
  /// </summary>
  internal const float InteractRangeYalms = 4.6f;

  /// <summary>
  /// Maximum raw center-to-center distance in yalms for a bell inside housing or an
  /// apartment (<c>HousingEventObject</c>).
  /// </summary>
  internal const float HousingInteractRangeYalms = 6.5f;

  /// <summary>The reach the game will honour for this bell.</summary>
  internal static float ValidRangeFor(bool housingEventObject)
    => housingEventObject ? HousingInteractRangeYalms : InteractRangeYalms;

  /// <summary>
  /// True when <paramref name="rawYalms"/> (center-to-center) is strictly below the valid
  /// interaction range for the bell's object type.
  /// </summary>
  internal static bool IsReachable(float rawYalms, bool housingEventObject)
    => rawYalms < ValidRangeFor(housingEventObject);

  /// <summary>
  /// Cooldown between bell interact attempts in milliseconds so per-frame flow ticks do
  /// not spam interact calls when a reach fails or is refused.
  /// </summary>
  internal const int CooldownMs = 5000;

  /// <summary>
  /// The beat between deciding to reach and the hand moving, in milliseconds. This is
  /// only the BASE: the caller runs it through the same ApplyJitter every other click
  /// gets, and that helper floors its result at 1000ms whenever jitter is enabled - so
  /// the observed pause is ~0.6s with jitter off and ~1s with it on. Either reads as a
  /// person noticing the bell rather than a script snapping to it.
  /// </summary>
  internal const int ReachDelayMs = 600;

  /// <summary>
  /// Should the advisor reach for the bell right now?
  /// </summary>
  /// <param name="roundActive">A human-pressed round is live and un-halted.</param>
  /// <param name="stageHappensAtBell">The offered stage's place is a bell (the pinch and the bell run).</param>
  /// <param name="anyRunBusy">Any executor is working - the wheel belongs to it.</param>
  /// <param name="meltStaged">A melt is staged and awaits player confirmation - never reach past it.</param>
  /// <param name="unoccupied">The game will accept an interact (no bell session, no NPC, no cutscene).</param>
  /// <param name="bellAddonOpen">A bell window is already up - there is nothing to reach for.</param>
  /// <param name="bellInRange">
  /// A targetable Summoning Bell is within its own valid reach (see
  /// <see cref="IsReachable"/>). Targetability is folded into the sensor rather than
  /// carried as a second operand here: an untargetable bell is not a bell you can
  /// reach, and splitting it would let the two answers disagree on the same frame.
  /// </param>
  /// <param name="nowMs">Monotonic clock.</param>
  /// <param name="lastReachMs">When the last reach fired; 0 = never.</param>
  internal static bool ShouldReach(
    bool roundActive,
    bool stageHappensAtBell,
    bool anyRunBusy,
    bool meltStaged,
    bool unoccupied,
    bool bellAddonOpen,
    bool bellInRange,
    long nowMs,
    long lastReachMs)
  {
    if (!roundActive) return false;          // the first law, structurally
    if (!stageHappensAtBell) return false;   // the melt and the turn-in are not bell work
    if (anyRunBusy) return false;
    if (meltStaged) return false;
    if (!unoccupied) return false;           // the game refuses an interact while occupied
    if (bellAddonOpen) return false;         // already there - the gate will pass on its own
    if (!bellInRange) return false;          // still walking; the walk line owns this
    return lastReachMs <= 0 || nowMs - lastReachMs >= CooldownMs;
  }
}
