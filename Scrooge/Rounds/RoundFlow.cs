using Scrooge.Board;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Rounds;

/// <summary>
/// Pure-testable Round sequencing state machine: fires stages, processes run completions, and
/// advances the cursor. Evaluates player location via <see cref="RoundLocation"/> over the
/// injected <see cref="IGame"/> viewer and delegates external side effects to <see cref="IRoundHost"/>.
///
/// <para>Shares <see cref="RoundPlan"/> and <see cref="HingeCommit"/> by reference with
/// <see cref="RoundConductor"/> so flow completions and player presses act on the same state.</para>
/// </summary>
internal sealed class RoundFlow
{
  private readonly RoundPlan _round;
  private readonly HingeCommit _hinge;
  private readonly IRoundBoard _board;
  private readonly IActor _actor;
  private readonly IGame _game;
  private readonly IClock _clock;
  private readonly IRoundHost _host;

  internal RoundFlow(RoundPlan round, HingeCommit hinge, IRoundBoard board,
    IActor actor, IGame game, IClock clock, IRoundHost host)
  {
    _round = round;
    _hinge = hinge;
    _board = board;
    _actor = actor;
    _game = game;
    _clock = clock;
    _host = host;
  }

  /// <summary>
  /// The last deck state computed - what there is to do, as of the most recent
  /// deck draw or run completion. The run log's stage rail reads this rather than
  /// recomputing, so the two surfaces cannot disagree about one errand.
  /// </summary>
  private DeckState? _deck;

  internal DeckState? Deck => _deck;

  /// <summary>The frame's one answer, published by whoever derived it. See <see cref="IRoundBoard.ComputeDeck"/>.</summary>
  internal void PublishDeck(DeckState deck) => _deck = deck;

  /// <summary>Whether the player stands where <paramref name="stage"/> happens, asked of the flow's own Viewer (<see cref="RoundLocation.Satisfied"/>).</summary>
  private bool StandsAt(RoundStage stage) => RoundLocation.Satisfied(_game, stage);

  /// <summary>
  /// Queued second leg (listing run) of <see cref="RoundStage.BellRun"/> waiting for the
  /// standing-listing leg to complete. Held in memory and cleared on leg failure or interruption;
  /// a reload leaves BellRun unmarked so the player can re-run it cleanly. Returns true when the
  /// listing leg dispatches a run, or false when nothing needs listing.
  /// </summary>
  private Func<bool>? _bellNext;

  /// <summary>
  /// Stage whose run has dispatched and whose completion has not yet landed. Stages mark done
  /// on completion rather than on dispatch; while non-null, <see cref="FlowTick"/> holds off
  /// so a stage cannot re-fire in the gap between queue drain and completion pump. Cleared on
  /// completion, halt, or cancellation (not persisted so a reload re-offers the interrupted stage).
  /// </summary>
  private RoundStage? _stageInFlight;

  /// <summary>
  /// One-shot taskbar flash guard for arriving at <see cref="RoundStage.Triage"/>, cleared when
  /// the offer moves off Review or when the Round resets.
  /// </summary>
  private bool _hingeFlashed;

  /// <summary>
  /// Holds the Round at <see cref="RoundStage.Desynth"/> after opening the salvage window until
  /// the player manually presses Run Desynth and the melt completes (or halts if the salvage
  /// selector closes mid-Round while idle). Never marks done at window open and not persisted.
  /// </summary>
  private bool _meltStaged;

  /// <summary>
  /// Latches once <c>SalvageItemSelector</c> is observed open after staging so closing the
  /// selector while idle auto-clears the melt latch and halts Desynth cleanly.
  /// </summary>
  private bool _meltWindowSeen;

  internal bool MeltStaged => _meltStaged;

  /// <summary>Whether Re-Look may rewind the Round right now (idle actor, no stage in flight, no staged melt).</summary>
  internal bool CanReLook => !_actor.Busy && !_meltStaged && _stageInFlight == null;

  /// <summary>Clears any staged melt latch and its window-seen guard together.</summary>
  internal void ClearMeltStaged()
  {
    _meltStaged = false;
    _meltWindowSeen = false;
  }

