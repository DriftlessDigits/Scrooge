using System.Numerics;
using Scrooge.Rounds;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// WHERE THE PLAYER STANDS, read through a fake game (round capsule 6b). Each test hands
/// <see cref="RoundLocation"/> a <see cref="FakeGame"/> with known windows, condition flags
/// and supply tab, and checks each stage's location answer, what holds the player, and the
/// nearest bell - the answers the live window and conductor sites gave before the Viewer
/// held them.
/// </summary>
public class RoundLocationTests
{
  private static FakeGame Game(WindowState windows = default, ConditionState? conditions = null, int? tab = null)
    => new() { Windows = windows, Conditions = conditions ?? ConditionState.None, GcSupplyTab = tab };

  private static ConditionState Raised(params int[] flags) => ConditionState.With(100, flags);

  private static readonly WindowState Roster = new() { RetainerList = WindowFacts.Shown };
  private static readonly WindowState SellList = new() { RetainerSellList = WindowFacts.Shown };

  // ==========================================================================
  // The stage's place
  // ==========================================================================

  [Fact]
  public void ThePinch_HappensAtTheRoster_AndOnlyThere()
  {
    Assert.True(RoundLocation.Satisfied(Game(Roster), RoundStage.Pinch));
    // A sell view is a retainer already summoned, not the roster the pinch walks.
    Assert.False(RoundLocation.Satisfied(Game(SellList), RoundStage.Pinch));
    Assert.False(RoundLocation.Satisfied(Game(), RoundStage.Pinch));
  }

  [Fact]
  public void TheBellStages_HappenAtTheRosterOrASellView()
  {
    foreach (var stage in new[] { RoundStage.Recon, RoundStage.BellRun })
    {
      Assert.True(RoundLocation.Satisfied(Game(Roster), stage));
      Assert.True(RoundLocation.Satisfied(Game(SellList), stage));
      Assert.False(RoundLocation.Satisfied(Game(), stage));
      // A window the game holds but has not finished loading still counts as open.
      Assert.True(RoundLocation.Satisfied(Game(new WindowState { RetainerList = WindowFacts.Loading }), stage));
    }
    Assert.True(RoundLocation.AtRetainerBell(Game(SellList)));
    Assert.False(RoundLocation.AtRetainerBell(Game(new WindowState { RetainerHistory = WindowFacts.Shown })));
  }

  [Fact]
  public void TheTurnIn_NeedsTheSupplyWindowReady_OnTheExpertDeliveryTab()
  {
    var supply = new WindowState { GrandCompanySupplyList = WindowFacts.Shown };
    Assert.True(RoundLocation.Satisfied(Game(supply, tab: 2), RoundStage.TurnIn));
    Assert.False(RoundLocation.Satisfied(Game(supply, tab: 0), RoundStage.TurnIn));
    Assert.False(RoundLocation.Satisfied(Game(supply, tab: null), RoundStage.TurnIn));

    var loading = new WindowState { GrandCompanySupplyList = WindowFacts.Loading };
    Assert.False(RoundLocation.Satisfied(Game(loading, tab: 2), RoundStage.TurnIn));
    Assert.False(RoundLocation.Satisfied(Game(tab: 2), RoundStage.TurnIn));
  }

  [Fact]
  public void TheHinge_HappensAnywhere()
  {
    Assert.True(RoundLocation.Satisfied(Game(), RoundStage.Triage));
    Assert.True(RoundLocation.Satisfied(Game(conditions: Raised(RoundLocation.OccupiedInEvent)), RoundStage.Triage));
  }

  [Fact]
  public void TheMelt_IsReachable_FreeOrHeldOnlyByACloseableBellWindow()
  {
    Assert.True(RoundLocation.Satisfied(Game(), RoundStage.Desynth));
    // The bell holds the player with its roster up: the fire closes it on the way in.
    Assert.True(RoundLocation.Satisfied(Game(Roster, Raised(RoundLocation.OccupiedSummoningBell)), RoundStage.Desynth));
    // The bell's flag with none of its windows on screen is nothing the advisor can close.
    Assert.False(RoundLocation.Satisfied(Game(conditions: Raised(RoundLocation.OccupiedSummoningBell)), RoundStage.Desynth));
    // An NPC has the player: unknown, refused, roster or not.
    Assert.False(RoundLocation.Satisfied(Game(Roster, Raised(RoundLocation.OccupiedInEvent)), RoundStage.Desynth));
  }

