using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>Why a checked row is queued in the Desynth preview.</summary>
internal enum DesynthReason
{
  /// <summary>Scrooge routed it to Desynth because its yield beats the other exits.</summary>
  Yield,

  /// <summary>Scrooge routed it to Desynth as a skill-up piece.</summary>
  Skillup,

  /// <summary>Overridden to Desynth by the player in Review or checked manually in the preview.</summary>
  YourCall,
}

/// <summary>Honest breakdown counts across all currently checked rows of the Desynth preview.</summary>
internal readonly record struct DesynthBreakdown(int Queued, int Yield, int Skillup, int YourCall)
{
  /// <summary>Formats the summary header, e.g. "27 queued for desynth: 19 yield, 7 skill-ups, 1 your call".</summary>
  internal string HeaderText()
  {
    if (Queued <= 0) return "0 queued for desynth";
    var parts = new List<string>(3);
    if (Yield > 0) parts.Add($"{Yield} yield");
    if (Skillup > 0) parts.Add(Skillup == 1 ? "1 skill-up" : $"{Skillup} skill-ups");
    if (YourCall > 0) parts.Add($"{YourCall} your call");
    return parts.Count > 0
      ? $"{Queued} queued for desynth: {string.Join(", ", parts)}"
      : $"{Queued} queued for desynth";
  }
}

/// <summary>Pure sorting, column visibility, and breakdown rules for the Desynth preview (Dalamud-free, test-linked).</summary>
internal static class DesynthPreviewPlan
{
  /// <summary>
  /// Partitions <paramref name="items"/> into checked indices first, followed by unchecked indices,
  /// preserving relative order within each section.
  /// </summary>
  internal static (List<int> CheckedIndices, List<int> UncheckedIndices) PartitionIndices(
    IReadOnlyList<DesynthItem> items)
  {
    var checkedIdx = new List<int>(items.Count);
    var uncheckedIdx = new List<int>(items.Count);
    for (var i = 0; i < items.Count; i++)
    {
      if (items[i].Selected) checkedIdx.Add(i);
      else uncheckedIdx.Add(i);
    }
    return (checkedIdx, uncheckedIdx);
  }

  /// <summary>True only when at least one row carries a flag (<see cref="DesynthItem.IsProtected"/> or <see cref="DesynthItem.Hidden"/>).</summary>
  internal static bool ShowFlagsColumn(IReadOnlyList<DesynthItem> items)
    => items.Any(it => it.IsProtected || it.Hidden);

  /// <summary>Counts queued yield, skill-up, and player-selected rows across checked items.</summary>
  internal static DesynthBreakdown Breakdown(
    IReadOnlyList<DesynthItem> items,
    IReadOnlyDictionary<(uint ItemId, bool IsHq), DesynthReason> queuedReasons)
  {
    var queued = 0;
    var yield = 0;
    var skillup = 0;
    var yourCall = 0;
    foreach (var it in items)
    {
      if (!it.Selected) continue;
      queued++;
      if (!queuedReasons.TryGetValue((it.ItemId, it.IsHq), out var reason))
        reason = DesynthReason.YourCall;
      switch (reason)
      {
        case DesynthReason.Yield: yield++; break;
        case DesynthReason.Skillup: skillup++; break;
        default: yourCall++; break;
      }
    }
    return new DesynthBreakdown(queued, yield, skillup, yourCall);
  }
}
