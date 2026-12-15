using System;

namespace Scrooge;

/// <summary>
/// Identifies which executor just completed, keyed by run shape rather than orchestrator
/// class so callers react to resulting world state regardless of which entry point started it.
/// </summary>
internal enum RunKind
{
  /// <summary>The pinch executor's board pass (with its vendor rider).</summary>
  Pinch,
  /// <summary>The Hawk run - the one-door bell.</summary>
  Bell,
  /// <summary>
  /// Standing-listing executor: reprices, pulls, and vendors listings already on the market
  /// (the bell stage's standing leg or the manual Go button). Distinct from
  /// <see cref="RoundStage.Triage"/>, which is the human Review step.
  /// </summary>
  Standing,
  /// <summary>The desynthesis melt.</summary>
  Melt,
  /// <summary>GC Expert Delivery churn.</summary>
  TurnIn,
  /// <summary>The Venture Coffer rider - a bag-unlock pass ahead of the bell.</summary>
  Coffer,
  /// <summary>
  /// Bag-scan recon pass (<see cref="ReconRunOrchestrator"/>): walks listable bags through
  /// the pricing spine and cancels without posting, banking decisions without modifying listings.
  /// </summary>
  Recon,
}

/// <summary>How a run ended.</summary>
internal enum RunOutcome
{
  /// <summary>It finished its work.</summary>
  Complete,
  /// <summary>It aborted - cancelled, timed out, watchdogged, or refused mid-flight.</summary>
  Aborted,
  /// <summary>
  /// Stage skipped intentionally with a transcript note (for example, recon when every
  /// retainer sell list is full). Marks the stage done like <see cref="Complete"/> and
  /// never halts, while skipping consequences gated on <see cref="Complete"/> (Look
  /// checkpoint, step tally). <see cref="RunCompletion.Reason"/> carries the transcript note.
  /// </summary>
  Omitted,
}

/// <summary>
/// Run summary snapshot carried directly on <see cref="RunCompletion"/>.
///
/// <para>Because completions enqueue asynchronously and run a tick later after executors
/// have already cleared <c>Plugin.CurrentRun</c>, progress counts and desynth run IDs are
/// snapshotted while the run is still alive so flow reactions and bell yield admission
/// never read null run state.</para>
///
/// <para><see cref="None"/> represents a completion with no backing run (e.g., a door
/// refusal or a run-less omission): zero items processed and no melt run ID.</para>
/// </summary>
internal readonly record struct RunFacts(long? DesynthRunId, int ItemsProcessed)
{
  /// <summary>A completion with no backing run (zero processed, no melt run ID).</summary>
  internal static RunFacts None => default;
}

/// <summary>
/// Completion payload reported by every executor when a run finishes or aborts
/// (see <see cref="FlowPlan"/>). <paramref name="Reason"/> carries the verbatim abort
/// reason for the halt banner or the transcript note for an omission / run-less
/// completion; <paramref name="Facts"/> holds the snapshotted <see cref="RunFacts"/>.
/// </summary>
internal readonly record struct RunCompletion(
  RunKind Kind, RunOutcome Outcome, string? Reason = null, RunFacts Facts = default)
{
  /// <summary>
  /// Normal completion. <paramref name="note"/> is used only for run-less completions that
  /// owe the Round transcript a line (such as a full fleet at the bell door).
  /// </summary>
  internal static RunCompletion Done(RunKind kind, RunFacts facts = default, string? note = null)
    => new(kind, RunOutcome.Complete, note, facts);

  internal static RunCompletion Died(RunKind kind, string reason, RunFacts facts = default)
    => new(kind, RunOutcome.Aborted, reason, facts);

  /// <summary>Stage omitted with reason (<see cref="RunOutcome.Omitted"/>); no backing run.</summary>
  internal static RunCompletion Omitted(RunKind kind, string note)
    => new(kind, RunOutcome.Omitted, note, RunFacts.None);
}

