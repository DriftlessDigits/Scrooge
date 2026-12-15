using Dalamud.Utility;
using ECommons.DalamudServices;
using Scrooge.Board;
using Scrooge.Windows;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Rounds;

/// <summary>
/// Owns the Round lifecycle state machine: cursor (<see cref="RoundPlan"/>), four-set commit
/// (<see cref="HingeCommit"/>), per-Round bag scope (<see cref="Scope"/>), persistence and
/// restore, manual presses, and completion/teardown.
///
/// <para>Sequencing lives in <see cref="RoundFlow"/> while this class serves as its
/// <see cref="IRoundHost"/>; pure decisions live in <see cref="FlowPlan"/>,
/// <see cref="RoundPlan"/>, <see cref="PortPlan"/>, <see cref="BellReach"/>, and
/// <see cref="WalletHalt"/>, and board composition stays behind <see cref="IRoundBoard"/>.</para>
/// </summary>
internal sealed partial class RoundConductor : IRoundHost
{
  private readonly IRoundBoard _board;
  private readonly BoardCache _cache;

  // Active Round cursor state machine (see RoundPlan).
  private readonly RoundPlan _round = new();

  /// <summary>Invariant B's four snapshots and the admission that reads them.</summary>
  internal HingeCommit Hinge { get; }

  internal RoundConductor(IRoundBoard board, BoardCache cache)
  {
    _board = board;
    _cache = cache;
    Hinge = new HingeCommit(() => _round.Active && _round.IsDone(RoundStage.Triage),
      () => Plugin.DesynthYieldStore, m => Svc.Log.Debug(m), m => Svc.Log.Warning(m));
    _flow = new RoundFlow(_round, Hinge, board, Plugin.Actor, Plugin.Game, Plugin.Clock, this);
    // The resume line's numbers ride the ledger's refresh clock, because the line is
    // drawn every frame a held round is on screen and neither number may cost a query
    // when it is.
    _cache.ListingsRefreshed += RefreshResumeFacts;
  }

  /// <summary>
  /// The cursor itself, for the surfaces that summarize it - what stage is offered, what
  /// is done, what halted, and whether there is a Round at all. Read-only in practice:
  /// every transition in the plugin comes through a method on this class, because a
  /// transition that skipped one would skip the persist that makes it survive a reload.
  /// </summary>
  internal RoundPlan Plan => _round;

  /// <summary>Round sequencing engine handling stage firing, completion, and auto-advance. See <see cref="RoundFlow"/>.</summary>
  private readonly RoundFlow _flow;

  /// <summary>The last deck state computed. See <see cref="RoundFlow.Deck"/>.</summary>
  internal DeckState? Deck => _flow.Deck;

  /// <summary>The frame's one answer, published by whoever derived it. See <see cref="RoundFlow.PublishDeck"/>.</summary>
  internal void PublishDeck(DeckState deck) => _flow.PublishDeck(deck);

  /// <summary>The melt is staged and its press is the player's. See <see cref="RoundFlow.MeltStaged"/>.</summary>
  internal bool MeltStaged => _flow.MeltStaged;

  /// <summary>The stage whose run has fired and whose completion has not landed, or null.</summary>
  internal RoundStage? StageInFlight => _flow.StageInFlight;

  /// <summary>Whether Re-Look may rewind the Round right now (idle actor, no stage in flight, no staged melt).</summary>
  internal bool CanReLook() => _flow.CanReLook && !AnyRunBusy();

  /// <summary>What each step completed, for the rail. See <see cref="RoundFlow.StageTally"/>.</summary>
  internal IReadOnlyDictionary<RoundStage, int> StageTally => _flow.StageTally;

  /// <summary>Per-Round bag exclusion scope checked on the Hawk Wares front door.</summary>
  internal RoundScope Scope { get; } = new();


  /// <summary>
  /// A round ended (ran dry, not cancelled) and its banner has not been dismissed.
  /// The banner reads live tallies at draw time; this only says one is owed.
  /// Cleared by the banner's done button and by the next launch.
  /// </summary>
  private bool _roundEnded;

