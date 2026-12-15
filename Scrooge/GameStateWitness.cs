using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Scrooge;

/// <summary>
/// WHAT THE GAME WAS DOING, as text, for a witness row. Shared by the catchall's V52
/// context and the wallet witness (V58) so both describe the moment the same way.
/// Facts only: the condition flags that are set, the gil-relevant addons that are
/// open. No interpretation - the reader of the row does that later, with the row.
/// </summary>
internal static class GameStateWitness
{
  /// <summary>The addons whose being open explains most gil movement. Names, not meanings.</summary>
  private static readonly string[] GilAddons =
  [
    "RetainerSellList", "RetainerList", "Bank", "RetainerTaskAsk", "RetainerTaskResult",
    "ItemSearch", "ItemSearchResult", "Shop", "ShopExchangeCurrency", "ShopExchangeItem", "InclusionShop",
    "GrandCompanyExchange", "Repair", "FreeCompanyChest", "Trade", "LetterViewer", "LetterList",
    "HousingSignBoard", "SelectYesno", "SelectString", "Talk", "MateriaAttach", "Materialize",
    "JournalResult", "FateReward", "WeeklyBingoResult", "SatisfactionSupply",
  ];

  internal static string Flags()
  {
    try
    {
      var conditions = Plugin.Game.Conditions;
      return string.Join("|", Enum.GetValues<ConditionFlag>()
        .Where(f => f != ConditionFlag.None && conditions[(int)f])
        .Select(f => f.ToString()));
    }
    catch (Exception ex) { return $"<flags unreadable: {ex.Message}>"; }
  }

  internal static unsafe string OpenAddons()
  {
    try
    {
      var open = new List<string>();
      foreach (var name in GilAddons)
        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var addon) && addon != null && addon->IsVisible)
          open.Add(name);
      return string.Join("|", open);
    }
    catch (Exception ex) { return $"<addons unreadable: {ex.Message}>"; }
  }
}