  /// <summary>Attempts to clear staged melt state and arm Re-Look if no run or stage blocks it.</summary>
  internal bool TryBeginReLook()
  {
    if (!CanReLook) return false;
    ClearMeltStaged();
    _round.ArmReLook();
    return true;
  }

  private void HaltStage(RoundStage stage, string? reason)
  {
    _round.Halt(FlowPlan.HaltFor(stage, reason));
    _host.Flash();
    _bellNext = null;
    ClearMeltStaged();
    _stageInFlight = null;
    _host.PersistRound();
  }

  /// <summary>
  /// Completed item counts per stage accumulated during this Round so the stepper
  /// keeps frozen tallies and cumulative multi-pass totals across reloads.
  /// </summary>
  private readonly Dictionary<RoundStage, int> _stageTally = [];

  internal IReadOnlyDictionary<RoundStage, int> StageTally => _stageTally;

  /// <summary>Exports a shallow copy of completed stage tallies for Round persistence.</summary>
  internal Dictionary<RoundStage, int> ExportTally() => new(_stageTally);

  /// <summary>Restores persisted stage tallies after a plugin reload while a Round was active.</summary>
  internal void RestoreTally(Dictionary<RoundStage, int>? saved)
  {
    _stageTally.Clear();
    if (saved is null) return;
    foreach (var (stage, count) in saved)
    {
      if (count > 0)
        _stageTally[stage] = count;
    }
  }

  /// <summary>
  /// The wallet balance and cap anchored at the last seal-wallet halt or auto-resume - the
  /// anti-spin operand (see <see cref="WalletHalt.ShouldReoffer"/>). Cleared with the round.
  /// </summary>
  private (uint Current, uint Max)? _lastWalletAnchor;

  /// <summary>The last reach for the bell, on the monotonic clock. 0 = never this session.</summary>
  private long _lastBellReachMs;
  private long _lastBellDistanceLogMs;

  /// <summary>The stage whose run has fired and whose completion has not landed, or null. See <see cref="_stageInFlight"/>.</summary>
  internal RoundStage? StageInFlight => _stageInFlight;

  /// <summary>
  /// The flow's share of what one Round leaves behind (see
  /// <see cref="RoundConductor"/>'s round residue): the bell's held leg, the staged melt,
  /// the in-flight latch, the hinge's flash latch and the wallet's anti-spin reading. The
  /// tallies are not here - they clear at a Round's start only (<see cref="ClearTally"/>).
  /// </summary>
  internal void ResetForRound()
  {
    _bellNext = null;
    ClearMeltStaged();
    _stageInFlight = null;
    _hingeFlashed = false;
    _lastWalletAnchor = null;
  }

  /// <summary>
  /// Aborts the Round's in-flight stage and staged melt through the Actor when teardown
  /// carries an <paramref name="abortReason"/>; a normal finish or report dismissal passes
  /// null and emits no <c>StopStage</c> act.
  /// </summary>
  internal void AbortIfRequested(string? abortReason)
  {
    if (abortReason is not null)
      _actor.StopStage(_stageInFlight, _meltStaged, abortReason);
  }

  /// <summary>Forgets the last Round's per-step tallies - called at a Round's start, never its end.</summary>
  internal void ClearTally() => _stageTally.Clear();

  // ==========================================================================
  // Run completion handler
  // ==========================================================================

