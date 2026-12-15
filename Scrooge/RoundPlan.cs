using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>Where a round stage physically happens - no button teleports the player.</summary>
internal enum RoundPlace
{
  Bell,
  Anywhere,
  ExpertDelivery,
}

/// <summary>
/// Round stages in workflow order. Public because <see cref="RoundState"/> exposes these
/// values in serialized plugin configuration.
///
/// <para><b>Numeric values are frozen.</b> Dalamud serializes configuration via Newtonsoft
/// with <c>TypeNameHandling.Objects</c>, storing enum values as integers and persisted class
/// identities as <c>$type</c> strings:</para>
/// <list type="bullet">
///   <item>Renaming an enum member is safe because JSON stores the integer value.</item>
///   <item>Renumbering existing integer values corrupts saved <see cref="RoundState"/> data;
///     value <c>2</c> stays reserved/unused so older saved marks deserialize cleanly and
///     are dropped on <see cref="RoundPlan.Restore"/>.</item>
///   <item>Renaming a persisted config class breaks deserialization across the whole config
///     unless a migration shim (such as <see cref="SweepState"/>) remains in place.</item>
/// </list>
/// </summary>
public enum RoundStage
{
  /// <summary>Read the board and reprice standing listings (the pinch).</summary>
  Pinch = 0,
  /// <summary>Everything that needs a retainer: list, reprice, pull-and-vendor.</summary>
  BellRun = 1,
  // 2 is reserved (never reuse - persisted configs may reference it).
  /// <summary>Melt the skillup/yield pile at the desynthesis window.</summary>
  Desynth = 3,
  /// <summary>Churn the rest to seals at the GC's Expert Delivery.</summary>
  TurnIn = 4,
  /// <summary>
  /// Read-bank-cancel stage: walks listable bag items at a bell, prices against live
  /// boards, banks decisions, and cancels without posting. Executed by
  /// <see cref="ReconRunOrchestrator"/> using <see cref="ReconFreshness"/>.
  /// </summary>
  Recon = 5,
  /// <summary>
  /// Human review hinge between Look and Act stages: presents board and bag decisions
  /// in Review and marks done only when the player presses Continue (<see cref="RoundPlan.MarkDone"/>).
  /// </summary>
  Triage = 6,
}

/// <summary>
/// Which Round launch mode the cursor walks. Serialized as an integer in
/// <see cref="RoundState"/>; keep the ordinals fixed forever.
/// </summary>
public enum RoundMode
{
  /// <summary>Full Round: Listings -> Bag Scan -> Review -> Desynth -> Retainers -> GC Turn-in.</summary>
  FullRound = 0,
  /// <summary>Listings-only pass: Listings -> Review (if flagged) -> Retainers (standing leg only).</summary>
  RepriceListings = 1,
}

/// <summary>
/// Named fault held over a failed stage. Freezes the round at the failed stage and
/// preserves the verbatim error message for display rather than silently advancing.
/// </summary>
public sealed record RoundHalt(RoundStage Stage, string Message)
{
  /// <summary>
  /// The halt named PLAINLY - for a death that is not a spine facet (a server
  /// timeout, a watchdog kill): what died, and what would clear it. Progress is
  /// folded into <paramref name="reason"/> when the caller has it ("aborted at
  /// 6/13").
  /// </summary>
  internal static RoundHalt Plainly(RoundStage stage, string what, string reason, string wouldClear)
    => new(stage, $"{what} halted - {reason}. {wouldClear}");

  /// <summary>
  /// The halt named in the SPINE's vocabulary - for a death whose reason maps to
  /// a declared expectation (occupancy, view, place). Borrows the evaluation's
  /// "expected X, but Y" message shape verbatim so a halt reads exactly like the
  /// pre-fire refusal that would have named the same gap.
  /// </summary>
  internal static RoundHalt FromSpine(RoundStage stage, SpineEvaluation eval)
    => new(stage, eval.Message);
}

/// <summary>
/// The stage the deck puts under the player's finger, and whether it got there
/// OPPORTUNISTICALLY - because the player is already standing where that stage
/// happens, rather than because it is the strict next link in the chain. The flag
/// is presentation only: an opportunistic offer is still just an offer, and the
/// stage fires on the human's press of its own button like every other stage.
/// </summary>
internal readonly record struct RoundOffer(RoundStage Stage, bool Opportunistic);

