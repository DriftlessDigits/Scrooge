using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// One confirmed turn-in-pile item: item ID, quality, name, and sheet seal reward
/// (read at queue time). Dalamud-free so <see cref="IActor"/> can reference it directly.
/// </summary>
internal sealed record GcTurnInItem(uint ItemId, bool IsHq, string Name, int SealReward);

/// <summary>Result of scanning displayed Expert Delivery rows for the next deliverable item.</summary>
internal readonly record struct GcDeliveryPick(int Index, GcTurnInItem? Item, bool SawOverflow);

/// <summary>
/// Pure top-down Expert Delivery row selector. Picks the first approved displayed item that
/// fits under the remaining seal cap, walking past heavier items that would overflow so
/// smaller approved rows pack up to the cap before pausing.
/// </summary>
internal static class GcTurnInSelection
{
  /// <summary>
  /// Whether at least one displayed row matches an approved, non-passed-over checklist entry.
  /// </summary>
  internal static bool HasApprovedRow(
    IReadOnlyList<uint> displayedItemIds,
    IReadOnlyDictionary<uint, List<GcTurnInItem>> approved,
    IReadOnlySet<uint> passedOver)
  {
    for (var i = 0; i < displayedItemIds.Count; i++)
    {
      var id = displayedItemIds[i];
      if (passedOver.Contains(id)) continue;
      if (approved.TryGetValue(id, out var list) && list.Count > 0)
        return true;
    }
    return false;
  }

  /// <summary>
  /// Whether an approved HQ checklist entry fits under <paramref name="sealsMax"/> from
  /// <paramref name="sealsCurrent"/> before confirming an HQ delivery prompt.
  /// </summary>
  internal static bool FitsHqConfirm(GcTurnInItem? approvedHq, uint sealsCurrent, uint sealsMax)
    => approvedHq != null && sealsCurrent + (uint)approvedHq.SealReward <= sealsMax;

  /// <summary>
  /// Walks <paramref name="displayedItemIds"/> top-down and returns the first approved item
  /// not in <paramref name="passedOver"/> whose reward fits within <paramref name="sealsMax"/>.
  /// </summary>
  internal static GcDeliveryPick PickNextFitting(
    IReadOnlyList<uint> displayedItemIds,
    IReadOnlyDictionary<uint, List<GcTurnInItem>> approved,
    IReadOnlySet<uint> passedOver,
    uint sealsCurrent,
    uint sealsMax)
  {
    var sawOverflow = false;
    for (var i = 0; i < displayedItemIds.Count; i++)
    {
      var id = displayedItemIds[i];
      if (passedOver.Contains(id)) continue;
      if (!approved.TryGetValue(id, out var list) || list.Count == 0) continue;

      // NQ-preferred candidate: an un-confirmed delivery is an NQ trade, so tick NQ
      // entries first and let the HQ confirm identify HQ rows.
      var candidate = list.Find(e => !e.IsHq) ?? list[0];
      if (sealsCurrent + (uint)candidate.SealReward > sealsMax)
      {
        sawOverflow = true;
        continue;
      }

      return new GcDeliveryPick(i, candidate, SawOverflow: false);
    }

    return new GcDeliveryPick(-1, null, sawOverflow);
  }
}