/// <summary>
/// Recon roster outcomes. Recon borrows a retainer sell panel to read the board, which
/// cannot open when every sell list is 20/20. Because neither bell nor turn-in requires
/// recon (free slots fall back through <see cref="CachedPostGate.Decide"/>), an all-full
/// roster yields <see cref="RunOutcome.Omitted"/> so the Round continues; unreadable
/// rosters still abort.
/// </summary>
internal static class ReconOmission
{
  /// <summary>Transcript note recorded when every retainer sell list is full.</summary>
  internal const string FullFleetNote = "price check omitted, every sell list is full (20/20)";

  /// <summary>Omitted completion reported when every retainer sell list is full.</summary>
  internal static RunCompletion FullFleet => RunCompletion.Omitted(RunKind.Recon, FullFleetNote);

  /// <summary>Abort reason when the bag-scan roster hop cannot read the retainer roster.</summary>
  internal const string NoRosterReason = "bag scan could not read the retainer roster";

  /// <summary>
  /// Maps a <see cref="SellViewRoad"/> result to a recon completion: null when queued
  /// (executor reports on finish), <see cref="FullFleet"/> when all lists are full, or
  /// an abort when the roster is unreadable.
  /// </summary>
  internal static RunCompletion? Ending(SellViewRoad road) => road switch
  {
    SellViewRoad.Enqueued => null,
    SellViewRoad.AllFull => FullFleet,
    _ => RunCompletion.Died(RunKind.Recon, NoRosterReason),
  };
}

/// <summary>
/// Bell roster outcomes (parallel to <see cref="ReconOmission.Ending"/>). When every
/// retainer sell list is full, the bell stage finishes cleanly as a run-less completion
/// carrying <paramref name="fleetFullNote"/>; unreadable rosters abort the Round.
/// </summary>
internal static class BellRoad
{
  /// <summary>Abort reason when the bell roster hop cannot read the retainer roster.</summary>
  internal const string NoRosterReason = "the bell could not read the retainer roster";

  /// <summary>
  /// Maps a <see cref="SellViewRoad"/> result to a bell completion: null when queued,
  /// a run-less <see cref="RunOutcome.Complete"/> carrying <paramref name="fleetFullNote"/>
  /// when all lists are full, or an abort when the roster is unreadable.
  /// </summary>
  internal static RunCompletion? Ending(SellViewRoad road, string? fleetFullNote) => road switch
  {
    SellViewRoad.Enqueued => null,
    SellViewRoad.AllFull => RunCompletion.Done(RunKind.Bell, RunFacts.None, fleetFullNote),
    _ => RunCompletion.Died(RunKind.Bell, NoRosterReason),
  };
}

/// <summary>What the roster hop to a retainer's sell view answered (<c>RetainerSellNav.EnqueueToSellView</c>, the live side; this enum is test-linked).</summary>
internal enum SellViewRoad
{
  /// <summary>The hop is queued; the caller's arrival runs at the sell view.</summary>
  Enqueued,
  /// <summary>The roster was not open, still loading, or listed no retainers - nothing to hop from.</summary>
  NoRoster,
  /// <summary>Every retainer's sell list is full (20/20) - the game opens no sell panel on any of them.</summary>
  AllFull,
}

/// <summary>What a completion does to a live round's held place.</summary>
internal enum FlowReaction
{
  /// <summary>Nothing - no round, no matching stage, or the stage already settled.</summary>
  None,
  /// <summary>HALT the round over the aborted stage and name the gap.</summary>
  Halt,
}

/// <summary>What the flow does with the stage the cursor is currently offering.</summary>
internal enum FlowAdvance
{
  /// <summary>Nothing fires and nothing is named - no live round, a halt, a run in
  /// flight, or no stage left to offer.</summary>
  Nothing,
  /// <summary>Fire it now - the player is standing where it happens.</summary>
  Fire,
  /// <summary>Name the walk (and the port, where one is offered) and wait for arrival.</summary>
  NameWalk,
}

