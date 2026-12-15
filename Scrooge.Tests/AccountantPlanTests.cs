using System;
using System.Linq;
using Scrooge;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE ACCOUNTANT'S PURE HALF (Rounds unit 5). The wizard is five thousand lines of
/// Dalamud; these are the sentences inside it that are about STATE rather than
/// about pixels - what the Round's window is showing, what the pane is showing, and
/// what each step's fire verb renders - plus the rail's wording.
/// </summary>
public class AccountantPlanTests
{
  // ---- What the Round's window is showing (Movement 3, 2026-08-13) ----------
  //
  // This section replaces unit 5's routing tests. That ruling ("the door routes to
  // the dashboard when idle") was honest routing to the only idle surface there was:
  // the launch preview lived on the gil dashboard. The preview IS the idle screen
  // now, so the door opens one window and this decides what is inside it.

  [Fact]
  public void ScreenFor_NoRoundIsTheLaunchPreview()
  {
    // Drift, 08-13: "I won't want to need to open the Gil Dashboard to start a round.
    // That preview step should just be the initial Rounds screen." One press at the
    // bell lands on Make the Rounds, with no detour through the dashboard.
    Assert.Equal(RoundScreen.Preview, AccountantPlan.ScreenFor(roundLive: false, reportOwed: false));
  }

  [Fact]
  public void ScreenFor_ARoundIsTheWizard()
  {
    // Flowing or HELD - both are a Round to be in, and both draw the wizard, which is
    // where the resume line and its button live. A held round that showed the preview
    // would offer a second errand over the top of the one it is holding.
    Assert.Equal(RoundScreen.Wizard, AccountantPlan.ScreenFor(roundLive: true, reportOwed: false));
    Assert.Equal(RoundScreen.Wizard, AccountantPlan.ScreenFor(roundLive: true, reportOwed: true));
  }

  [Fact]
  public void ScreenFor_AnOwedReportOutranksThePreview()
  {
    // The report is what the player came back for; the preview is what he does next.
    // The screen carries both - report over preview - so an ended round is never a
    // dead end, and a dismissed one falls straight back to the preview.
    Assert.Equal(RoundScreen.Report, AccountantPlan.ScreenFor(roundLive: false, reportOwed: true));
  }

  [Fact]
  public void DoorLabel_TheDashboardDoorOpensAndNeverFires()
  {
    // Both labels are about opening a WINDOW. The dashboard reads the world; the
    // press that starts an errand is on the Round's own screen, and no wording here
    // may suggest otherwise.
    Assert.Equal("Open the Rounds", AccountantPlan.DoorLabel(roundLive: false));
    Assert.Equal("Open the Round", AccountantPlan.DoorLabel(roundLive: true));
  }

  // ---- What the pane is showing --------------------------------------------

  [Fact]
  public void PaneFor_AHaltOutranksEverything()
  {
    // A frozen round has one live verb and the pane has one job: say what died. Even
    // over the hinge, and even with a stage still offered - which cannot happen while
    // halted (Next answers null), but the precedence is asserted rather than assumed.
    Assert.Equal(StepPane.Halt, AccountantPlan.PaneFor(halted: true, offered: null));
    Assert.Equal(StepPane.Halt, AccountantPlan.PaneFor(halted: true, RoundStage.Triage));
    Assert.Equal(StepPane.Halt, AccountantPlan.PaneFor(halted: true, RoundStage.BellRun));
  }

  [Fact]
  public void PaneFor_NoOfferedStageIsTheCompletionPage()
  {
    // The cursor ran dry: nothing left to offer and no corpse to name. That is the
    // final page, and it is where the tally lives (spec section 5).
    Assert.Equal(StepPane.Completion, AccountantPlan.PaneFor(halted: false, offered: null));
  }

  [Fact]
  public void PaneFor_TheHingeIsTheBoardsOneHost()
  {
    // Ruled Q4: the board renders in exactly one place, and this is the predicate
    // that decides it. If this ever answers Board for a second stage, the board has a
    // second host and the ruling is quietly gone.
    Assert.Equal(StepPane.Board, AccountantPlan.PaneFor(halted: false, RoundStage.Triage));

    foreach (var stage in RoundPlan.Order)
    {
      if (stage == RoundStage.Triage) continue;
      Assert.Equal(StepPane.Run, AccountantPlan.PaneFor(halted: false, stage));
    }
  }