/// <summary>
/// The serialization-friendly snapshot of a round's HELD PLACE (spec: what
/// survives a reload is exactly the held place - stage cursor, completion marks,
/// halted-or-not + the named gap, and the start timestamp for the staleness
/// guard). Pure data with public get/set + a parameterless ctor so the config
/// JSON serializer round-trips it; <see cref="RoundPlan.Export"/> /
/// <see cref="RoundPlan.Restore"/> are the only things that build or consume it.
/// </summary>
public sealed class RoundState
{
  /// <summary>A round was underway when this was written.</summary>
  public bool Active { get; set; }

  /// <summary>Stages marked done upon completion of each stage.</summary>
  public List<RoundStage> Done { get; set; } = new();

  /// <summary>The halted stage, or null if the round was flowing normally.</summary>
  public RoundStage? HaltStage { get; set; }

  /// <summary>The named gap over the halted stage (verbatim halt message).</summary>
  public string? HaltMessage { get; set; }

  /// <summary>When the round started, unix seconds. 0 = unknown (retire on restore).</summary>
  public long StartedAtUnix { get; set; }

  /// <summary>
  /// Database <c>round_runs.id</c> issued when this round started (0 when unbanked).
  /// Persisted here so cursor state, transcript rows, and decision-cache rows share one
  /// identity across reloads.
  /// </summary>
  public long RunId { get; set; }

  /// <summary>
  /// Gate-joiner bag variants present when Continue was pressed, encoded via
  /// <see cref="BellCommit.Encode"/> (empty before commit). Persisted so a mid-act reload
  /// never re-admits items added to bags after Continue; absent keys decode empty (fail-closed).
  /// </summary>
  public List<long> CommittedGateRows { get; set; } = new();

  /// <summary>
  /// Bag-gear variants cleared by the confidence gate at Continue press. Kept separate
  /// from <see cref="CommittedGateRows"/> because the two scans have distinct precedence
  /// rules; empty and missing both decode fail-closed.
  /// </summary>
  public List<long> CommittedRoutedRows { get; set; } = new();

  /// <summary>
  /// Variants routed to Desynth when Continue was pressed. Persisted so the desynthesis
  /// executor only melts gear committed at Continue rather than items acquired later.
  /// </summary>
  public List<long> CommittedMeltRows { get; set; } = new();

  /// <summary>
  /// Variants routed to GC Expert Delivery when Continue was pressed. Persisted so the
  /// turn-in executor only turns in gear committed at Continue.
  /// </summary>
  public List<long> CommittedChurnRows { get; set; } = new();

  /// <summary>
  /// Database <c>desynth_runs.id</c> values created by melts in this round (a list because
  /// a halted and resumed melt creates a second run). Persisted so yields created during
  /// this round remain admitted across reloads.
  /// </summary>
  public List<long> MeltRunIds { get; set; } = new();

  /// <summary>
  /// True when the player pressed Re-Look and no recon pass has started reading boards yet.
  /// Causes recon to scan the entire listable bag rather than only stale items. Persisted
  /// across reloads; missing key defaults to false (fail-closed).
  /// </summary>
  public bool ReLookPending { get; set; }

  /// <summary>
  /// Whether this Round is a full Round or a Reprice Listings pass. Defaults to
  /// <see cref="RoundMode.FullRound"/> so configs written before this property
  /// deserialize as Full Round cleanly.
  /// </summary>
  public RoundMode Mode { get; set; } = RoundMode.FullRound;

  /// <summary>
  /// Bag variants the player unchecked on the Hawk Wares front door for this
  /// Round only, encoded via <see cref="BellCommit.Encode"/>. Empty means all
  /// eligible bag items are in scope; cleared on Round teardown so the next Round starts fresh.
  /// </summary>
  public List<long> SkippedBagVariants { get; set; } = new();

  /// <summary>
  /// Cumulative completed item counts per stage during this Round (e.g. multi-pass
  /// GC turn-in sums). Persisted alongside cursor state so reloads preserve stage tallies.
  /// </summary>
  public Dictionary<RoundStage, int> StageTally { get; set; } = new();
}

