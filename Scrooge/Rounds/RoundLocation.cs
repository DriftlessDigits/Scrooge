using System;
using System.Collections.Generic;

namespace Scrooge.Rounds;

/// <summary>
/// Pure player-position and occupancy predicates evaluated over an <see cref="IGame"/> viewer
/// for <see cref="RoundFlow"/> and live orchestrators alike.
///
/// <para>Live entry points on <see cref="RoundConductor"/> and orchestrators delegate here so
/// every caller reads the same location answer; closing blocking retainer windows stays with
/// <c>OccupancyTransition</c>.</para>
///
/// <para>Dalamud-free and linked into the tests.</para>
/// </summary>
internal static class RoundLocation
{
  // ==========================================================================
  // The condition flags read here (Dalamud's ConditionFlag ordinals, each named
  // after its member; LiveGame.ConditionFlagDrift checks them against the enum at
  // plugin load and logs an error for any that moved)
  // ==========================================================================

  /// <summary><c>ConditionFlag.Occupied</c>.</summary>
  internal const int Occupied = 25;

  /// <summary><c>ConditionFlag.Occupied30</c>.</summary>
  internal const int Occupied30 = 30;

  /// <summary><c>ConditionFlag.OccupiedInEvent</c> (an NPC talk, a menu an NPC opened).</summary>
  internal const int OccupiedInEvent = 31;

  /// <summary><c>ConditionFlag.OccupiedInQuestEvent</c>.</summary>
  internal const int OccupiedInQuestEvent = 32;

  /// <summary><c>ConditionFlag.Occupied33</c>.</summary>
  internal const int Occupied33 = 33;

  /// <summary><c>ConditionFlag.Occupied38</c>.</summary>
  internal const int Occupied38 = 38;

  /// <summary><c>ConditionFlag.Occupied39</c>.</summary>
  internal const int Occupied39 = 39;

  /// <summary><c>ConditionFlag.OccupiedSummoningBell</c>: a retainer bell session is open.</summary>
  internal const int OccupiedSummoningBell = 50;

  /// <summary>The Grand Company supply window's Expert Delivery tab (0 supply, 1 provisioning).</summary>
  internal const int ExpertDeliveryTab = 2;

  /// <summary>
  /// The JP literal of the retainer bell's name, matched beside the client's own (a sheet
  /// read, <c>GameSafe.BellName</c>). <b>Provenance:</b> AutoRetainer's <c>Lang.BellName</c>
  /// carries it alongside the same sheet read. Reference, not integration.
  /// </summary>
  internal const string BellNameJp = "リテイナーベル";

  // ==========================================================================
  // The stage's place
  // ==========================================================================

  /// <summary>
  /// Whether the player is standing where a stage happens. The ONE definition - the deck's
  /// fire gate, the deck's cursor, the run log's rail and the Round's flow all ask it.
  /// </summary>
  internal static bool Satisfied(IGame game, RoundStage stage) => stage switch
  {
    RoundStage.Pinch => AtBellRoster(game),
    // Desynthesize fails while occupied (open bell or NPC talk), so require ReachableUnoccupied:
    // a player held only by closeable retainer windows is reachable because Desynth closes them on entry.
    RoundStage.Desynth => ReachableUnoccupied(game),
    RoundStage.TurnIn => AtExpertDelivery(game),
    // Review happens anywhere; keep this arm explicit so it never falls through to the bell check.
    RoundStage.Triage => true,
    _ => AtRetainerBell(game), // the pinch's siblings - and recon - happen at a summoned retainer
  };

  /// <summary>The bell's roster is open - the pinch's place.</summary>
  internal static bool AtBellRoster(IGame game) => game.Windows.RetainerList.Open;

  /// <summary>
  /// True anywhere Hawk can start from: the bell roster (NavigateAndStartHawkRun
  /// hops to a retainer's sell view itself) or already inside a sell view.
  /// </summary>
  internal static bool AtRetainerBell(IGame game)
  {
    var windows = game.Windows;
    return windows.RetainerList.Open || windows.RetainerSellList.Open;
  }