  /// <summary>
  /// Framework-tick completion handler for every executor run (never invoked mid-ImGui draw):
  /// records completed stage tallies, notes melt run IDs for Bell admission, refreshes board caches
  /// and deck counts, stamps Look completion when eligible, halts on Round-owned failures, chains
  /// the bell's listing leg, marks finished stages done, and flashes on standalone completions.
  /// </summary>
  internal void OnRunCompleted(RunCompletion completion)
  {
    // Read outcome counts strictly from completion.Facts because executors clear Plugin.CurrentRun before the pump runs.

    // Record stage tally from completed run facts before RefreshAll drains the pending piles.
    if (completion.Outcome == RunOutcome.Complete
        && FlowPlan.StageOf(completion.Kind) is RoundStage finished
        && completion.Facts.ItemsProcessed > 0)
      // BellRun (Standing + Bell) and TurnIn accumulate across multi-pass runs; other stages overwrite so re-scans do not double-count.
      _stageTally[finished] = finished is RoundStage.BellRun or RoundStage.TurnIn
        ? _stageTally.GetValueOrDefault(finished) + completion.Facts.ItemsProcessed
        : completion.Facts.ItemsProcessed;

    // Admit yields from this Round's melt runs even on abort, since partial melts already produced bag items.
    if (_round.Active
        && completion.Kind == RunKind.Melt
        && completion.Facts.DesynthRunId is long meltRunId
        && _hinge.NoteMeltRun(meltRunId))
      _host.PersistRound();

    // The re-read. Each source is independently guarded inside its own method,
    // and a throw here must not cost us the halt below.
    try
    {
      _host.RefreshAll();
      // Recompute the deck off the fresh data, so the run log's rail is current
      // even when the Ledger is shut and the wizard never drew this session.
      _deck = _board.ComputeDeck();
    }
    catch (Exception ex)
    {
      _host.LogError(ex, "[Flow] Ledger re-read failed after a run completion");
    }

    // Stamp Look completion only after a Look-half run completes and caches refresh (aborted or skipped runs never stamp).
    if (FlowPlan.MayStampLook(completion))
      _host.StampLookDone();

    // Only halt when the failed run belongs to the Round's active stage (_stageInFlight or staged Desynth), ignoring stray manual runs.
    if (FlowPlan.Reaction(completion, _round.Active, _round.Halted,
          s => s == _stageInFlight || (s == RoundStage.Desynth && _meltStaged))
        == FlowReaction.Halt)
    {
      var dead = FlowPlan.StageOf(completion.Kind)!.Value;
      // Anchor the wallet balance and cap at halt time so TryClearWalletHalt waits for seals
      // or cap to move before auto-resuming, preventing immediate bounces when a pending item
      // not on the delivery list is cheaper than displayed rows.
      if (WalletHalt.IsWalletHalt(dead, completion.Reason) && _game.CompanySeals() is { } haltedSeals)
        _lastWalletAnchor = (haltedSeals.Current, haltedSeals.Max);
      HaltStage(dead, completion.Reason);
      return;
    }

    // Staged melt completed: clear the staging latch and mark Desynth done.
    if (completion.Kind == RunKind.Melt
        && completion.Outcome == RunOutcome.Complete
        && _meltStaged)
    {
      ClearMeltStaged();
      _round.MarkDone(RoundStage.Desynth);
      _host.PersistRound();
      return;
    }

    // Standing-listing leg completed: dispatch the queued listing leg over the freshly refreshed board.
    if (completion.Kind == RunKind.Standing
        && completion.Outcome == RunOutcome.Complete
        && _bellNext is { } next)
    {
      _bellNext = null;
      try
      {
        // False means nothing remained to list after reprices/pulls, so mark BellRun done immediately.
        if (!next() && _stageInFlight == RoundStage.BellRun)
        {
          _stageInFlight = null;
          _round.MarkDone(RoundStage.BellRun);
          _host.PersistRound();
        }
      }
      catch (Exception ex)
      {
        _host.LogError(ex, "[Flow] The bell's listing leg threw");
        RunFlow.Report(RunCompletion.Died(RunKind.Bell, "the listing leg couldn't start", RunFacts.None));
      }
      if (_round.Active && _stageInFlight == RoundStage.BellRun)
        _host.PersistRound();
      return;
    }

    // Clear any held second leg and BellRun in-flight latch if an unrelated completion interrupts the chain.
    if (_bellNext != null && completion.Kind != RunKind.Coffer)
    {
      _bellNext = null;
      if (_stageInFlight == RoundStage.BellRun) _stageInFlight = null;
    }

    // Mark completed Round-owned stages done (excluding Standing, whose completion is governed by the bell chain) and record omission notes.
    if (FlowPlan.MarksStageDone(completion, _stageInFlight))
    {
      var done = FlowPlan.StageOf(completion.Kind)!.Value;
      _stageInFlight = null;
      _round.MarkDone(done);
      if (completion.Reason is { } note)
        _host.AddRoundNote(done, note);
      _host.PersistRound();
    }

    // Flash the taskbar only for runs completed outside an active Round (except Coffer handoffs).
    if (!_round.Active && completion.Kind != RunKind.Coffer)
      _host.Flash();
  }