/// <summary>
/// Legacy config deserialization shim for <see cref="RoundState"/>.
///
/// <para>Dalamud serializes config via Newtonsoft <c>TypeNameHandling.Objects</c>, which
/// embeds <c>"$type": "Scrooge.SweepState, Scrooge"</c> in older config files. Keeping this
/// write-never class allows <see cref="LegacyRoundConfig.Fold"/> to migrate legacy configs
/// cleanly instead of failing deserialization across the entire configuration file.</para>
/// </summary>
public sealed class SweepState
{
  public bool Active { get; set; }

  /// <summary>Persisted stage marks, using the frozen numeric <see cref="RoundStage"/> values.</summary>
  public List<RoundStage> Done { get; set; } = new();

  public RoundStage? HaltStage { get; set; }

  public string? HaltMessage { get; set; }

  public long StartedAtUnix { get; set; }
}

/// <summary>
/// One-way pure migration folding legacy round configuration keys into
/// <see cref="RoundState"/> and current settings without losing user preferences.
/// New-format values always take precedence over legacy values.
/// </summary>
internal static class LegacyRoundConfig
{
  /// <summary>
  /// What the config should hold after the fold, and whether anything moved.
  /// <paramref name="legacyCeilingHours"/> is nullable because ABSENT and ZERO are
  /// different facts: a config that never had the key must keep the current
  /// value, not inherit a 0 that would floor to 1h and retire live rounds early.
  /// </summary>
  internal static (RoundState? Round, int CeilingHours, bool LogEnabled, bool Migrated) Fold(
    RoundState? round, SweepState? legacyRound, int ceilingHours, int? legacyCeilingHours,
    bool logEnabled, bool? legacyLogEnabled)
  {
    var migrated = false;

    if (round is null && legacyRound is not null)
    {
      round = new RoundState
      {
        Active = legacyRound.Active,
        Done = new List<RoundStage>(legacyRound.Done),
        HaltStage = legacyRound.HaltStage,
        HaltMessage = legacyRound.HaltMessage,
        StartedAtUnix = legacyRound.StartedAtUnix,
        // Legacy config predates round_runs; RunId remains 0 until the next round.
      };
      migrated = true;
    }
    else if (legacyRound is not null)
    {
      // Both present: the new key stands, but the legacy one still has to be
      // cleared or it folds again forever.
      migrated = true;
    }

    if (legacyCeilingHours is int hours)
    {
      ceilingHours = hours;
      migrated = true;
    }

    // Preserve the player's log-enabled preference across config key migration.
    if (legacyLogEnabled is bool enabled)
    {
      logEnabled = enabled;
      migrated = true;
    }

    return (round, ceilingHours, logEnabled, migrated);
  }
}

/// <summary>
/// Round workflow cursor across ordered stages. Stages with no work are skipped silently,
/// and each executed stage is marked done upon completion (never when launched).
///
/// <para>One press starts the round, and <see cref="FlowPlan.Advance"/> chains subsequent
/// stages when predecessors complete and location requirements match (never firing without
/// an active un-halted round). Per-stage buttons remain available as overrides.</para>
///
/// <para>Run-model invariants:</para>
/// <list type="bullet">
///   <item><b>Halt</b> - a mid-flow failure freezes the round, keeps prior completion marks,
///     and holds the fault message; <see cref="Next"/> returns null while halted.</item>
///   <item><b>Resume</b> - clears the halt and re-offers the failed stage (its executor
///     rescans when launched) without replaying completed stages.</item>
///   <item><b>Persistence</b> - <see cref="Export"/> / <see cref="Restore"/> preserve the
///     held cursor across reloads; <see cref="IsStale"/> retires rounds older than the ceiling.</item>
/// </list>
/// <see cref="Unmark"/> quietly puts a stage back onto the cursor, whereas <see cref="Halt"/>
/// freezes the round until resumed. Pure and Dalamud-free (linked into Scrooge.Tests).
/// </summary>
internal sealed class RoundPlan
{
  /// <summary>
  /// Full-round stage workflow order: Look (<c>Pinch</c>, <c>Recon</c>), Review waist
  /// (<c>Triage</c>), and Act (<c>Desynth</c>, <c>BellRun</c>, <c>TurnIn</c>).
  ///
  /// <para>Look stages only read boards at a bell and consume nothing. Act stages modify
  /// or destroy items irreversibly. <c>Recon</c> precedes <c>Desynth</c> so desynthesis
  /// never destroys gear against stale guesses; <c>Desynth</c> precedes <c>BellRun</c>
  /// so melt yields are in bags before retainers list.</para>
  ///
  /// <para><c>Triage</c> sits at the waist and marks done only when the player presses
  /// Continue (<see cref="MarkDone"/>), keeping Act stages blocked until confirmed.</para>
  /// </summary>
  internal static readonly RoundStage[] Order =
  {
    // --- LOOK: reads only, nothing spent, nothing destroyed ---
    RoundStage.Pinch,
    RoundStage.Recon,
    // --- THE WAIST: the human ---
    RoundStage.Triage,
    // --- ACT: every one of these is irreversible in its own way ---
    RoundStage.Desynth,
    RoundStage.BellRun,
    RoundStage.TurnIn,
  };

