using ECommons.DalamudServices;
using System;

namespace Scrooge.Rounds;

/// <summary>
/// Round persistence, reload restore, stale-round retirement, legacy config key folding,
/// Look checkpointing, and banked run header/transcript lifecycle.
/// </summary>
internal sealed partial class RoundConductor
{
  /// <summary>The persisted round has been rehydrated (or retired) - done once,
  /// lazily, on the first deck draw OR the first run completion, whichever the
  /// session reaches first (both need every orchestrator constructed, and both
  /// can be the moment the round state first matters).</summary>
  private bool _roundRestored;

  /// <summary>
  /// A parked round was RETIRED at the door rather than restored - too old to trust
  /// (see <see cref="RestoreRound"/>). The idle screen says so; nothing else reads it,
  /// and nothing about the round's state depends on it.
  ///
  /// <para>Cleared when the next round starts, because the news is "the errand you
  /// left is gone" and a fresh errand answers it. Session-only and never persisted: a
  /// retirement is told once, to the player it happened to.</para>
  /// </summary>
  internal bool RetiredStaleRound { get; private set; }

  /// <summary>
  /// The restored/held round's Look time, for the resume line. Read on the ledger's
  /// refresh schedule and cached beside the fresh-decision count, never per frame.
  /// </summary>
  private DateTimeOffset? _lookDoneAt;

  internal DateTimeOffset? LookDoneAt => _lookDoneAt;

  /// <summary>How many of this run's banked decisions are still fresh - the resume line's first count.</summary>
  private int _cachedDecisionsThisRun;

  internal int CachedDecisionsThisRun => _cachedDecisionsThisRun;

  /// <summary>
  /// The Look half's checkpoint has been stamped for this round. Kept in memory so the
  /// stamp is attempted once per transition-storm rather than on every persist; the
  /// column's own <c>look_done_at IS NULL</c> guard is what actually makes it
  /// one-shot, so losing this flag to a reload costs nothing.
  /// </summary>
  private bool _lookDoneStamped;

  /// <summary>
  /// Writes the round's held cursor, commit snapshots, bag scope, and stage tallies to durable
  /// config on discrete transitions (never per frame) so reloads preserve Round progress.
  /// </summary>
  internal void PersistRound()
  {
    var state = _round.Export();
    // The commit rides with the cursor it belongs to. Written here rather than inside
    // RoundPlan.Export because it is a fact about the board, not about the cursor.
    Hinge.WriteTo(state);
    state.SkippedBagVariants = Scope.Export();
    state.StageTally = _flow.ExportTally();
    Plugin.Configuration.Round = state;
    Plugin.Configuration.Save();
  }

  /// <summary>
  /// Rehydrates the persisted round exactly once per session, lazily. Called from
  /// the deck's draw, the completion handler, and <see cref="Plugin.OpenRoundDoor"/>
  /// so a restored round is never missed before routing or run completion.
  /// </summary>
  internal void EnsureRoundRestored()
  {
    if (_roundRestored) return;
    _roundRestored = true;
    FoldLegacyRoundConfig();
    RestoreRound();
  }

  /// <summary>
  /// Migrates legacy Sweep config keys onto their Round equivalents once before restore reads
  /// them (see <see cref="LegacyRoundConfig"/>).
  /// </summary>
  private static void FoldLegacyRoundConfig()
  {
    var cfg = Plugin.Configuration;
    var (round, ceiling, logEnabled, migrated) = LegacyRoundConfig.Fold(
      cfg.Round, cfg.Sweep, cfg.RoundStalenessCeilingHours, cfg.SweepStalenessCeilingHours,
      cfg.EnableLedger, cfg.EnablePinchRunLog);
    if (!migrated) return;

    cfg.Round = round;
    cfg.RoundStalenessCeilingHours = ceiling;
    cfg.EnableLedger = logEnabled;
    cfg.Sweep = null;
    cfg.SweepStalenessCeilingHours = null;
    cfg.EnablePinchRunLog = null;
    cfg.Save();
  }