  // ==========================================================================
  // The flow
  // ==========================================================================

  /// <summary>
  /// Polled once per framework tick outside ImGui draw to advance an active Round: clears
  /// recoverable seal-wallet halts, enforces the staged-Desynth window-close halt guard, ends
  /// finished Rounds, fires ready stages via <see cref="FlowPlan.Advance"/>, and reaches for
  /// nearby bells.
  /// </summary>
  internal void FlowTick()
  {
    if (!_round.Active) return;
    if (_round.Halted)
    {
      // Recoverable wallet halts auto-resume once seals are spent below capacity.
      TryClearWalletHalt();
      return;
    }
    if (_bellNext != null) return; // a stage's own chain is mid-flight - it owns the wheel
    if (_meltStaged)
    {
      // Wait for SalvageItemSelector to open; once seen open, closing it while idle auto-clears the latch and halts Desynth.
      if (_game.Windows.SalvageItemSelector.Open)
      {
        _meltWindowSeen = true;
        return;
      }
      if (_meltWindowSeen && !_actor.Busy)
      {
        HaltStage(RoundStage.Desynth, "the desynthesis window closed");
        return;
      }
      return; // wait for SalvageItemSelector to open or the actor to finish opening it
    }
    // Hold flow while a dispatched stage awaits its completion event.
    if (_stageInFlight != null) return;
    if (_deck is not DeckState deck) return; // nothing has computed the world yet

    var offer = _round.Offer(deck.HasWork, StandsAt);

    // Nothing left to offer, nothing in flight: the errand is OVER, and it says so
    // in its own persisted state right now - never "when the banner gets clicked".
    // This is the line that makes a zombie round unwritable (see FlowPlan.ErrandOver).
    if (FlowPlan.ErrandOver(_round.Active, _round.Halted, _actor.Busy, offer is not null))
    {
      _host.EndRound();
      return;
    }

    if (FlowPlan.Advance(_round.Active, _round.Halted, _actor.Busy,
          offer?.Stage, offer is { } o && StandsAt(o.Stage)) != FlowAdvance.Fire)
    {
      // If waiting at an unopened bell stage, attempt to interact with a nearby summoning bell.
      TryReachForBell(offer?.Stage);
      return;
    }

    var stage = offer!.Value.Stage;

    // Triage waits for the player to press Continue; never auto-fire it from the tick.
    if (stage == RoundStage.Triage)
    {
      // Flash once on true arrival at Review (non-opportunistic offer), avoiding false arrivals during bell close transitions.
      if (!offer.Value.Opportunistic && !_hingeFlashed)
      {
        _hingeFlashed = true;
        _host.Flash();
        if (_round.Mode == RoundMode.RepriceListings)
          _host.OpenRounds();
      }
      return;
    }
    _hingeFlashed = false;

    // In FullRound, let FitCheck's confirm dialog pause an over-time pinch unless the
    // player explicitly confirms; RepriceListings was launched expressly for listings.
    if (stage == RoundStage.Pinch && _round.Mode != RoundMode.RepriceListings && deck.Fit.RequiresConfirm)
      return;

    FireRoundStage(stage, deck);
  }