  /// <summary>
  /// The stage order for a <see cref="RoundMode.RepriceListings"/> pass:
  /// check standing market listings, let the player review flagged rows if any,
  /// then run only the standing retainer leg.
  /// </summary>
  internal static readonly RoundStage[] RepriceOrder =
  {
    RoundStage.Pinch,
    RoundStage.Triage,
    RoundStage.BellRun,
  };

  /// <summary>The ordered stages for <paramref name="mode"/>.</summary>
  internal static RoundStage[] OrderFor(RoundMode mode)
    => mode == RoundMode.RepriceListings ? RepriceOrder : Order;

  /// <summary>Plain-English stage label shared across the Round rail, feed, and log.</summary>
  internal static string StageName(RoundStage stage) => stage switch
  {
    RoundStage.Pinch => "Listings",
    RoundStage.Recon => "Bag Scan",
    RoundStage.Triage => "Review",
    RoundStage.Desynth => "Desynth",
    RoundStage.BellRun => "Retainers",
    RoundStage.TurnIn => "GC Turn-in",
    _ => stage.ToString(),
  };

  private readonly HashSet<RoundStage> _done = new();
  private RoundHalt? _halt;

  /// <summary>A round is underway - the deck shows the cursor.</summary>
  internal bool Active { get; private set; }

  /// <summary>Whether the active Round runs all six stages or only the listing reprice pass.</summary>
  internal RoundMode Mode { get; private set; } = RoundMode.FullRound;

  /// <summary>The ordered stage list for the current <see cref="Mode"/>.</summary>
  internal RoundStage[] ActiveOrder => OrderFor(Mode);

  /// <summary>When the current round started - the staleness clock's zero. Null when idle.</summary>
  internal DateTimeOffset? StartedAt { get; private set; }

  /// <summary>
  /// The banked run this cursor belongs to (<c>round_runs.id</c>), or 0 when the
  /// round has no banked run - which is a working state, not an error: the cursor,
  /// the flow and every stage behave identically, and only the transcript and the
  /// cache rows lose their lineage. Fail-closed by construction, since every consumer
  /// treats 0 as "not claimed by any Round" already.
  /// </summary>
  internal long RunId { get; private set; }

  /// <summary>
  /// A Re-Look is armed: the next recon reads the WHOLE listable set rather than the
  /// stale half. See <see cref="RoundState.ReLookPending"/> for why the latch lives on
  /// the round (and therefore survives a reload) instead of on the window.
  /// </summary>
  internal bool ReLookArmed { get; private set; }

  /// <summary>The round is frozen over a dead stage, holding its place.</summary>
  internal bool Halted => _halt != null;

  /// <summary>The named gap the halt holds, or null when flowing normally.</summary>
  internal RoundHalt? CurrentHalt => _halt;

  /// <summary>The halted stage, or null when flowing normally.</summary>
  internal RoundStage? HaltStage => _halt?.Stage;

