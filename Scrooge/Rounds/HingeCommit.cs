using Scrooge.Board;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Rounds;

/// <summary>
/// Holds the four-set commit snapshots taken when the player presses Continue, the admission
/// filter applied when composing each act stage, the per-arrival hold log, and the Round's
/// own produced-variants exception.
///
/// <para>Row sets are passed as parameters rather than scanned here so the counts shown at
/// Review and the sets spent by execution come from the same derivation.</para>
/// </summary>
internal sealed class HingeCommit
{
  /// <summary>
  /// Whether the Round's Review hinge has committed. Injected from Round state so uncommitted
  /// (no filter) remains distinct from committed-with-null-snapshot (fail closed).
  /// </summary>
  private readonly Func<bool> _hingeCommitted;

  /// <summary>The bank this Round's melt yields are read from; null while storage is down.</summary>
  private readonly Func<DesynthYieldStore?> _yieldStore;

  /// <summary>Injected plugin debug and warning loggers for test isolation.</summary>
  private readonly Action<string> _logDebug;
  private readonly Action<string> _logWarning;

  internal HingeCommit(Func<bool> hingeCommitted, Func<DesynthYieldStore?> yieldStore,
    Action<string> logDebug, Action<string> logWarning)
  {
    _hingeCommitted = hingeCommitted;
    _yieldStore = yieldStore;
    _logDebug = logDebug;
    _logWarning = logWarning;
  }

  /// <summary>
  /// Gate-joiner variants captured when Continue was pressed, or null when no snapshot is held.
  /// Committed-with-null fails closed so nothing unvouched is admitted.
  /// </summary>
  private HashSet<BellVariant>? _committedGateRows;

  /// <summary>
  /// Routed bag-gear variants captured at Continue. Because the bell run rescans bags on
  /// execution, this snapshot holds post-Continue gear arrivals until the next Round.
  /// </summary>
  private HashSet<BellVariant>? _committedRoutedRows;

  /// <summary>
  /// Desynth-pile variants captured at Continue, preventing gear acquired after Continue from
  /// entering the salvage selection without a Review pass.
  /// </summary>
  private HashSet<BellVariant>? _committedMeltRows;

  /// <summary>
  /// GC turn-in variants captured at Continue, holding post-Continue gear out of Expert
  /// Delivery until the next Round.
  /// </summary>
  private HashSet<BellVariant>? _committedChurnRows;

  /// <summary>
  /// Per-half memory of already-logged held variants so debug hold messages emit once per
  /// arrival rather than every frame.
  /// </summary>
  private readonly Dictionary<string, HashSet<BellVariant>> _notedHolds = [];

  /// <summary>
  /// Every variant this Round's melts produced - the one declared exception to the
  /// snapshot. Re-read from the bank on each melt completion and on a restore, never
  /// per frame; empty is the ordinary state on a night with no melt.
  /// </summary>
  private HashSet<BellVariant> _roundYieldVariants = [];

  /// <summary>
  /// Variants produced by this Round's coffer rider, admitted at the bell alongside melt yields
  /// because the rider belongs to the sanctioned Desynth stage. Kept in memory only so a
  /// mid-Round reload fails closed and holds unrecorded arrivals for the next Round.
  /// </summary>
  private readonly HashSet<BellVariant> _roundCofferVariants = [];

  /// <summary>The <c>desynth_runs.id</c> of every melt this Round fired - the yields' join key, persisted with the cursor.</summary>
  private readonly List<long> _meltRunIds = [];

  // ==========================================================================
  // The commit
  // ==========================================================================

  /// <summary>
  /// Captures all four commit snapshots together from Continue and nowhere else.
  ///
  /// <para>Expects already-composed, confidence-cleared sets matching the counts shown at Review,
  /// and runs before Review is marked done so admission reads the uncommitted world.</para>
  /// </summary>
  internal void CommitTheHinge(
    IEnumerable<ListableItem> gateJoiners,
    IEnumerable<RoutedItem> routedRows,
    IEnumerable<RoutedItem> meltRows,
    IEnumerable<RoutedItem> churnRows)
  {
    _committedGateRows = gateJoiners.Select(r => new BellVariant(r.ItemId, r.IsHq)).ToHashSet();
    _committedRoutedRows = Variants(routedRows);
    _committedMeltRows = Variants(meltRows);
    _committedChurnRows = Variants(churnRows);
  }

