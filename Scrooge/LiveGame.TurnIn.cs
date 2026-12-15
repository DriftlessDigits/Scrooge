using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Scrooge;

/// <summary>
/// Live-only Grand Company turn-in window readers (<c>GrandCompanySupplyList</c> and
/// <c>GrandCompanySupplyReward</c>). Corresponding clicks live in <c>LiveActor.TurnIn.cs</c>.
/// </summary>
internal sealed unsafe partial class LiveGame
{
  /// <summary>
  /// One row of the supply list's DISPLAYED item array, which hangs off the
  /// addon at +648 in display order - sorted and filtered exactly as the
  /// player sees it, and the index space the row-select callback expects.
  /// Layout per AutoRetainer's GCExpectEntry (production-proven).
  /// </summary>
  [StructLayout(LayoutKind.Explicit, Size = 152)]
  internal struct SupplyListEntry
  {
    /// <summary>The seals the row pays.</summary>
    [FieldOffset(120)] public uint Seals;

    /// <summary>The row's item id.</summary>
    [FieldOffset(132)] public uint ItemId;
  }

  /// <summary>
  /// The supply list's displayed rows, when the list is loaded. The displayed list
  /// REBUILDS after every delivery; while it reloads (AtkValues[0] is not 2) or its row
  /// array is not hung yet, this answers false - a reload is no answer, so the caller
  /// polls. The rows are the list's own memory, good for the step that read them.
  /// </summary>
  /// <param name="list">The GrandCompanySupplyList addon, found ready through the Viewer this step.</param>
  /// <param name="entries">Displayed rows (<c>AtkValues[6]</c> entries) in display order;
  /// negative or out-of-range counts exceeding <see cref="MaxSupplyRows"/> return empty without throwing.</param>
  internal static bool TryReadSupplyList(AtkUnitBase* list, out ReadOnlySpan<SupplyListEntry> entries)
  {
    entries = default;
    if (list->AtkValues[0].UInt != 2)
      return false;
    var rows = *(SupplyListEntry**)((nint)list + 648);
    if (rows == null)
      return false;

    var count = (int)list->AtkValues[6].UInt;
    if (count < 0 || count > MaxSupplyRows)
      return true;

    entries = new ReadOnlySpan<SupplyListEntry>(rows, count);
    return true;
  }

  /// <summary>
  /// The ceiling on the supply list's row count: more than every bag and armory
  /// slot the game has, so a count over it is a misread, not a list.
  /// </summary>
  private const int MaxSupplyRows = 1000;

  /// <summary>
  /// Scans the reward dialog's string AtkValues for the expected item name.
  /// Layout is unverified in this codebase, so the check is a containment
  /// scan over every string value - broad on purpose. If the name genuinely
  /// isn't anywhere in the dialog, we have the wrong dialog.
  /// </summary>
  internal static bool RewardDialogShows(AtkUnitBase* addon, string itemName)
  {
    for (var i = 0; i < addon->AtkValuesCount; i++)
    {
      var text = addon->AtkValues[i].GetValueAsString();
      if (!string.IsNullOrEmpty(text)
          && text.Contains(itemName, System.StringComparison.OrdinalIgnoreCase))
        return true;
    }
    return false;
  }

  /// <summary>Every non-empty string AtkValue of an addon, with its index - a mismatch's evidence.</summary>
  internal static List<(int Index, string Text)> AddonStrings(AtkUnitBase* addon)
  {
    var strings = new List<(int Index, string Text)>();
    for (var i = 0; i < addon->AtkValuesCount; i++)
    {
      var text = addon->AtkValues[i].GetValueAsString();
      if (!string.IsNullOrEmpty(text))
        strings.Add((i, text));
    }
    return strings;
  }
}
