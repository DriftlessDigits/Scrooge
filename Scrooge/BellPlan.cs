using System.Collections.Generic;

namespace Scrooge;

/// <summary>One bag variant - the identity the bell dedupes on (HQ is a slot flag).</summary>
internal readonly record struct BellVariant(uint ItemId, bool IsHq);

/// <summary>Why a gate-sourced candidate did or did not join the bell.</summary>
internal enum BellExclusion
{
  /// <summary>It joins the bell run.</summary>
  Joins,
  /// <summary>The routing brain evaluated this variant - its verdict governs, not the gate.</summary>
  RouterOwns,
  /// <summary>The listing gate advised a better exit (desynth / GC).</summary>
  Gated,
  /// <summary>A Venture Coffer - the rider's input, never a listing.</summary>
  RiderOwns,
}

/// <summary>
/// Breakdown of all work scheduled at the bell stage across listing, vendoring, repricing,
/// and pulling. <paramref name="Reprice"/> and <paramref name="Pull"/> execute via the
/// standing batch rather than the Hawk listing run, but are included here so the bell
/// tally matches everything performed at the retainer bell.
/// </summary>
internal readonly record struct BellTally(
  int RoutedList, int RoutedVendor, int GateList, int GateVendor,
  int Reprice = 0, int Pull = 0)
{
  /// <summary>New listings the Hawk run posts (routed gear + gate joiners).</summary>
  internal int ListCount => RoutedList + GateList;

  /// <summary>Bag rows the Hawk run vendors on the way past.</summary>
  internal int VendorCount => RoutedVendor + GateVendor;

  /// <summary>Standing listings the triage executor pulls back and vendors.</summary>
  internal int PullCount => Pull;

  /// <summary>Standing listings the triage executor reprices at their own retainer.</summary>
  internal int RepriceCount => Reprice;

  internal int Total => ListCount + VendorCount + Reprice + Pull;

  /// <summary>
  /// "4 list + 2 reprice + 1 vendor" - the sentence the confirm button ends with.
  /// Only the verbs that have rows are named: a bell that lists and nothing else
  /// should not read as though it is about to reprice zero things.
  /// </summary>
  internal string Breakdown
  {
    get
    {
      var parts = new List<string>();
      if (ListCount > 0) parts.Add($"{ListCount} list");
      if (Reprice > 0) parts.Add($"{Reprice} reprice");
      if (VendorCount + Pull > 0) parts.Add($"{VendorCount + Pull} vendor");
      return parts.Count > 0 ? string.Join(" + ", parts) : "nothing";
    }
  }
}

/// <summary>
/// Pure composition seam between the gear router and the Hawk listing gate for the bell
/// stage. The bell includes any tradeable, marketable bag items (including melt yields and
/// coffer unlocks) unless the router already evaluated that variant.
///
/// <para><b>Precedence rule:</b> if the router evaluated a variant, the router owns it
/// regardless of whether it was staged, held for review, or excluded. The listing gate only
/// supplies non-routed items so held or excluded gear cannot bypass the router.</para>
/// </summary>
internal static class BellPlan
{
  /// <summary>
  /// One gate candidate's fate. <paramref name="routerJurisdiction"/> is every
  /// variant the routing brain evaluated this refresh - staged or not, excluded
  /// or not. Order matters: jurisdiction is checked FIRST, so a gear row the
  /// router is still asking about can never fall through to the gate's silence.
  /// </summary>
  internal static BellExclusion Judge(BellVariant key, bool gated,
    IReadOnlySet<BellVariant> routerJurisdiction)
  {
    // A coffer is the rider's input, not a row: the bell opens it and lists what
    // came out. Belt-and-braces (the game marks it untradeable, so the gate scan
    // should never offer it) - but the one case where this matters is the one
    // where it would be worst, a disarmed rider quietly listing sealed coffers.
    if (CofferLogic.IsVentureCoffer(key.ItemId)) return BellExclusion.RiderOwns;
    if (routerJurisdiction.Contains(key)) return BellExclusion.RouterOwns;
    if (gated) return BellExclusion.Gated;
    return BellExclusion.Joins;
  }

  /// <summary>
  /// Filters the gate's candidates down to the rows that join the bell. Keeps
  /// per-slot rows intact (two stacks of the same mat are two listings); the
  /// jurisdiction check is by VARIANT, so a gear variant the router owns takes
  /// all of its slots with it.
  /// </summary>
  internal static List<T> Join<T>(
    IEnumerable<(T Row, BellVariant Key, bool Gated)> candidates,
    IReadOnlySet<BellVariant> routerJurisdiction)
  {
    var joined = new List<T>();
    foreach (var c in candidates)
      if (Judge(c.Key, c.Gated, routerJurisdiction) == BellExclusion.Joins)
        joined.Add(c.Row);
    return joined;
  }

  /// <summary>
  /// Returns true when the bell stage has work across listing, vendoring, repricing, or
  /// pulling rows. Unopened coffers are handled at the front of the melt stage instead;
  /// see <see cref="MeltHasWork"/>.
  /// </summary>
  internal static bool HasWork(BellTally tally) => tally.Total > 0;