  internal static RoundPlace PlaceOf(RoundStage stage) => stage switch
  {
    RoundStage.Desynth => RoundPlace.Anywhere,
    RoundStage.TurnIn => RoundPlace.ExpertDelivery,
    // The hinge is a conversation, not an errand - it happens wherever the player
    // is standing when the Look half finishes. Naming a place for it would send
    // him on a walk to read his own board.
    RoundStage.Triage => RoundPlace.Anywhere,
    // Recon is the pinch's other half at the pinch's own stop: it needs a summoned
    // retainer with the sell panel reachable, which is the bell.
    RoundStage.Recon => RoundPlace.Bell,
    _ => RoundPlace.Bell, // the pinch and the bell run both live at a bell
  };

  /// <summary>
  /// Start a round stamped at <paramref name="startedAt"/> - the staleness clock's
  /// origin, read off the one clock by the conductor (RoundPlan reads no clock of its
  /// own) - and claimed by a banked run. <paramref name="runId"/> defaults to 0 so
  /// every pure test of the cursor stays a test of the cursor.
  /// </summary>
  internal void Start(DateTimeOffset startedAt, long runId = 0, RoundMode mode = RoundMode.FullRound)
  {
    Active = true;
    Mode = mode == RoundMode.RepriceListings ? RoundMode.RepriceListings : RoundMode.FullRound;
    _done.Clear();
    _halt = null;
    StartedAt = startedAt;
    RunId = runId;
    ReLookArmed = false;
  }

  internal void Cancel()
  {
    Active = false;
    Mode = RoundMode.FullRound;
    _done.Clear();
    _halt = null;
    StartedAt = null;
    RunId = 0;
    ReLookArmed = false;
  }

  /// <summary>
  /// Arms the Re-Look latch. Paired with <see cref="ConsumeReLook"/> so the latch is
  /// consumed only when board reading begins, not when entry guards (busy queue, full
  /// 20/20 retainers, grace timeout, unreachable sell view) refuse the attempt.
  /// </summary>
  internal void ArmReLook() => ReLookArmed = true;

  /// <summary>
  /// The latch is SPENT - called at the one moment recon actually starts reading
  /// boards, past every refusal it owns. A run that then dies mid-pass has still
  /// spent it, and correctly: the boards it reached are banked fresh, so the ordinary
  /// stale-half work set is exactly what the resumed stage should walk.
  /// </summary>
  internal void ConsumeReLook() => ReLookArmed = false;

  internal void MarkDone(RoundStage stage) => _done.Add(stage);

  /// <summary>
  /// Reverts a MarkDone, QUIETLY: the stage goes straight back onto the cursor
  /// with no halt held. The gentle sibling of <see cref="Halt"/> - use it when
  /// the death needs no naming and the round can simply re-offer the stage (the
  /// Re-Look re-opens completed Look stages through exactly this door).
  /// </summary>
  internal void Unmark(RoundStage stage) => _done.Remove(stage);

  /// <summary>
  /// HALTS the round over a dead stage: any completion mark it holds is reverted
  /// (it did not finish) AND the round freezes, holding the named gap. Prior
  /// stages keep their completion marks - the held place survives - but
  /// <see cref="Next"/> offers nothing until <see cref="Resume"/>, so the deck
  /// can never flow past the corpse.
  /// </summary>
  internal void Halt(RoundHalt halt)
  {
    _done.Remove(halt.Stage);
    _halt = halt;
  }

  /// <summary>
  /// Clears the halt and re-offers the halted stage as current. The stage was
  /// un-marked by <see cref="Halt"/>, so the very next <see cref="Next"/> returns
  /// it (its executor rescans when launched) - never a replay from the top, never
  /// a re-fire of a completed stage. If the rescan finds no work, the cursor
  /// skips it forward like any empty stage.
  /// </summary>
  internal void Resume() => _halt = null;

  /// <summary>
  /// Holds a restored round on its first unfinished stage until the player explicitly
  /// presses Resume, preventing auto-fire on reload.
  ///
  /// <para>Assigns the hold directly rather than calling <see cref="Halt"/> so prior
  /// completion marks stay intact and any existing failure halt takes precedence. A
  /// fully completed restore remains unhalted so flow retirement closes it on first tick.</para>
  /// </summary>
  internal void HoldForRestore(string message)
  {
    if (!Active || _halt != null) return;
    foreach (var stage in ActiveOrder)
    {
      if (_done.Contains(stage)) continue;
      _halt = new RoundHalt(stage, message);
      return;
    }
  }