  /// <summary>One set's variants, deduplicated - two slots of one mat are one variant to the admission rule, which admits by variant and brings every slot with it.</summary>
  private static HashSet<BellVariant> Variants(IEnumerable<RoutedItem> rows)
    => rows.Select(r => new BellVariant(r.ItemId, r.IsHq)).ToHashSet();

  /// <summary>
  /// Clears all four commit snapshots to null (fail-closed) when Re-scan rewinds the Round
  /// past Review, and resets hold-log memory so arrivals report again after the next Continue.
  /// </summary>
  internal void DiscardTheCommit()
  {
    _committedGateRows = null;
    _committedRoutedRows = null;
    _committedMeltRows = null;
    _committedChurnRows = null;
    // Forget logged holds alongside the snapshot so arrivals under a future commit log once.
    _notedHolds.Clear();
  }

  // ==========================================================================
  // The admission
  // ==========================================================================

  /// <summary>
  /// Filters gate joiners after Continue against the captured gate snapshot plus variants produced
  /// by this Round's melt and coffer rider; uncommitted Rounds admit all rows.
  /// </summary>
  internal List<ListableItem> AdmitGate(List<ListableItem> joined)
  {
    if (!_hingeCommitted()) return joined;

    var admitted = BellCommit.Admit(
      joined.Select(r => (r, new BellVariant(r.ItemId, r.IsHq))),
      hingeCommitted: true, _committedGateRows, RoundProducedVariants(), out var held);

    NoteHolds("gate", held);
    return admitted;
  }

  /// <summary>Filters routed bell rows against the routed commit snapshot via <see cref="AdmitAgainst"/>.</summary>
  internal List<RoutedItem> AdmitRouted(List<RoutedItem> rows)
    => AdmitAgainst(rows, _committedRoutedRows, "routed");

  /// <summary>Filters desynth pile rows against the melt commit snapshot so preview, counts, and salvage selection agree.</summary>
  internal List<RoutedItem> AdmitMelt(List<RoutedItem> rows)
    => AdmitAgainst(rows, _committedMeltRows, "melt");

  /// <summary>Filters GC turn-in rows against the turn-in commit snapshot so counts, wallet checks, and execution agree.</summary>
  internal List<RoutedItem> AdmitChurn(List<RoutedItem> rows)
    => AdmitAgainst(rows, _committedChurnRows, "turn-in");

  /// <summary>
  /// Shared admission filter for <see cref="RoutedItem"/> sets. Outside an active post-Continue
  /// Round every row passes; afterward only snapshotted variants and <see cref="RoundProducedVariants"/>
  /// are admitted. Passing produced variants uniformly avoids hardcoding router scope here.
  /// </summary>
  private List<RoutedItem> AdmitAgainst(
    List<RoutedItem> rows, IReadOnlySet<BellVariant>? committed, string half)
  {
    if (!_hingeCommitted()) return rows;

    var admitted = BellCommit.Admit(
      rows.Select(r => (r, new BellVariant(r.ItemId, r.IsHq))),
      hingeCommitted: true, committed, RoundProducedVariants(), out var held);

    NoteHolds(half, held);
    return admitted;
  }

  /// <summary>
  /// Logs newly held variants at debug level once per arrival per half rather than per draw frame,
  /// forgetting variants once they leave the held set so a subsequent Re-scan reports them again.
  /// </summary>
  private void NoteHolds(string half, List<BellVariant> held)
  {
    if (!_notedHolds.TryGetValue(half, out var already))
      _notedHolds[half] = already = [];

    foreach (var v in held)
      if (already.Add(v))
        _logDebug($"[Bell] {half} row {v.ItemId}{(v.IsHq ? " HQ" : "")} arrived after the hinge - held for next round");

    already.IntersectWith(held);
  }

  // ==========================================================================
  // The Round's own exception
  // ==========================================================================

  /// <summary>
  /// Did THIS Round's own melt runs yield this variant? The one provenance the round can
  /// show a receipt for - every other road into the bags is unrecorded, and the surfaces
  /// that ask refuse to guess which one it was. Narrower than
  /// <see cref="RoundProducedVariants"/> on purpose: the coffer rider's pulls are an
  /// admission exception, not a melt.
  /// </summary>
  internal bool FromRoundMelt(uint itemId, bool isHq)
    => _roundYieldVariants.Contains(new BellVariant(itemId, isHq));

