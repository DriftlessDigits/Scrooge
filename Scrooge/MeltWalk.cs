using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Category walk order for bag-only desynthesis runs. The desynthesis addon displays one
/// category at a time, and bag items span only <see cref="Equipment"/> (0) and
/// <see cref="Housing"/> (1); armoury categories are excluded.
///
/// Pure and Dalamud-free: integer constants mirror <c>SalvageItemCategory</c> ordinals.
/// </summary>
internal static class MeltWalk
{
  /// <summary>SalvageItemCategory.InventoryEquipment - the window's default view.</summary>
  internal const int Equipment = 0;

  /// <summary>SalvageItemCategory.InventoryHousing - where furniture hides.</summary>
  internal const int Housing = 1;

  /// <summary>
  /// The bag categories the run still owes a visit, given where its primary
  /// pass ran. Equipment first when both are owed - it is the default view and
  /// the common home of the pile.
  /// </summary>
  internal static IReadOnlyList<int> CategoriesToVisit(int currentCategory)
    => currentCategory switch
    {
      Equipment => [Housing],
      Housing => [Equipment],
      _ => [Equipment, Housing],
    };

  /// <summary>The game's own name for a bag category, for the pickup line.</summary>
  internal static string CategoryLabel(int category)
    => category == Housing ? "Housing" : "Equipment/Items";
}
