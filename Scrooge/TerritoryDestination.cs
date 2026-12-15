using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using Lumina.Excel.Sheets;

namespace Scrooge;

/// <summary>
/// Resolves destination place and grouping zone names from the <c>TerritoryType</c>
/// sheet. Residential and housing ward territories (<c>Residential_Area</c>,
/// <c>Housing_Instances</c>) key on their own place name rather than collapsing under
/// their parent city's <c>PlaceNameZone</c>. Shared by teleport and fare writers.
/// </summary>
internal static class TerritoryDestination
{
  internal static bool TryResolve(uint territoryId, out string place, out string zone)
  {
    place = ""; zone = "";
    if (!Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(territoryId, out var territory)) return false;
    place = territory.PlaceName.ValueNullable?.Name.ToString() ?? "";
    zone = territory.PlaceNameZone.ValueNullable?.Name.ToString() ?? "";
    var use = (TerritoryIntendedUseEnum)territory.TerritoryIntendedUse.RowId;
    if (use is TerritoryIntendedUseEnum.Residential_Area or TerritoryIntendedUseEnum.Housing_Instances)
      zone = place;
    if (string.IsNullOrEmpty(zone)) zone = place;
    return !string.IsNullOrEmpty(place);
  }
}