  internal bool RoundEnded => _roundEnded;


  /// <summary>
  /// How long Teleport has been refusing. Observed every time the port decision is
  /// asked (the deck's draw and the run log's rail), which is per-frame while the
  /// turn-in is the live question and not at all otherwise - so a long gap between
  /// asks reads as "settled" on the first ask back, which is the honest answer: the
  /// player was not being shown anything to wait through in the meantime.
  /// </summary>
  private readonly TransientGrace _castGrace = new(GracePlan.AutoFireGraceMs);

  // ==========================================================================
  // What the executors read
  // ==========================================================================

  /// <summary>
  /// A human-pressed round is underway and flowing. Read by the executors that need
  /// to know whether a refusal is a LOUD answer to a button the player is looking at
  /// or a death that will halt an errand - the bell run's grace window is the first
  /// (see <see cref="SpineGrace"/>), and it is the only reason this is exposed at all.
  /// </summary>
  internal bool RoundActive => _round.Active && !_round.Halted;

  /// <summary>
  /// A Round exists but is HOLDING - halted over a corpse, paused on purpose, or
  /// restored fail-closed after a reload. Distinct from <see cref="RoundActive"/>
  /// because the executors' grace windows care whether the round is FLOWING, and the
  /// window routing cares whether one EXISTS. Two questions, two properties; folding
  /// them would give one of the two callers the wrong answer.
  /// </summary>
  internal bool RoundHeld => _round.Active && _round.Halted;

  /// <summary>
  /// There is a Round to be in - flowing or held. The screen keying's one operand
  /// (see <see cref="AccountantPlan.ScreenFor"/>): a banked round that drew the launch
  /// preview would offer a second errand over the top of the one it is holding, and
  /// would put the Resume line on a screen the player is not looking at.
  /// </summary>
  internal bool RoundLive => _round.Active;

  /// <summary>
  /// Database <c>round_runs.id</c> of the active Round, or 0 outside one (manual recon runs still
  /// cache answers unclaimed by any Round). Legacy cache rows carrying unix-timestamp run IDs
  /// never match sequential run IDs and age out naturally.
  /// </summary>
  internal long RoundRunId => _round.RunId;

  // ==========================================================================
  // The sensors
  // ==========================================================================

  /// <summary>
  /// Whether the player is standing where a stage happens - the ONE definition,
  /// <see cref="RoundLocation.Satisfied"/>, over the live Viewer. The deck's fire
  /// gate, the deck's cursor and the run log's rail ask it here.
  /// </summary>
  internal static bool LocationSatisfied(RoundStage s) => RoundLocation.Satisfied(Plugin.Game, s);

  /// <summary>
  /// Is ANY executor working right now? The flow's one concession to the world:
  /// a stage whose predecessor is still in flight has not had a predecessor
  /// complete. One definition, read by the deck's draw and by the flow tick.
  /// </summary>
  internal static bool AnyRunBusy() => Plugin.Actor.Busy;

  /// <summary>
  /// A stage's measured per-item pace, or 0 when it has never run. Never a
  /// borrowed number - an unmeasured stage says "no timing yet".
  /// </summary>
  internal static float RateFor(RoundStage stage)
    => Plugin.Configuration.AvgMsPerItemByStage.GetValueOrDefault(stage.ToString());

  /// <summary>
  /// Remaining ETA in milliseconds for the live run in flight via <see cref="RunLifecycle.Eta"/>
  /// (covering both GC turn-in and standard runs), or null when idle or uncalibrated so the
  /// rail falls back to banked estimates.
  /// </summary>
  internal static long? LiveRunEtaMs()
  {
    var run = Plugin.GcTurnIn.IsRunning ? Plugin.GcTurnIn.Run
      : Plugin.CurrentRun is { IsComplete: false } live ? live.Lifecycle
      : null;
    return run?.Eta(Plugin.Clock.UtcDateTime()) is TimeSpan eta ? (long)eta.TotalMilliseconds : null;
  }

