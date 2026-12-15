namespace Scrooge;

/// <summary>Where the GC counter is, as the game sheets name it: the aetheryte to cast to, its territory, and its place name.</summary>
internal readonly record struct PortDestination(uint AetheryteId, uint TerritoryId, string Name);

/// <summary>What the deck should say about porting to the GC counter.</summary>
internal enum PortVerdict
{
  /// <summary>Offer the button. The human's click is the only thing that fires it.</summary>
  Offer,
  /// <summary>
  /// Offer a button that closes an open retainer-bell session (<see cref="OccupancyTransition"/>)
  /// before casting Teleport, clearing the standing occupation block in one click.
  /// </summary>
  OfferBellClose,
  /// <summary>Nothing to say - the port isn't relevant yet. Draw nothing.</summary>
  Silent,
  /// <summary>Portable in principle, but the walk is shorter - say so, offer nothing.</summary>
  WalkIsNearer,
  /// <summary>
  /// The game says "not right now" and it has not been saying it for long. The stage
  /// before this one is still closing its windows; say so quietly and wait. Becomes
  /// <see cref="Refuse"/> if it is still true when the grace window closes.
  /// </summary>
  Settling,
  /// <summary>We would have offered, and something is in the way. Name it out loud.</summary>
  Refuse,
}

/// <summary>The verdict plus the line that says it, in the spine's vocabulary.</summary>
internal readonly record struct PortDecision(PortVerdict Verdict, string Message)
{
  /// <summary>The one thing the button's draw checks.</summary>
  internal bool IsOffer => Verdict == PortVerdict.Offer;

  /// <summary>Nothing to draw at all.</summary>
  internal bool IsSilent => Verdict == PortVerdict.Silent;

  internal static readonly PortDecision Nothing = new(PortVerdict.Silent, "");
}

/// <summary>
/// Pure teleport prompt planner for Grand Company turn-ins. Teleporting moves the camera,
/// casts, and spends gil, so it is only offered as an explicit user-clicked button and never
/// auto-triggered. Arrival triggers no run event; arriving at the counter clears
/// <c>GcTurnInOrchestrator.AtExpertDelivery</c> naturally.
///
/// <para>Pure and Dalamud-free (linked into the test project).</para>
/// </summary>
internal static class PortPlan
{
  /// <summary>
  /// Maps <c>PlayerState.GrandCompany</c> (1 Maelstrom / 2 Order of the Twin Adder /
  /// 3 Immortal Flames) to its GC HQ <c>Aetheryte</c> row ID (8 / 2 / 9), or null when
  /// unaffiliated. Display names and territories are resolved from the Aetheryte sheet.
  /// </summary>
  internal static uint? AetheryteFor(byte grandCompany) => grandCompany switch
  {
    1 => 8u, // Maelstrom             -> Limsa Lominsa Lower Decks
    2 => 2u, // Order of the Twin Adder -> New Gridania
    3 => 9u, // Immortal Flames       -> Ul'dah - Steps of Nald
    _ => null,
  };

  /// <summary>
  /// The offer, or the reason there isn't one.
  ///
  /// <para>Order matters, and it is the difference between a quiet deck and a
  /// nagging one. The first two rungs are SILENT: a round that has not reached
  /// the turn-in, or has nothing to turn in, has no port question, and a deck that
  /// answered a question nobody asked is noise. Only once we WOULD have offered
  /// does a blocker become loud - that is the spine's rule (name the gap when the
  /// gap actually costs you something), applied to travel.</para>
  /// </summary>
  /// <param name="bellBehind">
  /// The bell stage is behind us - marked done, OR empty this round. Empty stages
  /// are skipped silently and never marked (see <see cref="RoundPlan.Next"/>), so
  /// "IsDone" alone would suppress the port on every night with no bell work.
  /// </param>
  /// <param name="pileCount">Rows waiting at the turn-in. Zero = no errand.</param>
  /// <param name="atCounter">The turn-in's place precondition is already met.</param>
  /// <param name="destination">The GC aetheryte's place name, or null when unknown.</param>
  /// <param name="inDestinationCity">The player is already standing in that aetheryte's territory.</param>
  /// <param name="castable">The game says Teleport can be cast right now.</param>
  /// <param name="blocked">Why it cannot be cast, phrased as the "but ..." half.</param>
  /// <param name="bellCloseable">
  /// The player is held ONLY by a retainer-bell session the advisor knows how to
  /// close (OccupancyTransition.KnownOccupier). This outranks the castability
  /// read entirely: an occupied player can never cast, the block never settles
  /// itself, and the honest answer is a button whose click closes the session
  /// and ports - not a status code the player can do nothing with.
  /// </param>
  /// <param name="blockSettled">
  /// True once a non-zero teleport action status has persisted past
  /// <see cref="GracePlan.AutoFireGraceMs"/>; false while transient UI teardown (e.g.,
  /// closing retainer windows) may still clear on its own. Any non-zero status is
  /// treated as transient until duration confirms otherwise.
  /// </param>
  internal static PortDecision Decide(
    bool bellBehind,
    int pileCount,
    bool atCounter,
    string? destination,
    bool inDestinationCity,
    bool castable,
    string blocked,
    bool blockSettled = true,
    bool bellCloseable = false)
  {
    // Not our turn yet, or no errand at the end of it. Say nothing.
    if (!bellBehind || pileCount <= 0) return PortDecision.Nothing;

    // Already there. The stage's own button is the thing to press, not a port.
    if (atCounter) return PortDecision.Nothing;

    if (string.IsNullOrEmpty(destination))
      return new(PortVerdict.Refuse,
        "Can't port - expected a Grand Company to port to, but you haven't joined one.");

    // Inside the destination city cluster (PlaceNameZone), walking beats paying a port fare;
    // phrase as "in town" because multi-zone cities cover adjacent zones.
    if (inDestinationCity)
      return new(PortVerdict.WalkIsNearer,
        $"you're in town already - the walk to {destination} beats the fare");

    // Bell occupation outranks castability because an active bell session blocks Teleport
    // permanently until closed; offer buttons carry empty message text (label suffices).
    if (bellCloseable)
      return new(PortVerdict.OfferBellClose, "");

    if (!castable)
      return blockSettled
        ? new(PortVerdict.Refuse, $"Can't port - expected Teleport to be castable, but {blocked}.")
        // The blocked text (status code and all) is deliberately NOT shown yet: a
        // number the player can do nothing about, for a state that clears itself in
        // under a second, is noise dressed as diagnostics. It comes back in full the
        // moment the block outlives the window.
        : new(PortVerdict.Settling, "Teleport isn't ready yet - waiting a moment.");

    return new(PortVerdict.Offer, "");
  }

  /// <summary>The button's own text. Short, because it sits beside the walk line.</summary>
  internal static string ButtonLabel(string destination) => $"Port to {destination}";

  /// <summary>The bell-close variant: the click does two things, so the label says both.</summary>
  internal static string BellCloseButtonLabel(string destination) => $"Close bell & port to {destination}";
}