  /// <summary>
  /// Whether the player is at the Grand Company's Expert Delivery: the supply window open
  /// AND ready, and its agent's selected tab the expert one. The window is asked first; a
  /// window not there leaves the tab unread.
  /// </summary>
  internal static bool AtExpertDelivery(IGame game)
  {
    if (game.Windows.GrandCompanySupplyList is not { Open: true, Ready: true }) return false;
    return game.GcSupplyTab == ExpertDeliveryTab;
  }

  // ==========================================================================
  // What holds the player
  // ==========================================================================

  /// <summary>
  /// Returns true when the player is in an occupied condition that causes the server to refuse
  /// Desynthesize even when SalvageDialog force-opens. <paramref name="why"/> describes the
  /// blocker, or is empty when unoccupied.
  /// </summary>
  internal static bool PlayerOccupied(ConditionState conditions, out string why)
  {
    if (conditions[OccupiedSummoningBell])
    {
      why = "the retainer bell is open";
      return true;
    }
    if (conditions[OccupiedInEvent]
        || conditions[OccupiedInQuestEvent]
        || conditions[Occupied]
        || conditions[Occupied30]
        || conditions[Occupied33]
        || conditions[Occupied38]
        || conditions[Occupied39])
    {
      why = "you're occupied (an NPC or window has you)";
      return true;
    }
    why = "";
    return false;
  }

  /// <summary>
  /// The retainer session's windows by addon name, INNERMOST FIRST, defined once: the sale
  /// history sits over the sell view, the sell view over the retainer menu, the menu over the
  /// roster - and it is closing the ROSTER, last, that finally ends the session and clears the
  /// occupancy flag. <see cref="KnownOccupier"/> asks them in this order and the occupancy
  /// clear (<c>OccupancyTransition</c>) closes them in it.
  /// </summary>
  internal static IReadOnlyList<string> SessionWindows { get; } =
    ["RetainerHistory", "RetainerSellList", "SelectString", "RetainerList"];

  /// <summary>
  /// Is the player occupied by something the advisor can CLOSE? True only for a retainer
  /// bell session with one of its windows actually on screen - the "unknown occupier" case
  /// (an NPC, a cutscene) reads false and its caller refuses. <paramref name="what"/> names
  /// the window, for the narration. The windows are asked in <see cref="SessionWindows"/>'
  /// order, innermost first, so the roster is named only when it is the one window open.
  /// </summary>
  internal static bool KnownOccupier(IGame game, out string what)
  {
    what = "";
    var conditions = game.Conditions;
    if (!PlayerOccupied(conditions, out _)) return false;
    if (!conditions[OccupiedSummoningBell]) return false;

    var windows = game.Windows;
    foreach (var name in SessionWindows)
    {
      if (!SessionWindow(windows, name).Open) continue;
      what = name == "RetainerList" ? "the retainer roster" : "the retainer window";
      return true;
    }
    return false;
  }

  /// <summary>One of <see cref="SessionWindows"/>, by its addon name, from the Viewer's window state.</summary>
  private static WindowFacts SessionWindow(WindowState windows, string name) => name switch
  {
    "RetainerHistory" => windows.RetainerHistory,
    "RetainerSellList" => windows.RetainerSellList,
    "SelectString" => windows.SelectString,
    "RetainerList" => windows.RetainerList,
    _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a retainer session window."),
  };

  /// <summary>
  /// Whether a stage that declares "un-occupied" can be reached from where the player
  /// stands: either he is already free, or the thing holding him is a window the advisor
  /// knows how to close. THE DECK'S LOCATION QUESTION READS THIS - a stage whose only
  /// blocker is a closeable window is reachable, because the fire clears it.
  /// </summary>
  internal static bool ReachableUnoccupied(IGame game)
    => !PlayerOccupied(game.Conditions, out _) || KnownOccupier(game, out _);

  // ==========================================================================
  // The bell
  // ==========================================================================

  /// <summary>
  /// The nearest summoning bell at any distance, or null when the player is not loaded or
  /// none is in sight: an event object named <paramref name="bellName"/> (the client's own
  /// language, a sheet read the caller makes) or <see cref="BellNameJp"/>. See
  /// <see cref="GameReads.NearestBell"/>.
  /// </summary>
  internal static BellSighting? NearestBell(IGame game, string bellName)
    => game.NearestBell(bellName, BellNameJp);
}