  internal bool IsDone(RoundStage stage) => _done.Contains(stage);

  /// <summary>
  /// The first unfinished stage that has work, in round order; null when the
  /// round is complete (everything left is done or empty) OR while the round is
  /// HALTED (never offer a stage past a corpse - the deck renders the halt banner
  /// and a Resume, not the next fire button). Skipped-empty stages are NOT marked
  /// done - if work appears (a pinch flags reprices), the cursor picks the stage
  /// up on its way through.
  /// </summary>
  internal RoundStage? Next(Func<RoundStage, bool> hasWork)
  {
    if (_halt != null) return null;
    foreach (var stage in ActiveOrder)
      if (!_done.Contains(stage) && hasWork(stage))
        return stage;
    return null;
  }

  /// <summary>
  /// Location-aware stage offer: returns the linear <see cref="Next"/> stage when its
  /// place is satisfied; otherwise offers an unfinished armed stage whose place is already
  /// satisfied at the player's location (opportunistic), or falls back to the linear stage
  /// to prompt travel. Always offers rather than firing automatically.
  /// </summary>
  internal RoundOffer? Offer(Func<RoundStage, bool> hasWork, Func<RoundStage, bool> locationSatisfied)
  {
    // Halted or complete: Next already answers null, and neither state has a
    // stage to offer - the deck renders the halt banner or the done line.
    if (Next(hasWork) is not RoundStage cursor) return null;

    if (locationSatisfied(cursor)) return new RoundOffer(cursor, Opportunistic: false);

    foreach (var stage in ActiveOrder)
    {
      if (stage == cursor) continue;
      if (_done.Contains(stage) || !hasWork(stage)) continue;
      if (locationSatisfied(stage)) return new RoundOffer(stage, Opportunistic: true);
    }

    return new RoundOffer(cursor, Opportunistic: false);
  }

  /// <summary>Snapshot the held place for persistence.</summary>
  internal RoundState Export() => new()
  {
    Active = Active,
    Mode = Mode,
    Done = _done.ToList(),
    HaltStage = _halt?.Stage,
    HaltMessage = _halt?.Message,
    StartedAtUnix = StartedAt?.ToUnixTimeSeconds() ?? 0,
    RunId = RunId,
    ReLookPending = ReLookArmed,
  };

  /// <summary>
  /// Rehydrates the held cursor from persisted state after the caller performs
  /// <see cref="IsStale"/>. Marks or halts belonging to stages outside
  /// <see cref="ActiveOrder"/> are discarded so obsolete stage values cannot stall a round.
  /// </summary>
  internal void Restore(RoundState state)
  {
    Active = state.Active;
    Mode = state.Mode == RoundMode.RepriceListings ? RoundMode.RepriceListings : RoundMode.FullRound;
    var order = ActiveOrder;
    _done.Clear();
    foreach (var stage in state.Done)
      if (Array.IndexOf(order, stage) >= 0)
        _done.Add(stage);
    // Discard halts on obsolete stage IDs so they cannot stall a restored round.
    _halt = state.HaltStage is RoundStage hs && Array.IndexOf(order, hs) >= 0
      ? new RoundHalt(hs, state.HaltMessage ?? "")
      : null;
    StartedAt = state.StartedAtUnix > 0
      ? DateTimeOffset.FromUnixTimeSeconds(state.StartedAtUnix)
      : null;
    // Preserve round_runs identity across reload so transcript and cache rows keep one lineage.
    RunId = state.RunId;
    // Preserve pending Re-Look across reload so walking to the bell does not drop it.
    ReLookArmed = state.ReLookPending;
  }

  /// <summary>
  /// A restored round older than the ceiling is history, not a round - retire it
  /// loudly instead of trusting a stale world (spec staleness guard, deliberately
  /// dumb: one timestamp vs one ceiling, no cleverer logic). Pure decision; the
  /// shell supplies the wall clock and the config ceiling.
  /// </summary>
  internal static bool IsStale(DateTimeOffset startedAt, DateTimeOffset now, TimeSpan ceiling)
    => now - startedAt > ceiling;
}