  /// <summary>
  /// True anywhere Hawk can start from: the bell roster or a sell view
  /// (<see cref="RoundLocation.AtRetainerBell"/>, over the live Viewer).
  /// </summary>
  internal static bool AtRetainerBell() => RoundLocation.AtRetainerBell(Plugin.Game);

  /// <summary>
  /// Stage currently active for all display surfaces. While a stage is in flight (or Desynth is
  /// staged), that stage takes precedence over <paramref name="offer"/> because live execution
  /// drains work counts mid-run; halts override this at the caller.
  /// </summary>
  internal RoundStage? CurrentDisplayStage(RoundOffer? offer)
    => _flow.StageInFlight ?? (_flow.MeltStaged ? RoundStage.Desynth : offer?.Stage);

  /// <summary>
  /// The round as the RUN LOG shows it: the stage rail, the halt (if any), and
  /// which stage is being offered. Null when no round is underway - the run log
  /// then draws an ordinary single-run log, exactly as it always did.
  ///
  /// <para>Reads the published deck state rather than recomputing: the deck and
  /// the rail are two views of one errand, and deriving it twice is how they
  /// would come to disagree. A round restored from config before any deck draw
  /// has no deck state yet and simply shows no rail until the first refresh.</para>
  /// </summary>
  internal (List<RailRow> Rows, RoundHalt? Halt, RoundStage? Current)? RoundRail()
  {
    if (!_round.Active || _flow.Deck is not DeckState deck) return null;

    // Derive the offer and display stage once so the stepper rail and action bar cannot disagree.
    var offer = _round.Offer(deck.HasWork, LocationSatisfied);
    var current = CurrentDisplayStage(offer);
    // Supply live run ETA and pinch ask count from the active deck so pure StageRail stays stateless.
    var rows = StageRail.Build(deck.CountOf, deck.HasWork, _round.IsDone,
      current, _round.HaltStage, RateFor, LiveRunEtaMs(), deck.PinchAsks,
      mode: _round.Mode, doneCountOf: s => _flow.StageTally.GetValueOrDefault(s));
    return (rows, _round.CurrentHalt, current);
  }

  // ==========================================================================
  // Turn-in travel decision shared by the wizard walk card and run-log rail
  // ==========================================================================

  /// <summary>
  /// Single source of truth for the GC turn-in travel offer shared by the wizard and stage rail.
  /// Gathers Round state, location/occupancy sensors, and Teleport castability into <see cref="PortPlan"/>.
  /// </summary>
  internal PortDecision TurnInPort()
  {
    if (!_round.Active || _round.Halted || _flow.Deck is not DeckState deck)
      return PortDecision.Nothing;

    // A run in flight owns the screen; nothing offers travel mid-run.
    if (Plugin.PinchHost.PinchBusy || Plugin.PinchHost.HawkRunning
        || Plugin.StandingOrchestrator.IsRunning || Plugin.DesynthOrchestrator.IsRunning
        || Plugin.GcTurnIn.IsRunning)
      return PortDecision.Nothing;

    if (_round.IsDone(RoundStage.TurnIn)) return PortDecision.Nothing;

    // "Behind us", not "done" - an empty bell is skipped silently and never
    // marked, and a night with no bell work still ends at the counter.
    var bellBehind = _round.IsDone(RoundStage.BellRun) || !deck.HasWork(RoundStage.BellRun);

    var dest = PortOrchestrator.Destination();
    var castable = PortOrchestrator.Castable(out var blocked);

    // Transient grace window filters brief Teleport castability drops right after retainer UI closes.
    var settled = _castGrace.Observe(castable, Plugin.Clock.NowMs) == GraceVerdict.Expired;

    return PortPlan.Decide(
      bellBehind,
      deck.CountOf(RoundStage.TurnIn),
      LocationSatisfied(RoundStage.TurnIn),
      dest?.Name,
      // Same-city check treats adjacent zones (e.g. Upper Decks) as walkable instead of offering Teleport.
      dest is { } d && PortOrchestrator.InSameCity(d.TerritoryId),
      castable,
      blocked,
      settled,
      // Closeable retainer-session occupancy clears on click rather than failing castability grace.
      OccupancyTransition.KnownOccupier(out _));
  }