  /// <summary>
  /// Single dispatch entry point shared by manual Fire presses and <see cref="FlowTick"/>
  /// auto-advance. Sets <see cref="_stageInFlight"/> (or <see cref="_meltStaged"/> for Desynth)
  /// so stages mark done on completion rather than fire, except zero-work stages that settle
  /// synchronously without dispatching a run.
  /// </summary>
  internal void FireRoundStage(RoundStage stage, DeckState deck)
  {
    switch (stage)
    {
      case RoundStage.Pinch:
        _actor.StartPinch();
        break;
      case RoundStage.BellRun:
        // BellRun composes its rows immediately before dispatch so deck counts never go stale across frames.
        FireBellStage(deck);
        return;
      case RoundStage.Desynth:
        // Desynth opens the salvage window and stages the run for manual confirmation rather than auto-melting.
        _meltStaged = true;
        _meltWindowSeen = false;
        FireMeltStage();
        return;
      case RoundStage.TurnIn:
        foreach (var item in deck.ChurnSet)
          _board.RecordRoutedSignal(item, item.Pile); // bulk confirm = mass agreement
        // False = nothing with a resolvable seal value, no run fired - the stage
        // is over at the fire site (the chat line already told the player why).
        if (!_board.ExecuteChurn(deck.ChurnSet))
        {
          _round.MarkDone(stage);
          _host.PersistRound();
          return;
        }
        break;
      case RoundStage.Recon:
        // Recon builds its stale set directly from live bags/cache and leaves Re-Look consumption to ReconRunOrchestrator.
        _actor.StartRecon(bypassFreshness: _round.ReLookArmed);
        break;
      case RoundStage.Triage:
        // Triage marks done only on CommitHinge; return before setting _stageInFlight so the cursor stays stopped here.
        return;
    }
    // Hold the wheel until completion marks the stage done or aborts and halts the Round.
    _stageInFlight = stage;
  }

  /// <summary>
  /// Runs the unified retainer stop sequentially: first the standing-listing leg (reprice/pull/vendor),
  /// then the bag-listing leg over freshly refreshed bags (so melt yields and coffer gains are included).
  /// </summary>
  private void FireBellStage(DeckState deck)
  {
    // Run all queued standing actions before composing the bag-listing run.
    var standing = _board.StageStandingLeg(deck.RepriceStage, deck.PullStage);
    if (standing.Outcome == StandingLegOutcome.Refused)
    {
      _stageInFlight = RoundStage.BellRun;
      RunFlow.ReportDied(RunKind.Standing, standing.RefusalReason ?? "the standing batch could not start");
      return;
    }

    if (standing.Outcome == StandingLegOutcome.Started)
    {
      _bellNext = _round.Mode == RoundMode.RepriceListings ? () => false : FireBellListing;
      _stageInFlight = RoundStage.BellRun;
      return;
    }

    if (_round.Mode == RoundMode.RepriceListings || !FireBellListing())
    {
      _round.MarkDone(RoundStage.BellRun);
      _host.PersistRound();
      return;
    }

    _stageInFlight = RoundStage.BellRun;
  }

  /// <summary>
  /// Refreshes bags and listings, recomposes the bag-listing sets, and starts the Hawk listing
  /// run. Returns false when nothing remains to list or vendor so the caller marks BellRun done.
  /// </summary>
  private bool FireBellListing()
  {
    _host.RefreshBags();
    _host.RefreshListings();
    // Reuse the same IRoundBoard sets as the deck and hinge commit so listing scope matches Review.
    var (listSet, vendSet) = _board.RoutedBellSets();
    var joiners = _board.BellGateJoiners();

    // A reprice-only bell with zero bag items finishes cleanly without triggering FireBellRun's empty-set refusal.
    if (listSet.Count == 0 && vendSet.Count == 0 && joiners.Count == 0) return false;

    _board.FireBellRun(listSet, vendSet, joiners);
    return true;
  }