  // ---- Fire verb (Ruling 4: no redundant Start: buttons at the bell) -------

  [Fact]
  public void FireVerbFor_PinchWithFitConfirmInFullRound_ReturnsOverrideButton()
  {
    var verb = AccountantPlan.FireVerbFor(
      RoundStage.Pinch, RoundMode.FullRound, fitRequiresConfirm: true, estRoundMs: 1_500_000, ventureSecs: 600);

    Assert.Equal(FireVerbKind.OverrideButton, verb.Kind);
    Assert.StartsWith("Start anyway - ", verb.Label);
    Assert.Contains("25m round vs 10m return", verb.Label);
  }

  [Theory]
  [InlineData(RoundStage.Pinch, RoundMode.FullRound, false, "Listings starts automatically at the bell")]
  [InlineData(RoundStage.Pinch, RoundMode.RepriceListings, true, "Listings starts automatically at the bell")]
  [InlineData(RoundStage.Recon, RoundMode.FullRound, false, "Bag Scan starts automatically at the bell")]
  [InlineData(RoundStage.BellRun, RoundMode.FullRound, false, "Retainers starts automatically at the bell")]
  [InlineData(RoundStage.BellRun, RoundMode.RepriceListings, false, "Retainers starts automatically at the bell")]
  public void FireVerbFor_BellStagesWithoutOverride_RenderCalmAutoStartStatus(
    RoundStage stage, RoundMode mode, bool requiresConfirm, string expectedLabel)
  {
    var verb = AccountantPlan.FireVerbFor(stage, mode, requiresConfirm);

    Assert.Equal(FireVerbKind.BellAutoStatus, verb.Kind);
    Assert.Equal(expectedLabel, verb.Label);
  }

  [Theory]
  [InlineData(RoundStage.Desynth, "Start: Desynth")]
  [InlineData(RoundStage.TurnIn, "Start: GC Turn-in")]
  public void FireVerbFor_NonBellStages_KeepStartButton(RoundStage stage, string expectedLabel)
  {
    var verb = AccountantPlan.FireVerbFor(stage, RoundMode.FullRound, fitRequiresConfirm: false);

    Assert.Equal(FireVerbKind.StartButton, verb.Kind);
    Assert.Equal(expectedLabel, verb.Label);
  }

  // ---- The rail's wording ---------------------------------------------------

  [Fact]
  public void RailLine_ACurrentStepCarriesItsCountWithoutPerStageTimer()
  {
    var row = new RailRow(RoundStage.Recon, RailState.Current, 12, 48_000);

    var line = AccountantPlan.RailLine(row, "Bag Scan", tally: "");

    Assert.Equal(" > Bag Scan (12)", line);
  }

  [Fact]
  public void RailLine_PendingUnmeasuredStepDoesNotSayNoTimingYet()
  {
    var row = new RailRow(RoundStage.TurnIn, RailState.Pending, 4, null);

    Assert.Equal(" . GC Turn-in (4)",
      AccountantPlan.RailLine(row, "GC Turn-in", tally: ""));
  }

  [Fact]
  public void RailLine_TheHingeAndTheLiveRunSpeakTheRailsOwnWords()
  {
    // SF-P2: the vertical rail says exactly what the run log's horizontal one says,
    // because both now ask StageRail for the ETA slot instead of each hand-rolling it.
    var hinge = new RailRow(StageRail.Hinge, RailState.Current, 3, null, EtaBasis.WaitsOnYou);
    Assert.Equal(" > Review (3) - waits on you",
      AccountantPlan.RailLine(hinge, "Review", tally: ""));

    var walking = new RailRow(RoundStage.Pinch, RailState.Current, 0, 527_000, EtaBasis.LiveRun);
    Assert.Equal(" > Listings", AccountantPlan.RailLine(walking, "Listings", tally: ""));
  }

  [Fact]
  public void RailLine_AnEmptyStepWearsTheEmptyNoteAndNoEta()
  {
    // Done and Empty have no time left to spend whatever they count, so neither
    // quotes one - and the empty note is StageRail's single string.
    var row = new RailRow(RoundStage.Desynth, RailState.Empty, 0, null);

    Assert.Equal(" . Desynth  (nothing to do)",
      AccountantPlan.RailLine(row, "Desynth", tally: ""));
  }

