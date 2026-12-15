using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Snapshots the items currently visible in the desynthesis agent's list into a list
/// of <see cref="DesynthItem"/>, cross-referenced with inventory state and
/// gearset membership - all of it the Viewer's answers (<see cref="IGame.Salvage"/>,
/// <see cref="IGame.Bag"/>, <see cref="IGame.GearsetItemIds"/>).
///
/// Read-only. No mutations to game state.
/// </summary>
internal static class DesynthInventoryScanner
{
  // The DoH class job ids that can desynthesize. Mirror of CRP..CUL contiguous
  // block. Internal: the sitrep's desynth-skill line reads the same map.
  internal static readonly Dictionary<byte, string> ClassJobAbbrev = new()
  {
    [8]  = "CRP",
    [9]  = "BSM",
    [10] = "ARM",
    [11] = "GSM",
    [12] = "LTW",
    [13] = "WVR",
    [14] = "ALC",
    [15] = "CUL",
  };

  /// <summary>
  /// Scans current desynth state. Returns an empty list if the agent is unreadable
  /// or has no items. Caller is responsible for any UI refresh logic.
  /// </summary>
  internal static List<DesynthItem> Scan()
  {
    var result = new List<DesynthItem>();

    if (Plugin.Game.Salvage is not { } salvage) return result;

    // Snapshot of gearset item ids (HQ-aware: stored as itemId+1M for HQ)
    var gearsetIds = SnapshotGearsetItemIds();

    var itemSheet = Svc.Data.GetExcelSheet<Item>();

    // SalvageListItem.ItemId is a game-internal ID that doesn't map to the
    // Lumina Item sheet directly (e.g. 60170 for "Augmented Crystarium
    // Greatsword"). The door sources the canonical Item.RowId from the actual
    // inventory slot each row points at; a row whose slot the game would not
    // hand over (or an unreadable inventory) carries no item and is no row.
    foreach (var row in salvage.Rows)
    {
      if (row.Item is not { ItemId: not 0 } slot) continue;

      if (BuildItem(slot, itemSheet, gearsetIds, hidden: false) is { } item)
        result.Add(item);
    }

    return result;
  }

  /// <summary>
  /// Scans melt-routed pile variants sitting in bags outside the salvage agent's current
  /// category filter. Uses the same builder and protections as the visible scan and marks
  /// returned items with <see cref="DesynthItem.Hidden"/> so the category walk can melt
  /// checked items after switching filters.
  /// </summary>
  internal static List<DesynthItem> ScanHiddenPile(
    HashSet<(uint ItemId, bool IsHq)> pile, List<DesynthItem> visible)
  {
    var result = new List<DesynthItem>();
    if (pile.Count == 0) return result;

    if (Plugin.Game.Bag is not { } bag) return result;
    var itemSheet = Svc.Data.GetExcelSheet<Item>();
    var gearsetIds = SnapshotGearsetItemIds();

    var visibleSlots = new HashSet<(uint, int)>();
    foreach (var v in visible)
      visibleSlots.Add((v.Container, v.SlotIndex));

    foreach (var slot in bag.Slots)
    {
      if (slot.ItemId == 0) continue;
      if (visibleSlots.Contains((slot.Container, slot.Index))) continue;
      if (!pile.Contains((slot.ItemId, slot.IsHq))) continue;

      if (BuildItem(slot, itemSheet, gearsetIds, hidden: true) is { } item)
        result.Add(item);
    }

    return result;
  }

  /// <summary>
  /// One inventory slot into one preview row - the shared half of both scans.
  /// Null = not a row (not in the Item sheet, or banned).
  /// </summary>
  private static DesynthItem? BuildItem(BagSlot slot,
    Lumina.Excel.ExcelSheet<Item> itemSheet, IReadOnlySet<uint> gearsetIds, bool hidden)
  {
    uint nqId = slot.ItemId;
    bool isHq = slot.IsHq;

    // Some inventory entries (event items, collectables, special tokens)
    // aren't in the regular Item sheet - skip rather than crash.
    if (!itemSheet.HasRow(nqId)) return null;
    var luminaItem = itemSheet.GetRow(nqId);

    // Spiritbond is stored as 0..10000; 100% spiritbond and attached materia protect the item.
    bool sb100 = slot.Spiritbond >= 10000;
    bool hasMateria = slot.HasMateria;

    // Gearset check by id+HQ: conservative, flagging duplicate copies if one is in a gearset.
    uint gearsetKey = ItemVariant.Encode(nqId, isHq);
    bool isInGearset = gearsetIds.Contains(gearsetKey);

    // Enforce the ban list (id+HQ encoding) so banned items are never selectable for desynth.
    if (Plugin.Configuration.BannedItemIds.Contains(gearsetKey)) return null;

    byte classJob = (byte)luminaItem.ClassJobRepair.RowId;
    string abbrev = ClassJobAbbrev.TryGetValue(classJob, out var a) ? a : "ALL";

    float playerLevel = Plugin.Game.DesynthLevel(classJob);
    int itemLevel = (int)luminaItem.LevelItem.RowId;
    var color = DesynthSkillup.Classify(playerLevel, itemLevel, GameSafe.MaxDesynthLevel());

    // Untradable / Unique items require the in-game "Desynthesize
    // unique/untradable item" checkbox to be ticked before the dialog's
    // Desynthesize button enables. Per-dialog (not sticky), so we record
    // the requirement at scan time and let the orchestrator's chain
    // auto-click it during the run.
    bool requiresUntradableConfirm = luminaItem.IsUntradable || luminaItem.IsUnique;

    return new DesynthItem
    {
      ItemId = nqId,
      Name = luminaItem.Name.ToString(),
      Quantity = slot.Quantity,
      IsHq = isHq,
      ClassJobId = classJob,
      ClassAbbrev = abbrev,
      ItemLevel = itemLevel,
      Color = color,
      IsInGearset = isInGearset,
      IsSpiritbond100 = sb100,
      HasMateria = hasMateria,
      RequiresUntradableConfirm = requiresUntradableConfirm,
      Container = slot.Container,
      SlotIndex = slot.Index,
      Selected = false,
      Hidden = hidden,
    };
  }

  /// <summary>
  /// Returns the set of (itemId+1M for HQ, itemId for NQ) ids referenced by
  /// any saved gearset, empty when the gearset module is unreadable (logs a warning).
  /// Conservative match key; the router's bag batch reads the same answer through
  /// <see cref="BagRouting.Variants"/>.
  /// </summary>
  private static IReadOnlySet<uint> SnapshotGearsetItemIds()
  {
    if (Plugin.Game.GearsetItemIds is { } ids) return ids;
    Svc.Log.Warning("[Melt] gearset module unreadable - this scan marks no row as in a gearset");
    return new HashSet<uint>();
  }
}
