using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Pure core for the Venture Coffer rider. Coffers are hidden routable inventory whose
/// contents enter the bags before the bell composes its listing and vendor rows.
///
/// <para>Dalamud-free half containing coffer identity, the free-slot guard decision, and
/// per-open set-diff attribution so tests compile without game dependencies. Opening loops,
/// item-use calls, and run-log narration live in <see cref="CofferOrchestrator"/>.</para>
/// </summary>
internal static class CofferLogic
{
  /// <summary>
  /// Lumina Item sheet RowId 32161 ("Venture Coffer", retainer-venture reward coffer).
  /// </summary>
  internal const uint VentureCofferItemId = 32161;

  /// <summary>
  /// Shared free-slot floor for bag-filling runs (coffer opens and desynth runs) so
  /// unlocked or yielded items never risk hitting a full inventory.
  /// </summary>
  internal const int MinFreeInventorySlots = 5;

  /// <summary>
  /// Post-consumption grace window (ms) allowing a split inventory-add packet to land after
  /// the coffer stack drops before falling back to an unattributed narration line.
  /// </summary>
  internal const int YieldGraceAfterDropMs = 1500;

  /// <summary>
  /// Whether the per-open wait has settled: true once both the coffer stack dropped and a
  /// new bag yield appeared, once the post-drop grace window elapsed, or once the overall
  /// wait deadline elapsed.
  /// </summary>
  internal static bool WaitSettled(
    bool cofferDropped, bool yieldLanded, long nowMs, long deadlineMs, long? dropGraceDeadlineMs)
  {
    if (cofferDropped && yieldLanded) return true;
    if (dropGraceDeadlineMs is long grace && nowMs > grace) return true;
    return nowMs > deadlineMs;
  }

  /// <summary>The coffer detection predicate - the one identity the rider keys off.</summary>
  internal static bool IsVentureCoffer(uint itemId) => itemId == VentureCofferItemId;

  /// <summary>
  /// The free-slot guard's decision: safe to open a coffer only when free slots are
  /// at or above the floor. Pure so the threshold is pinned by a test, not by an
  /// eyeballed constant buried in the loop.
  /// </summary>
  internal static bool CanOpen(int freeSlots) => freeSlots >= MinFreeInventorySlots;

  /// <summary>
  /// Set-diff attribution: the items that newly APPEARED or grew between a
  /// before/after bag snapshot (keyed by item id + HQ, valued by total quantity).
  /// Only positive deltas count, and the coffer itself is excluded (its own stack
  /// shrinks by one on each open, a negative delta we never narrate). Used both
  /// per-open (attribute the one coffer's yield) and rider-wide (the end summary of
  /// everything that appeared during the run) - if a single open's diff comes back
  /// empty or ambiguous, the caller narrates honestly and leans on the wider diff.
  /// </summary>
  internal static List<CofferYield> NewItems(
    IReadOnlyDictionary<(uint ItemId, bool Hq), int> before,
    IReadOnlyDictionary<(uint ItemId, bool Hq), int> after)
  {
    var result = new List<CofferYield>();
    foreach (var kv in after)
    {
      if (IsVentureCoffer(kv.Key.ItemId)) continue;
      before.TryGetValue(kv.Key, out var was);
      var delta = kv.Value - was;
      if (delta > 0)
        result.Add(new CofferYield(kv.Key.ItemId, kv.Key.Hq, delta));
    }
    return result;
  }
}

/// <summary>One item unlocked from a coffer: its identity and how many appeared.</summary>
internal sealed record CofferYield(uint ItemId, bool IsHq, int Qty);