  /// <summary>
  /// Returns true when the melt stage has work: either queued melt rows or unopened coffers
  /// when the coffer rider is armed. Unopened coffers arm the melt stage so a 0-row melt
  /// still opens coffers before the bell composes its rows.
  /// </summary>
  internal static bool MeltHasWork(int meltRows, int coffersInBags, bool riderArmed)
    => meltRows > 0 || (riderArmed && coffersInBags > 0);
}

/// <summary>
/// Advisory tracking free sell slots across the retainer fleet, updated passively whenever
/// the retainer roster is read. Exposed on the launch preview when capacity may be tight
/// without blocking execution.
/// </summary>
internal static class FleetCapacity
{
  /// <summary>Free sell slots across the fleet at the last roster read. Null = never observed.</summary>
  internal static int? FreeSlots { get; private set; }

  /// <summary>When the roster was last read (unix seconds).</summary>
  internal static long ObservedAtUnix { get; private set; }

  /// <summary>Bank a roster read. Called wherever the bell roster is already in hand.</summary>
  internal static void Observe(int freeSlots, long nowUnix)
  {
    FreeSlots = freeSlots;
    ObservedAtUnix = nowUnix;
  }

  /// <summary>Plugin teardown - a stale observation must not survive into a new session's launch strip.</summary>
  internal static void Reset()
  {
    FreeSlots = null;
    ObservedAtUnix = 0;
  }

  /// <summary>
  /// Formats the launch strip capacity line, or null when no listings are staged or no
  /// roster has been observed. <c>Tight</c> is true when staged listings exceed free slots;
  /// this is advisory only and never blocks launch because the Hawk run handles a full
  /// fleet gracefully at the bell.
  /// </summary>
  internal static (string Text, bool Tight)? Advisory(int stagedListings, int? freeSlots, long? observedAgeSeconds)
  {
    if (stagedListings <= 0 || freeSlots is not int free) return null;

    var seen = observedAgeSeconds is long age
      ? $" (seen {Durations.Elapsed(age)} ago)"
      : "";
    return free < stagedListings
      ? ($"hawk wants to list {stagedListings} - fleet has {free} slot{(free == 1 ? "" : "s")} free{seen}", true)
      : ($"hawk wants to list {stagedListings} - {free} slots free across the fleet{seen}", false);
  }
}

/// <summary>
/// Completion outcomes for the bell listing run when it finishes on its own terms (either the
/// queue drained or every sell list filled to 20/20). Both are valid completions so the Round
/// advances normally to subsequent stages such as turn-in.
///
/// <para>The two endings differ in <see cref="FullyObserved"/> (true only when the full bag
/// queue drained, allowing inventory-scope flag cleanup; false when <see cref="RunLifecycle.HawkRoundInputs"/>
/// must leave flags open) and <see cref="Unlisted"/> (naming any items left behind when
/// slots filled). Hard failures (unreadable roster, closed retainer, timeouts) abort
/// separately.</para>
///
/// <para>Both endings report <c>RunFlow.ReportDone</c>; door refusals are handled by
/// <see cref="BellRoad.Ending"/>.</para>
/// </summary>
/// <param name="FullyObserved">Whether every item in the run's bag was worked.</param>
/// <param name="Unlisted">The one sentence naming the items left in the bag, or null when none were.</param>
internal readonly record struct BellEnding(bool FullyObserved, string? Unlisted)
{
  /// <summary>The queue drained: every item was listed, vendored or held.</summary>
  internal static BellEnding Drained => new(true, null);

  /// <summary>
  /// Every sell list is full (20/20) with items still queued, in queue order: the
  /// <paramref name="unlisted"/> ones needed a sell slot; the <paramref name="unvendored"/>
  /// ones were routed to the vendor, needed no slot, and were left only because the bell
  /// ended. All of them stay in the bag for the next Round, or for a cleared slot and Resume.
  /// </summary>
  internal static BellEnding FleetFull(IReadOnlyList<string> unlisted, IReadOnlyList<string> unvendored)
    => new(false, Sentence(unlisted, unvendored));

  /// <summary>
  /// "3 items left unlisted, every sell list is full (20/20): A, B, C; 1 vendor-routed
  /// item left unsold, the bell ended before vendoring it: D" - each half only when it
  /// has items, the wall named either way.
  /// </summary>
  private static string Sentence(IReadOnlyList<string> unlisted, IReadOnlyList<string> unvendored)
  {
    const string wall = "every sell list is full (20/20)";
    var head = unlisted.Count == 0 ? wall
      : $"{Count(unlisted.Count, "item")} left unlisted, {wall}: {string.Join(", ", unlisted)}";
    if (unvendored.Count == 0) return head;
    var them = unvendored.Count == 1 ? "it" : "them";
    return $"{head}; {Count(unvendored.Count, "vendor-routed item")} left unsold, "
      + $"the bell ended before vendoring {them}: {string.Join(", ", unvendored)}";
  }

  private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";
}