  // ==========================================================================
  // What holds the player
  // ==========================================================================

  [Fact]
  public void Occupied_ByTheBell_ByAnEvent_OrFree_WithItsWords()
  {
    Assert.True(RoundLocation.PlayerOccupied(Raised(RoundLocation.OccupiedSummoningBell), out var why));
    Assert.Equal("the retainer bell is open", why);

    // The bell's words win when the bell and an event both hold the player.
    Assert.True(RoundLocation.PlayerOccupied(
      Raised(RoundLocation.OccupiedInEvent, RoundLocation.OccupiedSummoningBell), out why));
    Assert.Equal("the retainer bell is open", why);

    foreach (var flag in new[]
    {
      RoundLocation.OccupiedInEvent, RoundLocation.OccupiedInQuestEvent, RoundLocation.Occupied,
      RoundLocation.Occupied30, RoundLocation.Occupied33, RoundLocation.Occupied38, RoundLocation.Occupied39,
    })
    {
      Assert.True(RoundLocation.PlayerOccupied(Raised(flag), out why));
      Assert.Equal("you're occupied (an NPC or window has you)", why);
    }

    Assert.False(RoundLocation.PlayerOccupied(ConditionState.None, out why));
    Assert.Equal("", why);
  }

  [Fact]
  public void TheKnownOccupier_NamesTheRoster_OnlyWhenItIsTheOneWindowUp()
  {
    var bell = Raised(RoundLocation.OccupiedSummoningBell);

    Assert.True(RoundLocation.KnownOccupier(Game(Roster, bell), out var what));
    Assert.Equal("the retainer roster", what);

    // Innermost first: a sell view, the menu or the sale history over the roster names the window.
    foreach (var inner in new[]
    {
      Roster with { RetainerSellList = WindowFacts.Shown },
      Roster with { SelectString = WindowFacts.Shown },
      Roster with { RetainerHistory = WindowFacts.Shown },
    })
    {
      Assert.True(RoundLocation.KnownOccupier(Game(inner, bell), out what));
      Assert.Equal("the retainer window", what);
    }

    // The supply window is not the bell's.
    Assert.False(RoundLocation.KnownOccupier(
      Game(new WindowState { GrandCompanySupplyList = WindowFacts.Shown }, bell), out what));
    Assert.Equal("", what);
    // A roster up while an event holds the player is not the bell session.
    Assert.False(RoundLocation.KnownOccupier(Game(Roster, Raised(RoundLocation.OccupiedInEvent)), out _));
    // Free is not occupied at all.
    Assert.False(RoundLocation.KnownOccupier(Game(Roster), out _));
  }

  // ==========================================================================
  // The bell
  // ==========================================================================

  [Fact]
  public void TheNearestBell_MatchesTheClientsNameOrTheJpLiteral_AndPicksTheClosest()
  {
    var game = Game();
    game.Player = new PlayerFacts(1, Vector3.Zero);
    game.EventObjects =
    [
      new WorldObject(1, false, "Glocke", new Vector3(3f, 0f, 0f)),
      new WorldObject(2, false, RoundLocation.BellNameJp, new Vector3(2f, 0f, 0f)),
      new WorldObject(3, false, "Aetheryte", new Vector3(1f, 0f, 0f)),
    ];

    var seen = RoundLocation.NearestBell(game, "Glocke");
    Assert.Equal((nint)2, seen?.Object.Address);
    Assert.True(seen?.InRange);

    game.EventObjects = [game.EventObjects[0], game.EventObjects[2]];
    Assert.Equal((nint)1, RoundLocation.NearestBell(game, "Glocke")?.Object.Address);
    Assert.Null(RoundLocation.NearestBell(game, "Summoning Bell"));

    game.Player = null;
    Assert.Null(RoundLocation.NearestBell(game, "Glocke"));
  }
}
