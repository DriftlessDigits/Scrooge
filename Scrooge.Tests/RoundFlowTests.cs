using Scrooge.Rounds;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The completion hub (<see cref="RunFlow"/>) is one static queue, so every test that reports
/// through it and pumps it runs in this one collection, never beside another.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RunFlowHubCollection
{
  internal const string Name = "the run-completion hub";
}

/// <summary>
/// THE ROUND'S FLOW, RUN IN A TEST (round capsule 6a). Each test builds a Round the way the
/// conductor does live - the cursor, the hinge's commit, the board, and <see cref="RoundFlow"/>
/// over a <see cref="FakeActor"/>, a <see cref="FakeGame"/> and a <see cref="FakeClock"/> -
/// ticks the flow, and finishes a stage the way an executor does: by reporting a completion
/// through the real hub and pumping it, so the flow hears it through its subscription.
///
/// <para>What is pinned is what the Round does, read off the Actor (what it was asked to
/// start), the cursor (what is marked, what halted) and the host (what was saved, flashed,
/// noted) - not how the methods are written.</para>
/// </summary>
[Collection(RunFlowHubCollection.Name)]
public sealed class RoundFlowTests : IDisposable
{
  private readonly RoundPlan _round = new();
  private readonly FakeActor _actor = new();
  private readonly FakeRoundHost _host = new();
  private readonly FakeRoundBoard _board = new();

  /// <summary>
  /// The world the flow reads where the player stands from. It starts with the player
  /// standing where every stage happens: the bell's roster open, the supply window open on
  /// Expert Delivery, nothing holding him.
  /// </summary>
  private readonly FakeGame _game = new()
  {
    Windows = new WindowState { RetainerList = WindowFacts.Shown, GrandCompanySupplyList = WindowFacts.Shown },
    GcSupplyTab = RoundLocation.ExpertDeliveryTab,
  };
  private readonly HingeCommit _hinge;
  private readonly RoundFlow _flow;

  public RoundFlowTests()
  {
    RunFlow.Clear();
    _hinge = new HingeCommit(() => _round.Active && _round.IsDone(RoundStage.Triage),
      () => null, _ => { }, _ => { });
    _flow = new RoundFlow(_round, _hinge, _board, _actor, _game, FakeClock.AtUnix(1_800_000_000), _host);
    RunFlow.Completed += _flow.OnRunCompleted;
  }

  public void Dispose()
  {
    RunFlow.Completed -= _flow.OnRunCompleted;
    RunFlow.Clear();
  }

