using System;
using System.Collections.Generic;
using System.Linq;
using Scrooge;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The launch strip's pure pieces: the one launch control's refusal, and the
/// completion banner's tally.
/// </summary>
public class LaunchStripTests
{
  // ========================================================================
  // The launch control: one button, and a reason when it refuses
  // ========================================================================

  // The three rulings-arm tests that used to live here were retired when Review moved
  // into the Round's single-screen Review stage.

  [Fact]
  public void Assess_FiresWhenThereIsWorkAndNothingOwed()
  {
    var state = LaunchControl.Assess(armedStages: 3, turnInIsTheOnlyWork: false,
      sealWalletFull: false);
    Assert.True(state.CanFire);
    Assert.Equal(LaunchBlock.None, state.Block);
    Assert.Equal("", state.Companion);
  }

  [Fact]
  public void Assess_NothingStagedRefusesWithItsOwnWords()
  {
    var state = LaunchControl.Assess(0, false, false);
    Assert.False(state.CanFire);
    Assert.Equal(LaunchBlock.NothingStaged, state.Block);
    Assert.Equal("nothing staged", state.Companion);
  }

  [Fact]
  public void Assess_FullWalletRefusesOnlyWhenTheTurnInIsTheWholeErrand()
  {
    // Narrow by construction: the wallet stops the turn-in, not the round. A night
    // with a bell to run still has an errand worth walking.
    Assert.True(LaunchControl.Assess(3, turnInIsTheOnlyWork: false, sealWalletFull: true).CanFire);

    var only = LaunchControl.Assess(1, turnInIsTheOnlyWork: true, sealWalletFull: true);
    Assert.False(only.CanFire);
    Assert.Equal(LaunchBlock.SealWalletFull, only.Block);
    Assert.Equal("seal wallet full", only.Companion);
  }

  [Fact]
  public void Assess_ASoleTurnInWithRoomStillFires()
    => Assert.True(LaunchControl.Assess(1, turnInIsTheOnlyWork: true, sealWalletFull: false).CanFire);

  // ========================================================================
  // The completion banner: "worked" only when the board is
  // ========================================================================

  [Fact]
  public void Banner_CleanBookIsTheOnlyBoardIsWorked()
  {
    var clean = WaitingTally.Clean;
    Assert.True(clean.BookIsClean);
    Assert.Equal("Round complete - the board is worked.", RoundBanner.Lead(clean));
    Assert.Equal("", RoundBanner.Count(clean));
    Assert.Equal("", RoundBanner.Breakdown(clean));
    // No jump target: unit 5 deleted it with the standalone desk (see RoundBanner).
  }

  [Fact]
  public void Banner_OneUnruledRowIsEnoughToStopSayingWorked()
  {
    var t = new WaitingTally(1, 0);
    Assert.False(t.BookIsClean);
    Assert.Equal("Round complete -", RoundBanner.Lead(t));
    Assert.Equal("1 row still waiting on you", RoundBanner.Count(t));
  }

  [Fact]
  public void Banner_TotalIsBothSourcesAdded()
  {
    var t = new WaitingTally(3, 2);
    Assert.Equal(5, t.Total);
    Assert.Equal("5 rows still waiting on you", RoundBanner.Count(t));
  }

  [Fact]
  public void Banner_BreakdownNamesEachSource()
  {
    var t = new WaitingTally(3, 2);
    Assert.Equal("(3 standing flagged, 2 staged)", RoundBanner.Breakdown(t));
  }

  [Fact]
  public void Banner_BreakdownOmitsZeroSources()
  {
    var t = new WaitingTally(0, 2);
    Assert.Equal("(2 staged)", RoundBanner.Breakdown(t));
  }

  // ---- Stage all: the zero case is a state, not an armed verb (Movement 4) ----

  // The five StageAll pins retired with the button (Task 4, 08-15): the in-list bulk
  // verb died with the pile groups that hosted it, so the module they pinned is gone.
  }