  // ==========================================================================
  // Round flow forwarding
  // ==========================================================================

  /// <summary>
  /// A run ended - complete or dead. The persisted Round is restored first (a run can
  /// finish before the Ledger was ever opened, and a halt written against a round that
  /// was never restored would be a halt on an empty cursor); the rest is
  /// <see cref="RoundFlow.OnRunCompleted"/>. The completion hub's one Round subscriber.
  /// </summary>
  internal void OnRunCompleted(RunCompletion completion)
  {
    EnsureRoundRestored();
    _flow.OnRunCompleted(completion);
  }

  /// <summary>Once per framework tick: does the round have a stage to fire? See <see cref="RoundFlow.FlowTick"/>.</summary>
  internal void FlowTick() => _flow.FlowTick();

  /// <summary>Fires one round stage - the human's press and the flow's auto-fire both arrive here. See <see cref="RoundFlow.FireRoundStage"/>.</summary>
  internal void FireRoundStage(RoundStage stage, DeckState deck) => _flow.FireRoundStage(stage, deck);

  // ==========================================================================
  // The flow's host (IRoundHost, explicit so this class's own surface is unchanged)
  // ==========================================================================

  void IRoundHost.PersistRound() => PersistRound();
  void IRoundHost.RefreshAll() => _cache.RefreshAll();
  void IRoundHost.RefreshBags() => _cache.Refresh();
  void IRoundHost.RefreshListings() => _cache.RefreshListings();
  void IRoundHost.StampLookDone() => StampLookDone();
  void IRoundHost.AddRoundNote(RoundStage stage, string note) => Plugin.RunLog.AddRoundNote(stage, note);
  void IRoundHost.NoteInRun(string line) => Plugin.CurrentRun?.AddRunEntry(RunEvent.Summary, line);
  void IRoundHost.Flash() => Util.FlashWindow();
  void IRoundHost.OpenRounds() => Plugin.OpenRoundDoor();
  void IRoundHost.EndRound() => EndRound();
  void IRoundHost.ResumeRound() => ResumeRound();
  void IRoundHost.Say(string line) => Svc.Chat.Print(line);
  void IRoundHost.SayError(string line) => Svc.Chat.PrintError(line);
  void IRoundHost.LogDebug(string message) => Svc.Log.Debug(message);
  void IRoundHost.LogError(Exception ex, string message) => Svc.Log.Error(ex, message);
  string IRoundHost.BellName => GameSafe.BellName;
  int? IRoundHost.SealValue(uint itemId) => GcSeals.For(itemId);

  // ==========================================================================
  // The presses
  // ==========================================================================

  /// <summary>
  /// Commits the player's Review decisions by taking all four snapshots before marking
  /// <see cref="RoundStage.Triage"/> done. Nothing else marks Review done, keeping action stages
  /// gated behind explicit confirmation; snapshots are taken before the mark so admission never
  /// evaluates against a missing snapshot.
  /// </summary>
  internal void CommitHinge()
  {
    var (listSet, vendSet) = _board.RoutedBellSets();
    Hinge.CommitTheHinge(
      _board.BellGateJoiners(),
      listSet.Concat(vendSet),
      _board.MeltPileRows(),
      _board.ChurnBellSet());
    // The hinge marks done HERE and only here. Everything downstream - the flow's
    // next tick, the walk narration, the halt machinery - is unchanged, because a
    // marked stage is a marked stage however it got marked.
    _round.MarkDone(RoundStage.Triage);
    PersistRound();
  }