  /// <summary>
  /// Rehydrates a persisted in-progress round on first draw, unless it is too
  /// old to trust: a round past the staleness ceiling is retired, never restored
  /// onto a stale world. Raises <see cref="RetiredStaleRound"/> for the idle screen.
  /// </summary>
  private void RestoreRound()
  {
    var saved = Plugin.Configuration.Round;
    if (saved is null || !saved.Active)
    {
      // No round to restore - keep the most recent ended transcript readable across reload.
      RestoreEndedBook();
      return;
    }

    var ceiling = TimeSpan.FromHours(Math.Max(1, Plugin.Configuration.RoundStalenessCeilingHours));
    var startedAt = saved.StartedAtUnix > 0
      ? DateTimeOffset.FromUnixTimeSeconds(saved.StartedAtUnix)
      : (DateTimeOffset?)null;

    if (startedAt is null || RoundPlan.IsStale(startedAt.Value, Plugin.Clock.UtcNow, ceiling))
    {
      Scope.Clear();
      Plugin.Configuration.Round = null;
      Plugin.Configuration.Save();
      RetiredStaleRound = true;
      RestoreEndedBook();
      return;
    }

    _round.Restore(saved);
    Hinge.Restore(saved);
    Scope.Restore(saved.SkippedBagVariants);
    _flow.RestoreTally(saved.StageTally);
    // Fail-closed: hold on restore so a reload never auto-fires without a human Resume.
    _round.HoldForRestore(
      "Restored after a reload - this errand was mid-flight when the plugin went down. " +
      "Press Resume to pick it back up, or cancel it.");
    _lookDoneStamped = LookAlreadyStamped(_round.RunId);
    PersistRound();
    Plugin.Recorder.Begin(_round.RunId, Recording.RoundStartedBy.Restore, _round.Mode);
    RehydrateTranscript();
    RefreshResumeFacts();
    if (_round.Halted)
      Svc.Chat.Print("[Scrooge] A round from before the reload is holding in the Ledger - Resume when ready.");
  }

