using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Scrooge;

/// <summary>
/// Live-only Grand Company turn-in window actions (<c>GrandCompanySupplyList</c>,
/// <c>SelectYesno</c>, and <c>GrandCompanySupplyReward</c>). Corresponding reads live
/// in <c>LiveGame.TurnIn.cs</c>.
/// </summary>
internal sealed partial class LiveActor
{
  /// <summary>
  /// Selects one displayed row of the supply list, which pops the reward dialog. The
  /// trailing zero AtkValue matches the event signature the game expects.
  /// </summary>
  /// <param name="list">The GrandCompanySupplyList addon, found ready through the Viewer this step.</param>
  /// <param name="index">The row's display index (the callback's index space).</param>
  internal static unsafe void SelectSupplyRow(AtkUnitBase* list, int index)
    => ECommons.Automation.Callback.Fire(list, true, 1, index, ECommons.Automation.Callback.ZeroAtkValue);

  /// <summary>Answers a SelectYesno the run found ready this step: Yes, or No.</summary>
  internal static unsafe void AnswerYesno(AtkUnitBase* yesno, bool yes)
  {
    if (yes)
      new AddonMaster.SelectYesno((nint)yesno).Yes();
    else
      new AddonMaster.SelectYesno((nint)yesno).No();
  }

  /// <summary>Presses Deliver on the reward dialog the run found ready, and checked, this step.</summary>
  internal static unsafe void Deliver(AtkUnitBase* reward)
    => new AddonMaster.GrandCompanySupplyReward((nint)reward).Deliver();

  /// <summary>Closes the reward dialog when it is open and ready; a no-op otherwise.</summary>
  internal static unsafe void CloseRewardDialog()
  {
    if (LiveGame.TryGetReadyWindow("GrandCompanySupplyReward", out var addon))
      addon->Close(true);
  }
}