  /// <summary>
  /// PAUSE HERE - the wizard's own verb, and structurally the same act as the
  /// fail-closed restore (<see cref="RoundPlan.HoldForRestore"/>): the Round holds on
  /// the step it is standing on and the ONE resume door is the way out.
  ///
  /// <para>It is a <see cref="RoundPlan.Halt"/> rather than a new state, and that is
  /// the point - a paused round is a round the flow refuses to advance, which is
  /// exactly what a halt already means. A second spelling of "do not fire" would be a
  /// second thing every fire path has to remember to ask.</para>
  ///
  /// <para>Halt un-marks its own stage; the step being paused is the CURSOR's stage,
  /// which by definition is not done, so nothing is lost. A run in flight blocks the
  /// press: pausing over a live executor would freeze the round while its stage kept
  /// working, and the halt would then be holding a gap that was never a gap.</para>
  /// </summary>
  internal void PauseRound()
  {
    if (AnyRunBusy() || !_round.Active || _round.Halted) return;
    if (_flow.Deck is not DeckState deck) return;
    if (_round.Offer(deck.HasWork, LocationSatisfied) is not { } offer) return;

    _round.Halt(new RoundHalt(offer.Stage,
      "Paused here - you held this Round on purpose. Everything it has banked is on "
      + "disk; press Resume when you're ready to pick it back up."));
    PersistRound();
  }

  /// <summary>
  /// Clears the round's halt and re-offers the halted stage. THE ONE DOOR - the deck's
  /// Resume button, the run log's Resume button and the wallet's self-clear all arrive
  /// here, so "resume" means exactly one thing and persists exactly once.
  /// </summary>
  internal void ResumeRound()
  {
    _round.Resume();
    PersistRound();
  }

#if DEBUG
  /// <summary>
  /// Debug-only replay helper that restores a Round saved at launch time and clears the
  /// restore-only halt without going through the recorded player Resume choice. Rounds initiated
  /// from a restore remain halted so their recorded Resume replays as a player choice.
  /// </summary>
  internal void ReplayStandAtPress()
  {
    EnsureRoundRestored();
    if (_round.Halted)
    {
      _round.Resume();
      PersistRound();
    }
  }
#endif

  /// <summary>
  /// Rewinds the Round to re-read every listable market board regardless of
  /// <see cref="ReconFreshness"/>, returning past <see cref="RoundStage.Triage"/> if Review had
  /// already committed.
  ///
  /// <para>Un-marks Recon and Triage, clears the Look timestamp, discards the four commit
  /// snapshots to fail-closed null, and resumes the cursor so normal flow re-runs Recon and
  /// presents updated counts at Review before the next Continue.</para>
  /// </summary>
  internal void ReLook()
  {
    if (AnyRunBusy() || !_flow.TryBeginReLook()) return;

    // Clear both the latch and banked Look timestamp so Review shows no Look time until fresh Recon finishes.
    ClearLookDone();
    _round.Unmark(RoundStage.Recon);
    // Un-mark rather than halt so the cursor immediately offers Recon and stops again at Review.
    _round.Unmark(RoundStage.Triage);
    // Discard snapshots to null so a reload before the next Continue fails closed.
    Hinge.DiscardTheCommit();
    _round.Resume();
    // Recompute the deck immediately because the Re-Look latch widens Recon's work count.
    try { _flow.PublishDeck(_board.ComputeDeck()); }
    catch (Exception ex) { Svc.Log.Error(ex, "[Round] Deck recompute after Re-Look failed"); }
    PersistRound();
  }


  // ==========================================================================
  // The Look checkpoint
  // ==========================================================================

  /// <summary>
  /// Consumes and persists the Re-Look latch once <see cref="ReconRunOrchestrator"/> clears all
  /// entry refusals and begins scanning, so entry failures never burn the latch while a mid-scan
  /// reload will not re-arm a full bypass.
  /// </summary>
  internal void ConsumeReLookLatch()
  {
    if (!_round.ReLookArmed) return;
    _round.ConsumeReLook();
    PersistRound();
  }

  // ==========================================================================
  // Beginning and end
  // ==========================================================================