  /// <summary>
  /// Clears closeable retainer occupancy, cracks Venture Coffers before refreshing bags so gains
  /// join both the Round admission exception and the Desynth pile, then opens the salvage window
  /// if any items remain to melt.
  /// </summary>
  private void FireMeltStage()
  {
    _actor.ClearOccupancyThen("melt",
      proceed: () => _actor.OpenCoffers(gains =>
      {
        // The rider's products join the Round's exception BEFORE the re-read, so
        // the same frame that first sees the new items also sees them admitted.
        // Every way the rider ends banks its gains - the bags-full halt included.
        foreach (var (gainId, gainHq) in gains)
          _hinge.NoteCofferGain(gainId, gainHq);
        // The bags changed under the router - re-read before the pile is selected,
        // or the melt selects a pile computed before the coffers opened.
        try { _host.RefreshBags(); }
        catch (Exception ex) { _host.LogError(ex, "[Flow] Ledger re-read failed after the coffer rider"); }
        if (_board.MeltPileVariants().Count == 0)
        {
          // Coffers only - nothing to melt, so there is no press to owe. The
          // stage completes HERE, honestly: the rider ran, the melt was empty.
          ClearMeltStaged();
          _round.MarkDone(RoundStage.Desynth);
          _host.PersistRound();
          return;
        }
        _actor.OpenSalvage();
        // Flash the taskbar to prompt the player's manual Run Desynth press.
        _host.Flash();
      }),
      onRefused: message =>
      {
        // A refusal reports a death and the halt machinery names the gap; the
        // latch drops so the resumed round can fire the stage fresh.
        ClearMeltStaged();
        _host.SayError($"[Scrooge] {message}");
        RunFlow.Report(RunCompletion.Died(RunKind.Melt, message, RunFacts.None));
      });
  }

  /// <summary>
  /// Polls <see cref="WalletHalt.ShouldReoffer"/> while halted on TurnIn and resumes via
  /// <see cref="RoundConductor.ResumeRound"/> once enough Grand Company seal capacity frees up.
  /// </summary>
  private void TryClearWalletHalt()
  {
    if (_actor.Busy) return;
    if (_deck is not DeckState deck) return;

    var seals = _game.CompanySeals();
    var cheapest = deck.ChurnSet
      .Select(r => _host.SealValue(r.ItemId) ?? 0)
      .Where(s => s > 0)
      .DefaultIfEmpty(0)
      .Min();

    if (!WalletHalt.ShouldReoffer(_round.Active, _round.HaltStage, _round.CurrentHalt?.Message,
          seals?.Current, seals?.Max, cheapest, _lastWalletAnchor?.Current, _lastWalletAnchor?.Max))
      return;

    _lastWalletAnchor = (seals!.Value.Current, seals.Value.Max);
    _host.ResumeRound();
    _host.Say("[Scrooge] The seal wallet has room again - resuming the turn-in.");
  }

  /// <summary>
  /// Automatically interacts with a nearby summoning bell when <see cref="BellReach.ShouldReach"/>
  /// permits so bell-bound stages can open their retainer roster on arrival.
  /// </summary>
  private void TryReachForBell(RoundStage? offered)
  {
    if (offered is not RoundStage stage) return;

    var now = _clock.NowMs;
    // ONE sighting per attempt: the same measurement decides the reach and narrates
    // it. Reading the distance twice is how a receipt ends up quoting a number the
    // decision never saw.
    var sighting = RoundLocation.NearestBell(_game, _host.BellName);
    var inRange = sighting is { InRange: true };
    if (!BellReach.ShouldReach(
          roundActive: _round.Active && !_round.Halted,
          stageHappensAtBell: RoundPlan.PlaceOf(stage) == RoundPlace.Bell,
          anyRunBusy: _actor.Busy,
          meltStaged: _meltStaged,
          unoccupied: !RoundLocation.PlayerOccupied(_game.Conditions, out _),
          bellAddonOpen: RoundLocation.AtRetainerBell(_game),
          bellInRange: inRange,
          nowMs: now,
          lastReachMs: _lastBellReachMs))
    {
      // Rate-limit out-of-range debug telemetry to once per 2s to avoid per-tick log spam.
      if (sighting is { } seen && !inRange && !RoundLocation.AtRetainerBell(_game)
          && now - _lastBellDistanceLogMs >= 2000)
      {
        _lastBellDistanceLogMs = now;
        _host.LogDebug($"[Bell] nearest bell measured {seen.Text} - outside its {seen.RangeText} reach, still walking.");
      }
      return;
    }

    if (!_actor.ReachForBell()) return;

    _lastBellReachMs = now;
    // Log hitbox-adjusted reach distance on each interaction to validate interact-range calibration.
    var where = sighting?.Text ?? "unmeasured";
    _host.Say($"[Scrooge] Reached for the retainer bell ({where}).");
    _host.NoteInRun($"reached for the bell ({where})");
  }
}
