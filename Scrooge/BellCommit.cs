using System.Collections.Generic;

namespace Scrooge;

/// <summary>Why a gate row did or did not make it into a committed Round's bell.</summary>
internal enum BellHold
{
  /// <summary>It rides.</summary>
  Admitted,
  /// <summary>It was in the bags when the human pressed Continue.</summary>
  InTheSnapshot,
  /// <summary>Not in the snapshot, but this Round's own melt produced it - the one declared exception.</summary>
  ThisRoundsYield,
  /// <summary>It arrived after the hinge. Not an error: it waits for the next Round, where recon reads it properly.</summary>
  ArrivedAfterTheHinge,
  /// <summary>The Round committed but its snapshot is gone. Fail closed - admit nothing the hinge cannot vouch for.</summary>
  SnapshotLost,
}

/// <summary>
/// Committed-Round admission gate for bell candidates: ensures the bell stage executes only
/// what the player reviewed and committed at the Review hinge.
///
/// <para><b>Invariant.</b> On Review Continue, the Round snapshots gate-joiner variants. At
/// bell time, a candidate is admitted only if it is in that snapshot or was produced by this
/// Round's own melt stage (since melt intentionally feeds the bell between Review and BellRun).
/// Items that arrive after Continue wait in the bags for the next Round's recon.</para>
///
/// <para><b>Uncommitted fallback.</b> Outside a Round, or when Review was skipped or deferred
/// without committing, no snapshot exists and candidates compose freely from the live bags.</para>
///
/// Pure and Dalamud-free (linked into the test project).
/// </summary>
internal static class BellCommit
{
  /// <summary>
  /// One variant as a single persisted number, in the HOUSE CONVENTION: HQ is the
  /// item id plus one million, which is how banned ids, always-vendor ids and the
  /// game's own context-menu ids have been written since the beginning. A second
  /// encoding for the same fact would be a second thing to get wrong, and every real
  /// item id is five digits.
  /// </summary>
  internal static long Encode(BellVariant v) => ItemVariant.Encode(v.ItemId, v.IsHq);

  /// <summary>The inverse. A code that is not a live item id decodes to a variant nothing matches, which is harmless: it simply never admits anything.</summary>
  internal static BellVariant Decode(long code)
  {
    var (itemId, isHq) = ItemVariant.Decode(code);
    return new BellVariant(itemId, isHq);
  }

  /// <summary>
  /// Evaluates admission for a single gate candidate.
  ///
  /// <para>When <paramref name="hingeCommitted"/> is true and <paramref name="committed"/>
  /// is null (missing snapshot), fails closed by admitting only <paramref name="roundYields"/>
  /// rather than guessing.</para>
  /// </summary>
  internal static BellHold Judge(
    BellVariant candidate,
    bool hingeCommitted,
    IReadOnlySet<BellVariant>? committed,
    IReadOnlySet<BellVariant> roundYields)
  {
    // No commit point: compose freely from the live bags.
    if (!hingeCommitted) return BellHold.Admitted;

    // The declared exception, asked FIRST so a yield rides even when the snapshot is
    // gone - the melt happened inside this Round under this Round's own press, and
    // that is a fact the bell can vouch for without the snapshot's help.
    if (roundYields.Contains(candidate)) return BellHold.ThisRoundsYield;

    if (committed is null) return BellHold.SnapshotLost;

    return committed.Contains(candidate)
      ? BellHold.InTheSnapshot
      : BellHold.ArrivedAfterTheHinge;
  }

  /// <summary>Did this fate put the row on the bell?</summary>
  internal static bool Rides(BellHold hold)
    => hold is BellHold.Admitted or BellHold.InTheSnapshot or BellHold.ThisRoundsYield;

  /// <summary>
  /// Filters gate candidates down to what a committed Round may actually spend, and
  /// hands back what it held so the caller can say so once, quietly. Per-SLOT rows are
  /// kept intact exactly as <see cref="BellPlan.Join"/> keeps them - two stacks of one
  /// mat are two listings - and the admission is by VARIANT, so a variant the hinge
  /// saw brings all of its slots with it.
  /// </summary>
  internal static List<T> Admit<T>(
    IEnumerable<(T Row, BellVariant Key)> candidates,
    bool hingeCommitted,
    IReadOnlySet<BellVariant>? committed,
    IReadOnlySet<BellVariant> roundYields,
    out List<BellVariant> held)
  {
    var admitted = new List<T>();
    var holdList = new List<BellVariant>();
    foreach (var c in candidates)
    {
      if (Rides(Judge(c.Key, hingeCommitted, committed, roundYields)))
        admitted.Add(c.Row);
      else if (!holdList.Contains(c.Key))
        holdList.Add(c.Key);
    }
    held = holdList;
    return admitted;
  }
}
