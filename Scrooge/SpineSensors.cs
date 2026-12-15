
namespace Scrooge;

/// <summary>
/// Dalamud-side spine sensors: reads live game state into pure
/// <see cref="FacetReading"/> values for <see cref="SpineEvaluator"/> by wrapping
/// existing game-state checks:
/// <list type="bullet">
///   <item>occupancy -> <see cref="DesynthOrchestrator.PlayerOccupied"/></item>
///   <item>view/place addon presence -> <see cref="LiveGame.IsReady"/></item>
///   <item>the GC Expert Delivery tab ->
///     <see cref="GcTurnInOrchestrator.AtExpertDelivery"/></item>
/// </list>
/// Kept out of the linked test set so <see cref="Spine"/>/<see cref="SpineEvaluator"/>
/// stay Dalamud-free.
/// </summary>
internal static class SpineSensors
{
  /// <summary>
  /// Occupancy reading. The game refuses commands like Desynthesize while the
  /// player is occupied (open bell, NPC talk); <c>why</c> becomes the "but ..."
  /// half of the refusal ("the retainer bell is open").
  /// </summary>
  internal static FacetReading Unoccupied()
  {
    var occupied = DesynthOrchestrator.PlayerOccupied(out var why);
    return new FacetReading(!occupied, occupied ? why : "you're free to act");
  }

  /// <summary>
  /// Whether a named addon is open AND ready. <paramref name="absent"/> is the
  /// "but ..." half of the refusal when it is not (phrased per call site).
  /// </summary>
  internal static FacetReading AddonReady(string addonName, string absent)
  {
    var ready = LiveGame.IsReady(addonName);
    return new FacetReading(ready, ready ? "it's open" : absent);
  }

  /// <summary>
  /// Whether ANY of <paramref name="addonNames"/> is open AND ready - the reading
  /// is met on the first that is. Used when one place is evidenced by more than one
  /// addon: the retainer bell shows the roster (<c>RetainerList</c>) when idle, but
  /// the game CLOSES that roster once a retainer is summoned and shows the sell view
  /// (<c>RetainerSellList</c>) instead once a retainer is summoned. Either open still means the
  /// player is standing at the bell. <paramref name="absent"/> is the "but ..." half
  /// of the refusal when none are ready.
  /// </summary>
  internal static FacetReading AnyAddonReady(string[] addonNames, string absent)
  {
    foreach (var name in addonNames)
    {
      if (LiveGame.IsReady(name))
        return new FacetReading(true, "it's open");
    }
    return new FacetReading(false, absent);
  }

  /// <summary>
  /// Whether the player is at their GC's Expert Delivery tab (list open AND the
  /// agent's SelectedTab == Expert Delivery) - the exact check the GC turn-in
  /// run and the deck already gate on.
  /// </summary>
  internal static FacetReading AtExpertDelivery()
  {
    var at = GcTurnInOrchestrator.AtExpertDelivery();
    return new FacetReading(at, at ? "it's open" : "the Expert Delivery window isn't open");
  }
}