  /// <summary>The one exception set the admission reads: everything this Round's own
  /// sanctioned stage produced, melt yields and coffer pulls alike.</summary>
  internal HashSet<BellVariant> RoundProducedVariants()
    => _roundCofferVariants.Count == 0
      ? _roundYieldVariants
      : [.. _roundYieldVariants, .. _roundCofferVariants];

  /// <summary>
  /// This Round's own melt just ended, so its run id joins the set the bell may admit
  /// yields from. Answers whether the id was new - the caller re-reads the yields and
  /// persists on a yes, and a repeat completion is not a second melt.
  /// </summary>
  internal bool NoteMeltRun(long runId)
  {
    if (_meltRunIds.Contains(runId)) return false;
    _meltRunIds.Add(runId);
    RefreshRoundYields();
    return true;
  }

  /// <summary>The coffer rider's gains, banked into the exception before the re-read that first sees them.</summary>
  internal void NoteCofferGain(uint itemId, bool isHq)
    => _roundCofferVariants.Add(new BellVariant(itemId, isHq));

  /// <summary>
  /// Re-reads this Round's melt yields from the bank. Cheap and indexed
  /// (<c>ix_desynth_yields_run</c>); called when a melt completes and when a Round is
  /// restored, so the set is current whenever the bell composes. Storage down reads as
  /// EMPTY, which holds the yields back rather than admitting them - fail closed, in
  /// the direction that costs a Round rather than a wrong listing.
  /// </summary>
  internal void RefreshRoundYields()
  {
    if (_meltRunIds.Count == 0 || _yieldStore() is not { } store)
    {
      _roundYieldVariants = [];
      return;
    }

    try
    {
      _roundYieldVariants = store.YieldVariantsForRuns(_meltRunIds)
        .Select(v => new BellVariant(v.ItemId, v.IsHq))
        .ToHashSet();
    }
    catch (Exception ex)
    {
      _logWarning($"[Round] Couldn't read this round's melt yields: {ex.Message}");
      _roundYieldVariants = [];
    }
  }

  /// <summary>Everything a Round's ending or beginning forgets: the snapshot, its melts, and what they made.</summary>
  internal void ClearForRound()
  {
    DiscardTheCommit();
    _meltRunIds.Clear();
    _roundYieldVariants = [];
    _roundCofferVariants.Clear();
  }

  // ==========================================================================
  // The wire
  // ==========================================================================

  /// <summary>
  /// Writes the four commit snapshots and melt run IDs onto persisted Round state; owned outside
  /// <see cref="RoundPlan"/> because snapshots belong to the board rather than the cursor.
  /// </summary>
  internal void WriteTo(RoundState state)
  {
    state.CommittedGateRows = Wire(_committedGateRows);
    state.CommittedRoutedRows = Wire(_committedRoutedRows);
    state.CommittedMeltRows = Wire(_committedMeltRows);
    state.CommittedChurnRows = Wire(_committedChurnRows);
    state.MeltRunIds = [.. _meltRunIds];
  }

  /// <summary>
  /// Restores the four commit snapshots and melt run IDs from persisted Round state. Empty wire
  /// lists restore as null (fail-closed) when Review is already marked done.
  /// </summary>
  internal void Restore(RoundState saved)
  {
    _committedGateRows = FromWire(saved.CommittedGateRows);
    _committedRoutedRows = FromWire(saved.CommittedRoutedRows);
    _committedMeltRows = FromWire(saved.CommittedMeltRows);
    _committedChurnRows = FromWire(saved.CommittedChurnRows);
    _meltRunIds.Clear();
    _meltRunIds.AddRange(saved.MeltRunIds);
    RefreshRoundYields();
  }

  /// <summary>One snapshot, on the wire. Null becomes an empty list - see the note on <see cref="RoundState.CommittedRoutedRows"/> for why that loses nothing.</summary>
  private static List<long> Wire(HashSet<BellVariant>? snapshot)
    => snapshot is null ? [] : snapshot.Select(BellCommit.Encode).ToList();

  /// <summary>
  /// Decodes one snapshot from persisted state, collapsing empty lists to null so missing or
  /// empty snapshots fail closed past Review (an empty commit admits only Round-produced variants).
  /// </summary>
  private static HashSet<BellVariant>? FromWire(List<long>? encoded)
    => encoded is { Count: > 0 } rows ? rows.Select(BellCommit.Decode).ToHashSet() : null;
}