  /// <summary>A pressed Round, with the world as <paramref name="deck"/> says.</summary>
  private void StartRound(DeckState deck, RoundMode mode = RoundMode.FullRound)
  {
    _round.Start(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), runId: 7, mode: mode);
    _board.Deck = deck;
    _flow.PublishDeck(deck);
  }

  /// <summary>An executor's report, heard on the next framework tick.</summary>
  private static void Finish(RunCompletion completion)
  {
    RunFlow.Report(completion);
    RunFlow.Pump();
  }

  [Fact]
  public void APinchCompletes_TheStageMarks_AndTheFlowOffersRecon()
  {
    StartRound(RoundFlowDecks.Empty(pinch: true, reconStale: 5));

    _flow.FlowTick();
    Assert.Equal(["pinch"], _actor.Asked);
    Assert.Equal(RoundStage.Pinch, _flow.StageInFlight);

    // The stage owns the wheel until its completion lands: no second pinch, no recon.
    _flow.FlowTick();
    Assert.Equal(["pinch"], _actor.Asked);

    // The pinch read the boards fresh; the world it leaves has recon work and no pinch work.
    _board.Deck = RoundFlowDecks.Empty(pinch: false, reconStale: 5);
    Finish(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 12)));

    Assert.True(_round.IsDone(RoundStage.Pinch));
    Assert.Null(_flow.StageInFlight);
    Assert.Equal(12, _flow.StageTally[RoundStage.Pinch]);
    Assert.Contains("refresh all", _host.Called);
    Assert.Contains("persist", _host.Called);
    // A stage that hands off to the next one does not flash.
    Assert.DoesNotContain("flash", _host.Called);

    _flow.FlowTick();
    Assert.Equal(["pinch", "recon"], _actor.Asked);
    Assert.Equal(RoundStage.Recon, _flow.StageInFlight);
  }

  [Fact]
  public void APinchDies_TheRoundHalts_OnItsStage_AndNothingFiresPastIt()
  {
    StartRound(RoundFlowDecks.Empty(pinch: true, reconStale: 5));
    _flow.FlowTick();

    Finish(RunCompletion.Died(RunKind.Pinch, "the board stopped answering"));

    Assert.True(_round.Halted);
    Assert.Equal(RoundStage.Pinch, _round.HaltStage);
    Assert.False(_round.IsDone(RoundStage.Pinch));
    Assert.Null(_flow.StageInFlight);
    Assert.Contains("flash", _host.Called);

    _flow.FlowTick();
    Assert.Equal(["pinch"], _actor.Asked);
  }

  [Fact]
  public void ARunTheRoundDidNotFire_MarksNothing_AndHaltsNothing()
  {
    StartRound(RoundFlowDecks.Empty(pinch: true, reconStale: 5));
    _flow.FlowTick(); // the pinch is in flight

    // A recon the player fired by hand dies; the Round's claim is the pinch.
    Finish(RunCompletion.Died(RunKind.Recon, "a refused road"));

    Assert.False(_round.Halted);
    Assert.False(_round.IsDone(RoundStage.Recon));
    Assert.Equal(RoundStage.Pinch, _flow.StageInFlight);
  }

  [Fact]
  public void TheBell_RunsItsStandingLegThenItsListingLeg_AndMarksOnTheSecondCompletion()
  {
    StartRound(RoundFlowDecks.Empty(bellList: 3, reprice: 2));
    _round.MarkDone(RoundStage.Triage); // the player pressed Continue
    _board.StandingLegRuns = true;
    _board.ListSet.Add(new Scrooge.Board.RoutedItem { ItemId = 5057 });

    _flow.FlowTick();
    Assert.Equal(["standing leg"], _board.Handed);
    Assert.Equal(RoundStage.BellRun, _flow.StageInFlight);

    // The standing leg reports; the listing leg it was holding fires off the re-read world.
    Finish(RunCompletion.Done(RunKind.Standing, new RunFacts(null, 2)));
    Assert.Equal(["standing leg", "bell run 1+0+0"], _board.Handed);
    Assert.Contains("refresh bags", _host.Called);
    Assert.Contains("refresh listings", _host.Called);
    Assert.False(_round.IsDone(RoundStage.BellRun));
    Assert.Equal(RoundStage.BellRun, _flow.StageInFlight);

    Finish(RunCompletion.Done(RunKind.Bell, new RunFacts(null, 1)));
    Assert.True(_round.IsDone(RoundStage.BellRun));
    Assert.Null(_flow.StageInFlight);
    // One stage, two legs: the tally adds.
    Assert.Equal(3, _flow.StageTally[RoundStage.BellRun]);
  }

  [Fact]
  public void TheMelt_Stages_WaitsOnThePlayersPress_AndMarksWhenTheMeltCompletes()
  {
    StartRound(RoundFlowDecks.Empty(melt: 2));
    _round.MarkDone(RoundStage.Triage);
    _board.MeltVariants.Add((1601u, false));

    _flow.FlowTick();
    Assert.Equal(["clear for melt", "coffers", "salvage"], _actor.Asked);
    Assert.True(_flow.MeltStaged);
    // The press is owed: the flash says so, and the flow holds.
    Assert.Contains("flash", _host.Called);
    _flow.FlowTick();
    Assert.Equal(3, _actor.Asked.Count);

    Finish(RunCompletion.Done(RunKind.Melt, new RunFacts(DesynthRunId: 41, ItemsProcessed: 2)));
    Assert.False(_flow.MeltStaged);
    Assert.True(_round.IsDone(RoundStage.Desynth));
  }

  [Fact]
  public void ThePinch_WaitsForTheRoster_ThePlayerStandsWhereTheViewerSays()
  {
    StartRound(RoundFlowDecks.Empty(pinch: true, reconStale: 5));
    _game.Windows = default; // walked away from the bell: no roster, no bell in sight

    _flow.FlowTick();
    Assert.DoesNotContain("pinch", _actor.Asked);
    Assert.DoesNotContain("reach for bell", _actor.Asked);

    _game.Windows = _game.Windows with { RetainerList = WindowFacts.Shown };
    _flow.FlowTick();
    Assert.Equal(["pinch"], _actor.Asked);
  }

  [Fact]
  public void ABellInReach_WithNoRosterOpen_TheFlowReachesForIt_OffTheViewersObjects()
  {
    StartRound(RoundFlowDecks.Empty(pinch: true, reconStale: 5));
    _game.Windows = default;
    _game.Player = new PlayerFacts(HomeWorld: 1, Position: System.Numerics.Vector3.Zero);
    _game.EventObjects = [new WorldObject(1, false, "Summoning Bell", new System.Numerics.Vector3(2f, 0f, 0f))];

    _flow.FlowTick();

    Assert.Equal(["reach for bell"], _actor.Asked);
    Assert.Contains("say: [Scrooge] Reached for the retainer bell (2.0y).", _host.Called);
  }

  [Fact]
  public void ABellInReach_WhileAnEventHoldsThePlayer_IsNotReachedFor()
  {
    StartRound(RoundFlowDecks.Empty(pinch: true, reconStale: 5));
    _game.Windows = default;
    _game.Conditions = ConditionState.With(100, RoundLocation.OccupiedInEvent);
    _game.Player = new PlayerFacts(HomeWorld: 1, Position: System.Numerics.Vector3.Zero);
    _game.EventObjects = [new WorldObject(1, false, "Summoning Bell", new System.Numerics.Vector3(2f, 0f, 0f))];

    _flow.FlowTick();

    Assert.DoesNotContain("reach for bell", _actor.Asked);
  }

  [Fact]
  public void NothingLeftToOffer_EndsTheRound_OnTheTick()
  {
    StartRound(RoundFlowDecks.Empty());

    _flow.FlowTick();

    Assert.Empty(_actor.Asked);
    Assert.Equal(["end round"], _host.Called);
  }

  [Fact]
  public void CleanFinishTeardown_EmitsNoStopStageActs()
  {
    StartRound(RoundFlowDecks.Empty(pinch: true));
    _flow.FlowTick();
    _board.Deck = RoundFlowDecks.Empty();
    Finish(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 3)));

    _flow.FlowTick();
    Assert.Equal(["end round"], _host.Called.Where(c => c == "end round"));

    _flow.AbortIfRequested(null);

    Assert.DoesNotContain(_actor.Asked, a => a.StartsWith("stop ", StringComparison.Ordinal));
  }

  [Fact]
  public void CancelTeardown_EmitsStopStageWithReason()
  {
    StartRound(RoundFlowDecks.Empty(pinch: true));
    _flow.FlowTick(); // Pinch is now in flight

    _flow.AbortIfRequested("the round was abandoned");

    Assert.Contains("stop Pinch: the round was abandoned", _actor.Asked);
  }

  [Fact]
  public void RepriceListings_PinchRunsEvenWhenBoardFresh_SkipsReviewCleanly_AndEnds()
  {
    // BoardFresh (pinch: false) skips Pinch in FullRound, NEVER in RepriceListings.
    var deck = RoundFlowDecks.Empty(pinch: false, reconStale: 5, melt: 3, bellList: 4,
      mode: RoundMode.RepriceListings);
    StartRound(deck, RoundMode.RepriceListings);

    _flow.FlowTick();
    Assert.Equal(["pinch"], _actor.Asked);
    Assert.Equal(RoundStage.Pinch, _flow.StageInFlight);

    // Zero flagged standing listings -> no Review stop, no Retainers run -> Round ends directly.
    Finish(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 24)));
    _flow.FlowTick();

    Assert.True(_round.IsDone(RoundStage.Pinch));
    Assert.False(_round.IsDone(RoundStage.Recon));
    Assert.False(_round.IsDone(RoundStage.Triage));
    Assert.DoesNotContain("recon", _actor.Asked);
    Assert.DoesNotContain("standing leg", _board.Handed);
    Assert.DoesNotContain(_board.Handed, h => h.StartsWith("bell run", StringComparison.Ordinal));
    Assert.Contains("end round", _host.Called);
  }

  [Fact]
  public void RepriceListings_EntersReviewWhenFlaggedStandingListingsExist_AndBellRunsOnlyStandingLeg()
  {
    var initial = RoundFlowDecks.Empty(pinch: false, reconStale: 8, melt: 4, bellList: 6,
      mode: RoundMode.RepriceListings);
    StartRound(initial, RoundMode.RepriceListings);

    _flow.FlowTick();
    Assert.Equal(["pinch"], _actor.Asked);

    // Pinch finishes and finds flagged standing rows (e.g. reprice + floor-blocked ruling).
    var flaggedDeck = RoundFlowDecks.Empty(pinch: false, reconStale: 8, melt: 4, bellList: 6,
      reprice: 2, flaggedStanding: 1, needsEye: 1, mode: RoundMode.RepriceListings);
    _board.Deck = flaggedDeck;
    _board.StandingLegRuns = true;
    _board.ListSet.Add(new Scrooge.Board.RoutedItem { ItemId = 5057 });
    Finish(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 15)));

    // Flow stops at Review (Triage) rather than running Bag Scan or Desynth.
    _flow.FlowTick();
    Assert.Null(_flow.StageInFlight);
    Assert.Contains("flash", _host.Called);
    Assert.DoesNotContain("recon", _actor.Asked);
    Assert.DoesNotContain("salvage", _actor.Asked);

    // Player commits Review -> BellRun fires ONLY standing leg (never Hawk FireBellRun).
    _round.MarkDone(RoundStage.Triage);
    _flow.FlowTick();
    Assert.Equal(["standing leg"], _board.Handed);
    Assert.Equal(RoundStage.BellRun, _flow.StageInFlight);

    Finish(RunCompletion.Done(RunKind.Standing, new RunFacts(null, 2)));
    Assert.True(_round.IsDone(RoundStage.BellRun));
    Assert.Null(_flow.StageInFlight);
    Assert.Equal(2, _flow.StageTally[RoundStage.BellRun]);
    Assert.DoesNotContain(_board.Handed, h => h.StartsWith("bell run", StringComparison.Ordinal));

    _flow.FlowTick();
    Assert.Contains("end round", _host.Called);
  }

  [Fact]
  public void MultiPassTurnIn_AccumulatesStageTallyAcrossPasses()
  {
    StartRound(RoundFlowDecks.Empty(turnIn: 42));
    _round.MarkDone(RoundStage.Triage);

    _flow.FlowTick();
    Assert.Contains("turn-in 42", _board.Handed);

    // Pass 1 processes 12 before wallet halt / re-pass; Pass 2 processes 30 more.
    Finish(RunCompletion.Done(RunKind.TurnIn, new RunFacts(null, 12)));
    Finish(RunCompletion.Done(RunKind.TurnIn, new RunFacts(null, 30)));

    Assert.Equal(42, _flow.StageTally[RoundStage.TurnIn]);
    Assert.Equal("42 turned in", AccountantPlan.DoneTally(RailState.Done, RoundStage.TurnIn, _flow.StageTally[RoundStage.TurnIn]));
  }

  [Fact]
  public void StageTally_SurvivesExportAndRestoreAcrossReloads()
  {
    StartRound(RoundFlowDecks.Empty(turnIn: 42));
    Finish(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 87)));
    Finish(RunCompletion.Done(RunKind.TurnIn, new RunFacts(null, 12)));
    Finish(RunCompletion.Done(RunKind.TurnIn, new RunFacts(null, 30)));

    var state = _round.Export();
    state.StageTally = _flow.ExportTally();

    var reloadedFlow = new RoundFlow(new RoundPlan(), _hinge, _board, _actor, _game, FakeClock.AtUnix(1_800_000_000), _host);
    reloadedFlow.RestoreTally(state.StageTally);

    Assert.Equal(87, reloadedFlow.StageTally[RoundStage.Pinch]);
    Assert.Equal(42, reloadedFlow.StageTally[RoundStage.TurnIn]);
  }

  [Fact]
  public void RepriceListings_WithAutoRepricesAndZeroFlaggedStanding_HasZeroTriageCountAndSkipsReview()
  {
    var deck = RoundFlowDecks.Empty(reprice: 2, flaggedStanding: 0, needsEye: 0, mode: RoundMode.RepriceListings);

    Assert.Equal(0, deck.CountOf(RoundStage.Triage));
    Assert.False(deck.HasWork(RoundStage.Triage));
    Assert.True(deck.HasWork(RoundStage.BellRun));
  }

  [Fact]
  public void RepriceListings_ReachingTriage_CallsOpenRoundsOnce_AndFullRoundDoesNot()
  {
    var initial = RoundFlowDecks.Empty(pinch: false, mode: RoundMode.RepriceListings);
    StartRound(initial, RoundMode.RepriceListings);

    _flow.FlowTick();
    Assert.Equal(0, _host.RoundsOpened);

    _board.Deck = RoundFlowDecks.Empty(pinch: false, flaggedStanding: 1, needsEye: 1, mode: RoundMode.RepriceListings);
    Finish(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 5)));

    _flow.FlowTick();
    _flow.FlowTick(); // second tick while parked at Triage must not re-open
    Assert.Equal(1, _host.RoundsOpened);
    Assert.Equal(1, _host.Count("flash"));

    // Separate FullRound reaching Triage flashes without calling OpenRounds.
    var fullRound = new RoundPlan();
    var fullHost = new FakeRoundHost();
    var fullBoard = new FakeRoundBoard { Deck = RoundFlowDecks.Empty(pinch: false, needsEye: 2, mode: RoundMode.FullRound) };
    var fullFlow = new RoundFlow(fullRound, _hinge, fullBoard, _actor, _game, FakeClock.AtUnix(1_800_000_000), fullHost);
    fullRound.Start(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), runId: 8, mode: RoundMode.FullRound);
    fullFlow.PublishDeck(fullBoard.Deck);

    fullFlow.FlowTick();
    Assert.Equal(1, fullHost.Count("flash"));
    Assert.Equal(0, fullHost.RoundsOpened);
  }

  [Fact]
  public void StagedMelt_WhenSalvageWindowClosesIdle_HaltsDesynth_AndResumeFiresFresh()
  {
    StartRound(RoundFlowDecks.Empty(melt: 2));
    _round.MarkDone(RoundStage.Triage);
    _board.MeltVariants.Add((1601u, false));

    _flow.FlowTick();
    Assert.True(_flow.MeltStaged);
    Assert.Equal(1, _actor.Asked.Count(a => a == "salvage"));

    // Window opens -> stays staged, no halt.
    _game.Windows = _game.Windows with { SalvageItemSelector = WindowFacts.Shown };
    _flow.FlowTick();
    Assert.True(_flow.MeltStaged);
    Assert.False(_round.Halted);

    // Player closes SalvageItemSelector while actor is idle -> clears staged melt and halts Desynth.
    _host.Called.Clear();
    _game.Windows = _game.Windows with { SalvageItemSelector = default };
    _flow.FlowTick();

    Assert.False(_flow.MeltStaged);
    Assert.True(_round.Halted);
    Assert.Equal(RoundStage.Desynth, _round.HaltStage);
    Assert.Contains("the desynthesis window closed", _round.CurrentHalt!.Message);
    Assert.Contains("flash", _host.Called);
    Assert.Contains("persist", _host.Called);

    // Resuming re-fires Desynth cleanly.
    _round.Resume();
    _flow.FlowTick();
    Assert.True(_flow.MeltStaged);
    Assert.Equal(2, _actor.Asked.Count(a => a == "salvage"));
  }

  [Fact]
  public void StagedMelt_ClosingWindowWhileActorBusyOrBeforeWindowSeen_LeavesMeltStagedIntact()
  {
    StartRound(RoundFlowDecks.Empty(melt: 2));
    _round.MarkDone(RoundStage.Triage);
    _board.MeltVariants.Add((1601u, false));

    _flow.FlowTick();
    Assert.True(_flow.MeltStaged);

    // SalvageItemSelector has not opened yet -> must not clear MeltStaged prematurely.
    _flow.FlowTick();
    Assert.True(_flow.MeltStaged);
    Assert.False(_round.Halted);

    // Window opens, then actor becomes busy while window closes -> stays staged.
    _game.Windows = _game.Windows with { SalvageItemSelector = WindowFacts.Shown };
    _flow.FlowTick();
    _actor.Busy = true;
    _game.Windows = _game.Windows with { SalvageItemSelector = default };
    _flow.FlowTick();
    Assert.True(_flow.MeltStaged);
    Assert.False(_round.Halted);
  }

  [Fact]
  public void CanReLook_IsFalseWhileActorBusyOrMeltStagedOrStageInFlight_AndTrueWhenIdleHaltedOrAtReview()
  {
    StartRound(RoundFlowDecks.Empty(pinch: true, needsEye: 1));
    Assert.True(_flow.CanReLook);

    // Stage in flight (Pinch).
    _flow.FlowTick();
    Assert.Equal(RoundStage.Pinch, _flow.StageInFlight);
    Assert.False(_flow.CanReLook);

    // Actor busy even without stage in flight.
    _board.Deck = RoundFlowDecks.Empty(needsEye: 1);
    Finish(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 5)));
    Assert.Null(_flow.StageInFlight);
    _actor.Busy = true;
    Assert.False(_flow.CanReLook);

    // At Review (Triage) with idle actor.
    _actor.Busy = false;
    _flow.FlowTick();
    Assert.True(_flow.CanReLook);

    // Halted with idle actor.
    _round.Halt(FlowPlan.HaltFor(RoundStage.Recon, "test halt"));
    Assert.True(_flow.CanReLook);
    _round.Resume();

    // Melt staged.
    _board.Deck = RoundFlowDecks.Empty(melt: 1);
    _flow.PublishDeck(_board.Deck);
    _board.MeltVariants.Add((1601u, false));
    _round.MarkDone(RoundStage.Triage);
    _flow.FlowTick();
    Assert.True(_flow.MeltStaged);
    Assert.False(_flow.CanReLook);

    // ClearMeltStaged restores CanReLook.
    _flow.ClearMeltStaged();
    Assert.False(_flow.MeltStaged);
    Assert.True(_flow.CanReLook);
  }

  [Fact]
  public void Bell_WhenStandingLegIsRefusedInRepriceListings_HaltsBellRunWithReason_AndDoesNotComplete()
  {
    StartRound(RoundFlowDecks.Empty(reprice: 2, mode: RoundMode.RepriceListings), RoundMode.RepriceListings);
    _round.MarkDone(RoundStage.Pinch);
    _board.StandingLeg = StandingLegResult.Refused("no free bag slot to pull items from the market board");

    _flow.FlowTick();
    Assert.Equal(["standing leg"], _board.Handed);
    Assert.Equal(RoundStage.BellRun, _flow.StageInFlight);
    Assert.False(_round.IsDone(RoundStage.BellRun));

    RunFlow.Pump();

    Assert.True(_round.Halted);
    Assert.Equal(RoundStage.BellRun, _round.HaltStage);
    Assert.Contains("no free bag slot to pull items from the market board", _round.CurrentHalt!.Message);
    Assert.False(_round.IsDone(RoundStage.BellRun));
    Assert.Null(_flow.StageInFlight);
    Assert.Contains("flash", _host.Called);
    Assert.DoesNotContain("end round", _host.Called);
  }

  [Fact]
  public void Bell_WhenStandingLegIsRefusedInFullRound_HaltsBellRun_AndDoesNotFireBellListing()
  {
    StartRound(RoundFlowDecks.Empty(bellList: 2, reprice: 1));
    _round.MarkDone(RoundStage.Triage);
    _board.StandingLeg = StandingLegResult.Refused("not at a retainer or retainer list");
    _board.ListSet.Add(new Scrooge.Board.RoutedItem { ItemId = 5057 });

    _flow.FlowTick();
    Assert.Equal(RoundStage.BellRun, _flow.StageInFlight);
    Assert.DoesNotContain(_board.Handed, h => h.StartsWith("bell run", StringComparison.Ordinal));

    RunFlow.Pump();

    Assert.True(_round.Halted);
    Assert.Equal(RoundStage.BellRun, _round.HaltStage);
    Assert.Contains("not at a retainer or retainer list", _round.CurrentHalt!.Message);
    Assert.False(_round.IsDone(RoundStage.BellRun));
    Assert.Null(_flow.StageInFlight);
    Assert.DoesNotContain(_board.Handed, h => h.StartsWith("bell run", StringComparison.Ordinal));
  }

  [Fact]
  public void Bell_WhenStandingLegHasNothingToRunInRepriceListings_MarksBellRunDone_AndEndsRound()
  {
    StartRound(RoundFlowDecks.Empty(reprice: 2, mode: RoundMode.RepriceListings), RoundMode.RepriceListings);
    _round.MarkDone(RoundStage.Pinch);
    _board.StandingLeg = StandingLegResult.NothingToRun;

    _flow.FlowTick();

    Assert.True(_round.IsDone(RoundStage.BellRun));
    Assert.False(_round.Halted);
    Assert.Null(_flow.StageInFlight);

    _flow.FlowTick();
    Assert.Contains("end round", _host.Called);
  }

  [Fact]
  public void TryBeginReLook_RefusesWithoutArming_WhileBusyOrStageInFlightOrMeltStaged_AndArmsWhenIdle()
  {
    StartRound(RoundFlowDecks.Empty(pinch: true, needsEye: 1));

    // Stage in flight -> refuses without arming.
    _flow.FlowTick();
    Assert.False(_flow.TryBeginReLook());
    Assert.False(_round.ReLookArmed);

    // Actor busy without stage in flight -> refuses without arming.
    _board.Deck = RoundFlowDecks.Empty(needsEye: 1);
    Finish(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 3)));
    _actor.Busy = true;
    Assert.False(_flow.TryBeginReLook());
    Assert.False(_round.ReLookArmed);

    // Melt staged -> refuses without arming or clearing MeltStaged.
    _actor.Busy = false;
    _board.Deck = RoundFlowDecks.Empty(melt: 1);
    _flow.PublishDeck(_board.Deck);
    _board.MeltVariants.Add((1601u, false));
    _round.MarkDone(RoundStage.Triage);
    _flow.FlowTick();
    Assert.True(_flow.MeltStaged);
    Assert.False(_flow.TryBeginReLook());
    Assert.False(_round.ReLookArmed);
    Assert.True(_flow.MeltStaged);

    // Idle after clearing melt staged -> succeeds and arms Re-scan.
    _flow.ClearMeltStaged();
    Assert.True(_flow.TryBeginReLook());
    Assert.True(_round.ReLookArmed);
  }

  [Fact]
  public void WalletHalt_AnchorsBalanceAndCap_ResumesOnSpendOrRankUp()
  {
    var turnInDeck = RoundFlowDecks.Empty(turnIn: 2);
    StartRound(turnInDeck);
    _round.MarkDone(RoundStage.Triage);
    _host.Seals[turnInDeck.ChurnSet[0].ItemId] = 690;
    _game.Seals = new SealWallet(1, 89_000, 90_000);

    // Fire TurnIn, then halt on wallet full while a cheaper pending item still fits on paper.
    _flow.FlowTick();
    Finish(RunCompletion.Died(RunKind.TurnIn, $"stopped - {WalletHalt.Marker} (89,000/90,000), 2 items left", RunFacts.None));
    Assert.True(_round.Halted);

    // Unchanged wallet balance + cap must stay halted (no same-second bounce).
    _flow.FlowTick();
    Assert.True(_round.Halted);
    Assert.Equal(0, _host.Count("resume"));

    // Spending seals lowers balance -> auto-resumes.
    _game.Seals = new SealWallet(1, 80_000, 90_000);
    _flow.FlowTick();
    Assert.Equal(1, _host.Count("resume"));

    // Halt again at 49,500/50,000, then raise the cap via rank-up without spending seals -> auto-resumes.
    _round.Resume();
    _game.Seals = new SealWallet(1, 49_500, 50_000);
    _flow.FlowTick();
    Finish(RunCompletion.Died(RunKind.TurnIn, $"stopped - {WalletHalt.Marker} (49,500/50,000), 2 items left", RunFacts.None));
    Assert.True(_round.Halted);

    _flow.FlowTick();
    Assert.Equal(1, _host.Count("resume"));

    _game.Seals = new SealWallet(1, 49_500, 90_000);
    _flow.FlowTick();
    Assert.Equal(2, _host.Count("resume"));
  }
}