  [Fact]
  public void RailLine_ATallyReplacesTheEmptyNote_AndDoesNotDuplicateFrozenCount()
  {
    // A finished step says what it DID. Even when Row.Count carries the frozen
    // stage tally, RailBody renders only the DoneTally phrase without repeating "(14)".
    var row = new RailRow(RoundStage.Recon, RailState.Done, 14, null);

    Assert.Equal(" x Bag Scan  14 items scanned",
      AccountantPlan.RailLine(row, "Bag Scan", tally: "14 items scanned"));
  }

  [Fact]
  public void RailLine_AHaltedStepWearsTheBang()
  {
    var row = new RailRow(RoundStage.BellRun, RailState.Halted, 7, null);

    Assert.StartsWith(" ! Retainers", AccountantPlan.RailLine(row, "Retainers", tally: ""));
  }

  // ---- The done tally -------------------------------------------------------

  [Fact]
  public void DoneTally_OnlyFinishedStepsGetOne()
  {
    foreach (var state in new[]
      { RailState.Pending, RailState.Current, RailState.Empty, RailState.Halted })
      Assert.Equal("", AccountantPlan.DoneTally(state, RoundStage.Recon, 14));

    Assert.Equal("14 items scanned",
      AccountantPlan.DoneTally(RailState.Done, RoundStage.Recon, 14));
  }

  [Fact]
  public void DoneTally_AStepThatProcessedNothingSaysNothing()
  {
    Assert.Equal("", AccountantPlan.DoneTally(RailState.Done, RoundStage.Desynth, 0));
  }

  [Fact]
  public void DoneTally_TheHingeHasNoTally_BecauseItsExecutorProcessesNothing()
  {
    Assert.Equal("", AccountantPlan.DoneTally(RailState.Done, RoundStage.Triage, 9));
  }

  [Fact]
  public void DoneTally_EachRunStageSpeaksInItsOwnUnits()
  {
    Assert.Equal("87 listings checked", AccountantPlan.DoneTally(RailState.Done, RoundStage.Pinch, 87));
    Assert.Equal("1 listing checked", AccountantPlan.DoneTally(RailState.Done, RoundStage.Pinch, 1));
    Assert.Equal("1 item scanned", AccountantPlan.DoneTally(RailState.Done, RoundStage.Recon, 1));
    Assert.Equal("6 worked at retainers", AccountantPlan.DoneTally(RailState.Done, RoundStage.BellRun, 6));
    Assert.Equal("18 desynthed", AccountantPlan.DoneTally(RailState.Done, RoundStage.Desynth, 18));
    Assert.Equal("42 turned in", AccountantPlan.DoneTally(RailState.Done, RoundStage.TurnIn, 42));
  }

  [Fact]
  public void StepperChipText_UsesFrozenDoneCountForDone_LiveCountForPendingOrCurrent_AndOmitsZero_WithoutGlyphs()
  {
    var done = new RailRow(RoundStage.Pinch, RailState.Done, 0, null);
    var current = new RailRow(RoundStage.BellRun, RailState.Current, 54, 45_000);
    var review = new RailRow(RoundStage.Triage, RailState.Current, 8, null, EtaBasis.WaitsOnYou);
    var pending = new RailRow(RoundStage.Desynth, RailState.Pending, 17, 15_000);
    var empty = new RailRow(RoundStage.TurnIn, RailState.Empty, 0, null);
    var pendingZero = new RailRow(RoundStage.TurnIn, RailState.Pending, 0, null);
    var halted = new RailRow(RoundStage.BellRun, RailState.Halted, 31, null);

    Assert.Equal("Listings (126)", AccountantPlan.StepperChipText(done, "Listings", 126));
    Assert.Equal("Retainers (54)", AccountantPlan.StepperChipText(current, "Retainers", 0));
    Assert.Equal("Review (8)", AccountantPlan.StepperChipText(review, "Review", 0));
    Assert.Equal("Desynth (17)", AccountantPlan.StepperChipText(pending, "Desynth", 0));
    Assert.Equal("GC Turn-in", AccountantPlan.StepperChipText(empty, "GC Turn-in", 0));
    Assert.Equal("GC Turn-in", AccountantPlan.StepperChipText(pendingZero, "GC Turn-in", 0));
    Assert.Equal("Retainers (31)", AccountantPlan.StepperChipText(halted, "Retainers", 0));
  }
}