  /// <summary>
  /// Starts a Round in <paramref name="mode"/> (<see cref="RoundMode.FullRound"/> or
  /// <see cref="RoundMode.RepriceListings"/>), preserving per-Round bag skips set in
  /// <see cref="Scope"/> ahead of launch (cleared via <see cref="TeardownRound"/> on
  /// <see cref="EndRound"/> or <see cref="CancelRound"/>).
  /// </summary>
  internal void StartRound(RoundMode mode = RoundMode.FullRound)
  {
    if (AnyRunBusy())
    {
      Svc.Chat.PrintError(
        "[Scrooge] A run is still working - let it finish or cancel it, then start the Round.");
      return;
    }

    var startedAt = Plugin.Clock.UtcNow;
    _round.Start(startedAt, BeginBankedRun(startedAt), mode);
    _roundEnded = false; // the new errand owns the surface; the old banner is history
    RetiredStaleRound = false; // the retirement notice is answered by the fresh errand
    ResetRoundResidue();
    _flow.ClearTally();
    Plugin.RunLog.HoldForRound(Plugin.Configuration.EnableLedger ? _round.RunId : 0);
    PersistRound();
    Plugin.Recorder.Begin(_round.RunId, Recording.RoundStartedBy.Press, _round.Mode);
    if (Plugin.Configuration.EnableLedger)
      Plugin.RunLog.IsOpen = true;
  }

  /// <summary>
  /// Clears per-Round residue shared by Round start and Round teardown.
  /// <see cref="RoundFlow.StageTally"/> clears only at start (so completed Reports stay readable),
  /// and <see cref="Scope"/> clears only at teardown (so pre-launch skips apply to the started Round).
  /// </summary>
  private void ResetRoundResidue()
  {
    // Clear flow latches (bell chain, staged melt, in-flight stage, flash latch, wallet anti-spin).
    _flow.ResetForRound();
    _lookDoneStamped = false;
    // Clear previous Look summary values so a new Round never displays an earlier checkpoint.
    _lookDoneAt = null;
    _cachedDecisionsThisRun = 0;
    // The walk, standing actions, and any prior Review bag overrides die with the Round.
    _board.RoundTornDown();
    _cache.ClearPlayerOverrides();
    // Clear commit snapshots and melt yield tracking so they never carry into the next Round.
    Hinge.ClearForRound();
  }

  /// <summary>
  /// Aborts only the active Round's own in-flight stage (and staged melt) via executor teardown
  /// so completions land against an inactive cursor without halting; manual runs outside the Round
  /// are left running.
  /// </summary>
  private void AbortRoundRuns(string reason)
    => _flow.AbortIfRequested(reason);

  /// <summary>
  /// Cancels the active Round on an explicit abandon/cancel press, aborting any in-flight
  /// stage with <c>"the round was abandoned"</c> before tearing down round state.
  /// </summary>
  internal void CancelRound() => TeardownRound("the round was abandoned");

  /// <summary>
  /// Tears down the Round (normal finish, report dismissal, or cancel). Aborts in-flight
  /// runs only when <paramref name="abortReason"/> is non-null so completed Rounds never
  /// stamp <c>"the round was abandoned"</c>.
  /// </summary>
  private void TeardownRound(string? abortReason)
  {
    // Abort Round-owned runs before ResetRoundResidue clears the in-flight and staged latches.
    if (abortReason is not null)
      AbortRoundRuns(abortReason);
    // Stamp round_runs end time before _round.Cancel() clears RunId.
    EndBankedRun(_round.RunId);
    BankLastRoundTally();
    _round.Cancel();
    ResetRoundResidue();
    Scope.Clear();
    Plugin.RunLog.ReleaseRoundHold();
    PersistRound();
    // Finalize recording after releasing RunLog hold so exports reflect the completed Round.
    Plugin.Recorder.End();
  }

  /// <summary>
  /// The errand finished on its own: tears down the Round without aborting any run,
  /// persisting Active=false and setting the ended banner flag.
  /// </summary>
  private void EndRound()
  {
    TeardownRound(null);
    _roundEnded = true;
    // The errand ran dry on its own - the one completion the whole round was for.
    // Flash here, not in CancelRound: a player pressing Cancel is at the keyboard.
    Util.FlashWindow();
  }

  /// <summary>
  /// The report's one exit. Ended rounds are already inactive - the button only
  /// dismisses the report. (Active is still reachable here for one frame between the
  /// last mark and the flow's errand-over tick; tearing down without abort keeps that frame honest.)
  /// </summary>
  internal void DismissReport()
  {
    _roundEnded = false;
    if (_round.Active)
      TeardownRound(null);
  }
}