/// <summary>
/// Pure Round flow state machine (stage mapping, completion reactions, advance decisions,
/// and halt formatting), Dalamud-free and linked into <c>Scrooge.Tests</c>.
///
/// <para>Every executor reports a <see cref="RunCompletion"/> through <c>RunFlow</c> when
/// a run finishes or aborts. <see cref="Reaction"/> only narrates, re-reads, and persists
/// (never fires stages); stage firing lives exclusively in <see cref="Advance"/>, gated
/// structurally on an active, un-halted player-initiated Round.</para>
/// </summary>
internal static class FlowPlan
{
  /// <summary>
  /// Maps a <see cref="RunKind"/> to its <see cref="RoundStage"/>, or null for runs that
  /// do not own a stage (<see cref="RunKind.Coffer"/> rides at the front of the melt stage
  /// and hands off unconditionally so an aborted coffer loop never halts melt).
  ///
  /// <para><see cref="RunKind.Standing"/> and <see cref="RunKind.Bell"/> both belong to
  /// <see cref="RoundStage.BellRun"/> (standing reprices/pulls run first, then listing).
  /// <see cref="RoundStage.Triage"/> (Review) has no <see cref="RunKind"/> because it is a
  /// manual confirmation step rather than an executor run.</para>
  /// </summary>
  internal static RoundStage? StageOf(RunKind kind) => kind switch
  {
    RunKind.Pinch => RoundStage.Pinch,
    RunKind.Bell => RoundStage.BellRun,
    RunKind.Standing => RoundStage.BellRun,
    RunKind.Melt => RoundStage.Desynth,
    RunKind.TurnIn => RoundStage.TurnIn,
    RunKind.Recon => RoundStage.Recon,
    _ => null,
  };

  /// <summary>
  /// Computes the Round flow reaction to a completion. Completions never advance the cursor
  /// or start runs directly (the next flow tick reads any stage marked done by
  /// <see cref="MarksStageDone"/>); this exists to halt the Round when a fired stage aborts.
  ///
  /// <para>Halts only when a Round is active and not already halted, the run maps to a Round
  /// stage, the Round fired it (stage is currently in flight, or melt was staged for manual
  /// start and marks upon completion), and the run aborted. Evaluated and persisted at
  /// completion event time so reloads never lose an abort.</para>
  /// </summary>
  internal static FlowReaction Reaction(
    RunCompletion completion, bool roundActive, bool roundHalted, Func<RoundStage, bool> firedByRound)
  {
    if (!roundActive || roundHalted) return FlowReaction.None;
    if (completion.Outcome != RunOutcome.Aborted) return FlowReaction.None;
    if (StageOf(completion.Kind) is not RoundStage stage) return FlowReaction.None;
    return firedByRound(stage) ? FlowReaction.Halt : FlowReaction.None;
  }

  /// <summary>
  /// True when <paramref name="completion"/> marks <paramref name="stageInFlight"/> as Done.
  /// Stages mark done only upon completion (never when fired), so an aborted run leaves its
  /// stage unfinished and halts the Round.
  ///
  /// <para>Both <see cref="RunOutcome.Complete"/> and <see cref="RunOutcome.Omitted"/> mark
  /// the stage done (omissions skip completion side effects such as tallies and Look stamps).
  /// Aborts never mark done, stray runs outside <paramref name="stageInFlight"/> never mark
  /// done, and <see cref="RunKind.Standing"/> never marks done because it is only the first
  /// leg of <see cref="RoundStage.BellRun"/> (handled by the listing leg or full-fleet
  /// check). Melt marks done directly in its own completion handler.</para>
  /// </summary>
  internal static bool MarksStageDone(RunCompletion completion, RoundStage? stageInFlight)
    => completion.Outcome is RunOutcome.Complete or RunOutcome.Omitted
       && completion.Kind != RunKind.Standing
       && StageOf(completion.Kind) is RoundStage stage
       && stage == stageInFlight;

