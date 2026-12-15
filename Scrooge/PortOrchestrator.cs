using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Dalamud adapter for Grand Company teleport offering: reads the four facts required by
/// <see cref="PortPlan"/> (GC destination, action status, territory, and city cluster)
/// and delegates teleport execution to <see cref="IActor.Travel"/> on user click.
///
/// <para>Reads castability directly from <see cref="IGame.TeleportStatus"/>
/// (<c>ActionManager.GetActionStatus</c>) instead of duplicating condition flags.</para>
/// </summary>
internal static class PortOrchestrator
{
  /// <summary>
  /// The player's GC HQ aetheryte, or null when they have no Grand Company (or
  /// the sheet read fails). The id comes from <see cref="PortPlan.AetheryteFor"/>;
  /// the NAME and the TERRITORY come straight back out of the Aetheryte sheet, so
  /// the button never says a place the sheet does not agree with.
  /// </summary>
  internal static PortDestination? Destination()
  {
    if (Plugin.Game.Character is not { } character) return null;
    if (PortPlan.AetheryteFor(character.GrandCompany) is not uint aetheryteId) return null;

    if (!Svc.Data.GetExcelSheet<Aetheryte>().TryGetRow(aetheryteId, out var row)) return null;
    var name = row.PlaceName.ValueNullable?.Name.ToString();
    if (string.IsNullOrEmpty(name)) return null;

    return new PortDestination(aetheryteId, row.Territory.RowId, name);
  }

  /// <summary>
  /// Whether the game will let Teleport be cast right now. Status 0 = castable;
  /// anything else is the game's own refusal (in combat, occupied, bound by duty,
  /// still casting). <paramref name="why"/> is the "but ..." half of the refusal.
  /// </summary>
  internal static bool Castable(out string why)
  {
    if (Plugin.Game.TeleportStatus is not uint status)
    {
      why = "the game isn't answering about your actions";
      return false;
    }

    if (status == 0)
    {
      why = "Teleport is ready";
      return true;
    }

    why = $"the game won't let you cast Teleport right now (it answered {status})";
    return false;
  }

  /// <summary>The player is standing in the destination aetheryte's own zone.</summary>
  internal static bool InTerritory(uint territoryId)
    => territoryId != 0 && Plugin.Game.Territory == territoryId;

  /// <summary>
  /// True when the player is in any territory sharing the destination's city cluster
  /// (<c>TerritoryType.PlaceNameZone</c>), treating multi-zone cities such as Limsa
  /// Lominsa Upper/Lower Decks as already in town.
  /// </summary>
  internal static bool InSameCity(uint territoryId)
  {
    if (territoryId == 0) return false;
    var current = Plugin.Game.Territory;
    if (current == territoryId) return true;

    var sheet = Svc.Data.GetExcelSheet<TerritoryType>();
    if (!sheet.TryGetRow(current, out var here) || !sheet.TryGetRow(territoryId, out var there))
      return false;
    var zone = there.PlaceNameZone.RowId;
    return zone != 0 && here.PlaceNameZone.RowId == zone;
  }
}