  /// <summary>
  /// Reads the restored round's banked transcript back into the run log. A round with
  /// no banked run, or a bank that will not answer, simply holds an empty book.
  /// </summary>
  private void RehydrateTranscript()
  {
    if (!Plugin.Configuration.EnableLedger)
    {
      Plugin.RunLog.HoldForRound(0);
      return;
    }

    var runId = _round.RunId;
    if (runId <= 0 || Plugin.RoundLogStore is not { } store)
    {
      Plugin.RunLog.HoldForRound(runId);
      return;
    }

    try
    {
      var banked = store.Read(runId);
      Plugin.RunLog.RehydrateForRound(runId, banked);
      if (banked.Count > 0)
        Svc.Log.Info($"[Round] Restored {banked.Count} transcript lines for run {runId}");
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Round] Couldn't read the banked transcript: {ex.Message}");
      Plugin.RunLog.HoldForRound(runId);
    }
  }

  /// <summary>
  /// Reads the most recent ended round's banked transcript back into the Ledger.
  /// Runs only from the no-active-round restore paths.
  /// </summary>
  private static void RestoreEndedBook()
  {
    if (!Plugin.Configuration.EnableLedger) return;
    if (Plugin.RoundLogStore is not { } store) return;
    try
    {
      var runId = store.LatestBankedRunId();
      if (runId <= 0) return;
      var banked = store.Read(runId);
      if (banked.Count == 0) return;
      Plugin.RunLog.ShowEndedBook(banked);
      Svc.Log.Info($"[Round] The last round's book ({banked.Count} lines, run {runId}) is back on the shelf");
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Round] Couldn't read the last round's book: {ex.Message}");
    }
  }

  /// <summary>Has this run's Look checkpoint already been stamped? Storage down reads as no.</summary>
  private static bool LookAlreadyStamped(long runId)
  {
    if (runId <= 0) return false;
    try { return Plugin.RoundLogStore?.GetRun(runId)?.LookDoneAt is not null; }
    catch { return false; }
  }

  /// <summary>
  /// Re-reads the two numbers the resume line quotes. Called from the ledger's own
  /// refresh so per-frame draw never issues a storage query.
  /// </summary>
  private void RefreshResumeFacts()
  {
    _lookDoneAt = null;
    _cachedDecisionsThisRun = 0;

    var runId = _round.RunId;
    if (runId <= 0) return;

    try
    {
      if (Plugin.RoundLogStore?.GetRun(runId)?.LookDoneAt is long stamped)
        _lookDoneAt = DateTimeOffset.FromUnixTimeSeconds(stamped);

      var cutoff = ReconFreshness.Cutoff(
        Plugin.Clock.UnixSeconds(), Plugin.Configuration.ReconFreshHours);
      _cachedDecisionsThisRun = GilStorage.CountFreshDecisionCacheForRun(runId, cutoff);
    }
    catch (Exception ex)
    {
      Svc.Log.Debug($"[Round] Resume facts unavailable: {ex.Message}");
    }
  }

  /// <summary>
  /// Stamps the Look checkpoint once Look-half stages mark done on completion and
  /// <see cref="RoundResume.LookComplete"/> confirms no Look work remains.
  /// </summary>
  private void StampLookDone()
  {
    if (_lookDoneStamped || !_round.Active || _round.RunId <= 0) return;
    if (_flow.Deck is not DeckState deck) return;
    if (!RoundResume.LookComplete(_round.IsDone, deck.HasWork)) return;

    _lookDoneStamped = true;
    try { Plugin.RoundLogStore?.StampLookDone(_round.RunId, Plugin.Clock.UnixSeconds()); }
    catch (Exception ex) { Svc.Log.Debug($"[Round] Couldn't stamp the Look checkpoint: {ex.Message}"); }
    RefreshResumeFacts();
  }

  /// <summary>
  /// Un-stamps the Look checkpoint for a Re-Look: clears the latch, banked column, and cached label.
  /// </summary>
  private void ClearLookDone()
  {
    _lookDoneStamped = false;
    _lookDoneAt = null;
    if (_round.RunId <= 0) return;
    try { Plugin.RoundLogStore?.ClearLookDone(_round.RunId); }
    catch (Exception ex) { Svc.Log.Debug($"[Round] Couldn't clear the Look checkpoint: {ex.Message}"); }
  }

  /// <summary>
  /// Snapshots the active round's completed stage tally into config for the idle screen,
  /// persisted by the teardown's subsequent <see cref="PersistRound"/> call.
  /// </summary>
  private void BankLastRoundTally()
  {
    if (!_round.Active) return;
    Plugin.Configuration.LastRound =
      LastRoundTally.From(_flow.StageTally, Plugin.Clock.UnixSeconds());
  }

  /// <summary>
  /// Opens a Round's banked run and retires all earlier open headers/transcripts.
  /// Returns 0 when storage is unavailable.
  /// </summary>
  private static long BeginBankedRun(DateTimeOffset startedAt)
  {
    var store = Plugin.RoundLogStore;
    if (store == null) return 0;

    try
    {
      var runId = store.StartRun(startedAt.ToUnixTimeSeconds());
      store.RetireAllExcept(runId, startedAt.ToUnixTimeSeconds());
      return runId;
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Round] Couldn't open a banked run - this round won't survive a reload: {ex.Message}");
      return 0;
    }
  }

  /// <summary>Stamps a banked run's ending. Quiet on failure - the next start evicts it anyway.</summary>
  private static void EndBankedRun(long runId)
  {
    if (runId <= 0) return;
    try { Plugin.RoundLogStore?.EndRun(runId, Plugin.Clock.UnixSeconds()); }
    catch (Exception ex) { Svc.Log.Debug($"[Round] Couldn't stamp the run's ending: {ex.Message}"); }
  }
}