  /// <summary>
  /// True when this completion may stamp the Look checkpoint: only Look-half runs that
  /// finished with <see cref="RunOutcome.Complete"/> (aborted or omitted Look runs never
  /// stamp). Whether the full Look is done is checked via <see cref="RoundResume.LookComplete"/>.
  /// </summary>
  internal static bool MayStampLook(RunCompletion completion)
    => completion.Outcome == RunOutcome.Complete
       && StageOf(completion.Kind) is RoundStage stage
       && RoundResume.IsLookStage(stage);

  /// <summary>
  /// Per-tick Round advance decision: stages fire automatically once the predecessor
  /// completes and the player is at the stage's location; prompts exist only for
  /// teleports and halts.
  ///
  /// <para><b>Structural gate:</b> returns <see cref="FlowAdvance.Nothing"/> unless
  /// <paramref name="roundActive"/> is true and <paramref name="roundHalted"/> is false
  /// (requiring a player-started Round and an explicit Resume after any halt). Evaluated
  /// repeatedly on framework tick so completion and player arrival use one unified check.
  /// <paramref name="offered"/> comes from <c>RoundPlan.Offer</c>; <paramref name="runBusy"/>
  /// holds while any run is in flight.</para>
  /// </summary>
  internal static FlowAdvance Advance(
    bool roundActive, bool roundHalted, bool runBusy,
    RoundStage? offered, bool locationSatisfied)
  {
    if (!roundActive || roundHalted) return FlowAdvance.Nothing;
    if (runBusy) return FlowAdvance.Nothing;
    if (offered is null) return FlowAdvance.Nothing;
    return locationSatisfied ? FlowAdvance.Fire : FlowAdvance.NameWalk;
  }

  /// <summary>
  /// True when an active Round has finished all offered stages and should end itself in
  /// persisted state so a finished Round cannot restore as live on reload.
  ///
  /// <para>False while halted or while any run is busy (stages mark done upon completion,
  /// so ending while a run is still in flight would cancel an active errand prematurely).</para>
  /// </summary>
  internal static bool ErrandOver(bool roundActive, bool roundHalted, bool runBusy, bool hasOffer)
    => roundActive && !roundHalted && !runBusy && !hasOffer;

  /// <summary>
  /// Formats a halt record naming the stage, the failure reason, and the recovery action.
  /// Every executor rescans live state on start, so Resume always re-evaluates from the
  /// current world state rather than replaying stale steps.
  /// </summary>
  internal static RoundHalt HaltFor(RoundStage stage, string? reason)
  {
    var said = string.IsNullOrWhiteSpace(reason) ? "the run stopped" : reason!;
    var (what, wouldClear) = stage switch
    {
      RoundStage.Pinch => (RoundPlan.StageName(RoundStage.Pinch),
        "Clear it and Resume - Listings re-reads the board from the roster."),
      RoundStage.BellRun => (RoundPlan.StageName(RoundStage.BellRun),
        "Clear it and Resume - Retainers re-reads each retainer's standing listings and recomposes its rows."),
      RoundStage.Desynth => (RoundPlan.StageName(RoundStage.Desynth),
        "Clear it and Resume - Desynth rescans the bags from where they are now."),
      RoundStage.TurnIn => (RoundPlan.StageName(RoundStage.TurnIn),
        "Clear it and Resume - GC Turn-in re-reads the delivery list at the counter."),
      RoundStage.Recon => (RoundPlan.StageName(RoundStage.Recon),
        "Clear it and Resume - Bag Scan re-derives its work set, so anything already banked is skipped and only stale items are scanned again."),
      RoundStage.Triage => (RoundPlan.StageName(RoundStage.Triage),
        "Clear it and Resume - Review re-reads the decisions from where they are now; nothing you ruled is lost."),
      _ => ("This step", "Clear it and Resume."),
    };
    return RoundHalt.Plainly(stage, what, said, wouldClear);
  }
}
