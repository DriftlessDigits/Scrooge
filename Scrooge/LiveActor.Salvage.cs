using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Scrooge;

/// <summary>
/// Live-only salvage window actions (<c>SalvageItemSelector</c>, <c>SelectYesno</c>,
/// <c>SalvageDialog</c>, and <c>SalvageResult</c>). Opens and filter writes live in
/// <see cref="ShowSalvage"/> and <see cref="SwitchSalvageCategory"/>; each click looks
/// up its ready window via <see cref="LiveGame.TryGetReadyWindow"/> and no-ops if absent.
/// </summary>
internal sealed partial class LiveActor
{
  /// <summary>
  /// Picks one item in the desynthesis list (SalvageItemSelector), which opens
  /// SalvageDialog for it. <paramref name="itemIndex"/> is the agent list's index (the
  /// Viewer's <see cref="GameReads.SalvageIndexOf"/>). No-op if the list is not ready.
  /// </summary>
  internal static unsafe void FireSelectorCallback(int itemIndex)
  {
    if (!LiveGame.TryGetReadyWindow("SalvageItemSelector", out var addon)) return;

    var values = stackalloc AtkValue[2];
    values[0] = new AtkValue { Type = AtkValueType.Int, Int = 12 };
    values[1] = new AtkValue { Type = AtkValueType.Int, Int = itemIndex };
    addon->FireCallback(2, values, true);
  }

  /// <summary>
  /// If a SelectYesno popup is open (typically the untradable/unique
  /// confirmation that fires after Confirm on SalvageDialog), click Yes.
  /// No-op if no popup is up. Int=0 = Yes per FFXIV addon convention.
  /// </summary>
  internal static unsafe void TryConfirmSelectYesno()
  {
    if (!LiveGame.TryGetReadyWindow("SelectYesno", out var addon)) return;

    var values = stackalloc AtkValue[1];
    values[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
    addon->FireCallback(1, values, true);
  }

  /// <summary>Clicks Confirm on SalvageDialog - the desynthesis itself. No-op if the dialog is not ready.</summary>
  internal static unsafe void FireSalvageDialogConfirm()
  {
    if (!LiveGame.TryGetReadyWindow("SalvageDialog", out var addon)) return;

    var values = stackalloc AtkValue[1];
    values[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 }; // 0 = confirm
    addon->FireCallback(1, values, true);
  }

  /// <summary>
  /// Clicks Retry on SalvageResult: dismisses the result and re-opens
  /// SalvageDialog with the same stack item (quantity decremented). Used to
  /// iterate a stack one act at a time without re-firing FireSelectorCallback.
  /// </summary>
  /// <remarks>Int=0 fires Retry to iterate consecutive items within the same stack.</remarks>
  internal static unsafe void FireRetryCallback()
  {
    if (!LiveGame.TryGetReadyWindow("SalvageResult", out var addon)) return;

    var values = stackalloc AtkValue[1];
    values[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
    addon->FireCallback(1, values, true);
  }

  /// <summary>Closes SalvageResult (it has no auto-dismiss). No-op if it is not ready.</summary>
  internal static unsafe void DismissSalvageResult()
  {
    if (!LiveGame.TryGetReadyWindow("SalvageResult", out var addon)) return;

    // SalvageResult requires explicit close (no auto-dismiss). Close(false)
    // fires the close-callback path equivalent to clicking Close.
    addon->Close(false);
  }
}
