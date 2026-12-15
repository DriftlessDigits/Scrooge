using System;
using System.Collections.Generic;
using System.Linq;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using Scrooge.Capture;

namespace Scrooge;

/// <summary>
/// Coordinates gil tracking: processes sale history from the hook,
/// captures listing snapshots during pinch runs, tracks gil balances,
/// and manages first-seen timestamps for listing duration.
/// </summary>
internal static class GilTracker
{
  private static readonly Lumina.Excel.ExcelSheet<Item> _items = Svc.Data.GetExcelSheet<Item>();
  private static HashSet<string>? _mappedCategories;

  /// <summary>
  /// The gil capture seam: the door into the book and the adapters signed in behind it,
  /// built once on first touch. The listener, the fare tracker and the sale history book
  /// through their adapter here instead of writing the book themselves. Logout and unload
  /// reset it, so a stale claim never outlives a character.
  /// </summary>
  internal static CaptureSeam Seam { get; } = LiveSeam.Create();

  // Run-level State
  private static readonly List<ListingRecord> _runListings = [];
  private static string _runSource = "full";
  private static int _finalItemCount;
  private static long _finalListingValue;

  /// <summary>Current retainer name - set by the pinch executor, read by the hook.</summary>
  public static string CurrentRetainerName { get; set; } = String.Empty;

  // --- Lumina Helpers ---

  public static string GetItemCategory(uint itemID)
  {
    var category = itemID != 0 && _items.TryGetRow(itemID, out var row)
      ? row.ItemUICategory.ValueNullable?.Name.ToString() ?? "Unknown"
      : "Unknown";
    _mappedCategories ??= GilStorage.GetMappedCategories();
    if (!_mappedCategories.Contains(category))
      Svc.Log.Warning($"[GilTrack] Unmapped category: \"{category}\" (itemID={itemID}, name={GetItemName(itemID)})");
    return category;
  }

  public static string GetItemName(uint itemID) => ItemCatalog.GetItemName(itemID);

  // --- Pinch Run Integration ---

  /// <summary>Called at pinch run start. Clears run-level state.</summary>
  /// <param name="source">"full" for all-retainer runs, or the retainer name for single-retainer runs.</param>
  public static void StartRun(string source = "full")
  {
    _runListings.Clear();
    CurrentRetainerName = String.Empty;
    _runSource = source;
    _finalItemCount = 0;
    _finalListingValue = 0;
    _mappedCategories ??= GilStorage.GetMappedCategories();
  }

  /// <summary>
  /// Records the final (post-adjustment) price for an item and updates the listing in the DB.
  /// Called from ItemPricingPipeline.SetNewPrice for every item after pricing.
  /// </summary>
  public static void RecordFinalPrice(uint itemId, int unitPrice, int quantity)
  {
    _finalItemCount++;
    _finalListingValue += (long)unitPrice * quantity;
    GilStorage.UpdateListingPrice(CurrentRetainerName, itemId, unitPrice);
  }

  /// <summary>Set the current retainer context (called per retainer in the run).</summary>
  public static void SetRetainer(string name)
  {
    CurrentRetainerName = name;
  }

  /// <summary>
  /// Snapshot all listings from the RetainerSellList addon.
  /// Called once per retainer, after the sell list is open.
  /// The rows are the Viewer's read (<see cref="LiveGame.ReadSellList"/>, the window rule),
  /// handed to the sell list's recorder as read (<c>Plugin.SellListRecorder</c>);
  /// nothing is banked when the sell list is not open and ready.
  /// </summary>
  public static void SnapshotListings()
  {
    var read = LiveGame.ReadSellList();
    Plugin.SellListRecorder.Seen(CurrentRetainerName, read);
    if (read is not { } rows)
      return;

    var itemCount = rows.Count;
    var now = Plugin.Clock.UnixSeconds();

    // Step 0: Remember when everything PREVIOUSLY listed here was first seen.
    // Listings that disappear in this snapshot most likely sold - their
    // first_seen feeds sold_after_days when ProcessSaleHistory reconciles
    // the sale moments later (the snapshot delete would otherwise erase it).
    var previousAges = GilStorage.GetRetainerListingAges(CurrentRetainerName);

    // Step 1: Read existing first_seen values before we delete
    // (so we can preserve them for items that are still listed)
    var existingFirstSeen = new Dictionary<string, long>();
    var seenItemIds = new HashSet<uint>(); // for container-scoped lane_held heal below
    var seenLanes = new HashSet<(uint ItemId, bool IsHq)>(); // for the receipt reconciler below
    for (int i = 0; i < itemCount; i++)
    {
      var slotIndex = rows[i].SlotIndex;
      var itemName = rows[i].RawName;
      var payload = Communicator.RawItemNameToItemPayload(itemName);
      var itemID = payload?.ItemId ?? 0u;
      if (itemID == 0) continue;
      seenItemIds.Add(itemID);

      var fs = GilStorage.GetFirstSeen(CurrentRetainerName, slotIndex, itemID);
      if (fs.HasValue)
        existingFirstSeen[$"{slotIndex}|{itemID}"] = fs.Value;
    }

    // Container-scoped lane_held heal: this pinch observed the full sell-listings
    // container for this retainer. Close open board-scope lane_held flags absent from
    // listings as item_gone; inventory-scope and unknown-scope flags stay open.
    try
    {
      GilStorage.ZombieRoundLaneHeldFlags(CurrentRetainerName, StandingMemory.FlagScope.Board, seenItemIds);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Standing] Zombie lane_held round failed: {ex.Message}");
    }

    // Step 2+3: Delete and re-insert in a transaction.
    // Without this, a cancelled run would leave partial/empty listings in the DB.
    using var transaction = GilStorage.BeginTransaction();

    GilStorage.DeleteRetainerListings(CurrentRetainerName, transaction);

    // Re-insert current items + build in-memory list
    for (int i = 0; i < itemCount; i++)
    {
      var (iconId, itemName, quantity, priceStr, slotIndex) = rows[i];

      var isHQ = ItemVariant.IsHqIcon(iconId);
      var priceDigits = new string(priceStr.Where(char.IsDigit).ToArray());
      if (!int.TryParse(priceDigits, out var pricePerUnit))
        continue;

      var cleanName = Communicator.CleanItemName(itemName, out _);
      var payload = Communicator.RawItemNameToItemPayload(itemName);
      var itemID = payload?.ItemId ?? 0u;
      if (itemID == 0) continue;

      // Preserve existing first_seen, or use now for new listings
      var key = $"{slotIndex}|{itemID}";
      var firstSeen = existingFirstSeen.TryGetValue(key, out var fs) ? fs : now;

      seenLanes.Add((itemID, isHQ));

      // Write to DB
      GilStorage.UpsertListing(CurrentRetainerName, slotIndex, itemID,
          cleanName, GetItemCategory(itemID), pricePerUnit, quantity,
          isHQ, firstSeen, now, transaction);

      previousAges.Remove((itemID, isHQ));

      // Keep in-memory for FinalizeRun calculations
      _runListings.Add(new ListingRecord
      {
        ItemId = itemID,
        ItemName = cleanName,
        Category = GetItemCategory(itemID),
        UnitPrice = pricePerUnit,
        Quantity = quantity,
        IsHQ = isHQ,
        RetainerName = CurrentRetainerName,
        SlotIndex = slotIndex,
        FirstSeenTimestamp = firstSeen,
        LastUpdatedTimestamp = now
      });
    }

    transaction.Commit();

    // Whatever survived in previousAges disappeared from the sell list -
    // stash for sale reconciliation (sold_after_days). Keyed per retainer;
    // replaced wholesale each snapshot so stale entries never accumulate.
    _recentDelistings[CurrentRetainerName] = previousAges;

    // The pinch reconciler: this snapshot read the WHOLE sell list, so absence is
    // evidence. Open decision receipts whose lane is not among the listings closed
    // off the board unobserved. Provisional - the sale reconciliation that follows
    // upgrades a gone-unobserved close to 'cleared' when the tape names the sale.
    try
    {
      var gone = GilStorage.CloseReceiptsGoneUnobserved(CurrentRetainerName, seenLanes);
      if (gone > 0)
        Svc.Log.Debug($"[GilTrack] {gone} receipt(s) closed gone-unobserved for {CurrentRetainerName}");
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[GilTrack] Receipt reconciliation failed: {ex.Message}");
    }

    Svc.Log.Debug($"[GilTrack] Snapshotted {itemCount} listings for {CurrentRetainerName}");
  }

  /// <summary>
  /// Listings that vanished in the latest snapshot per retainer, with their
  /// first_seen - the sit-time evidence for sales reconciled right after.
  /// In-memory only: a restart between snapshot and reconcile just means
  /// sold_after_days stays null for that sale (evidence lost, never wrong).
  /// </summary>
  private static readonly Dictionary<string, Dictionary<(uint ItemId, bool IsHq), long>> _recentDelistings = [];

  /// <summary>
  /// Called at pinch run end. Captures gil balances, updates current listings,
  /// cleans up first-seen timestamps for items no longer listed, and saves.
  /// </summary>
  public static void FinalizeRun()
  {
    if (Plugin.Game.PlayerGil() is not long playerGil)
    {
      Svc.Log.Warning("[GilTrack] InventoryManager unavailable at run end — skipping final snapshot");
      return;
    }

    var now = Plugin.Clock.UnixSeconds();

    // Gil snapshot → DB
    var snapshotId = GilStorage.InsertGilSnapshot(now, playerGil, "pinch_run");
    foreach (var (name, gil) in Plugin.Game.RetainerBalances())
      GilStorage.InsertRetainerSnapshot(snapshotId, name, gil);

    // Market snapshot → DB (post-adjustment values from RecordFinalPrice)
    var avgAgeDays = _runListings.Count > 0
        ? _runListings.Average(l => (now - l.FirstSeenTimestamp) / (double)Durations.DaySeconds)
        : 0.0;
    GilStorage.InsertMarketSnapshot(now, _finalItemCount, _finalListingValue, avgAgeDays, _runSource);

    Svc.Log.Info($"[GilTrack] Run complete: {_finalItemCount} listings, " +
        $"{_finalListingValue:N0}g on market, {playerGil:N0}g player");

    GilGoals.Evaluate();
  }

  // --- Passive Balance Snapshots (called from GilTrackEventListener) ---

  /// <summary>
  /// Takes a player-only balance snapshot if dedup passes.
  /// Retainer balances are NOT captured (only available at the summoning bell).
  /// </summary>
  public static void TakeBalanceSnapshot(string source)
  {
    if (Plugin.Game.PlayerGil() is not long playerGil) return;

    var now = Plugin.Clock.UnixSeconds();

    // Dedup: skip if last snapshot < 60s ago and balance unchanged
    var last = GilStorage.GetLatestPlayerGilAndTimestamp();
    if (last.HasValue && (now - last.Value.Timestamp) < 60 && last.Value.Gil == playerGil)
      return;

    GilStorage.InsertGilSnapshot(now, playerGil, source);
    Svc.Log.Debug($"[GilTrack] Balance snapshot ({source}): {playerGil:N0}g");

    GilGoals.Evaluate();
  }

  // --- Sale History Processing (called from hook) ---

  /// <summary>
  /// Process sale history entries from the RetainerHistory hook, or a recorded hand-off a
  /// replay hands back at its place (Debug-only: <c>RoundReplayHost.HandOver</c>).
  /// For each entry:
  /// - If already finalized, drop any duplicate pending twin (chat-captured row
  ///   left orphaned by a race or prior bug) and move on.
  /// - Else try to promote a matching pending row (from chat parsing).
  /// - Else insert fresh.
  /// UpsertLastSalePrice runs on the non-skip paths since both produce authoritative
  /// unit_price + timestamp data.
  /// </summary>
  public static void ProcessSaleHistory(IReadOnlyList<SaleHistoryEntry> entries, string retainerName)
  {
    var newCount = 0;
    var promotedCount = 0;
    var dedupedCount = 0;
    // Dedupe is keyed on the sale (item, server second, quantity, gil) and excludes
    // retainer_name because manual history reads carry a stale or blank name. Within
    // one list, identical entries count separately so multi-stack buys at the same second book.
    var seenInBatch = new Dictionary<(uint, uint, uint, long), int>();
    var witnessRepeat = new Dictionary<(uint, uint, bool, uint, long, string), int>();
    var receivedAt = Plugin.Clock.UnixSeconds();
    var witnessed = 0;

    foreach (var entry in entries)
    {
      // The game hands over the stack's TOTAL (its field is named a unit price); per-unit is derived here.
      var totalGil = (long)entry.TotalGil;
      var realUnitPrice = entry.Quantity > 0 ? (int)(entry.TotalGil / entry.Quantity) : (int)entry.TotalGil;

      // The raw feed FIRST, verbatim, before any reconciling opinion (V57). Whatever the
      // book does with this entry, the packet is on record.
      var wkey = (entry.ItemId, entry.SoldAt, entry.IsHq, entry.Quantity, totalGil, entry.Buyer);
      var repeatNo = witnessRepeat.GetValueOrDefault(wkey);
      witnessRepeat[wkey] = repeatNo + 1;
      witnessed += GilStorage.InsertSaleWitness(receivedAt, entry.SoldAt, entry.ItemId, entry.IsHq,
        (int)entry.Quantity, totalGil, entry.Buyer, retainerName, repeatNo);

      var key = (entry.ItemId, entry.SoldAt, entry.Quantity, totalGil);
      seenInBatch[key] = seenInBatch.GetValueOrDefault(key) + 1;
      if (GilStorage.CountSaleRows(entry.ItemId, entry.SoldAt, (int)entry.Quantity, totalGil) >= seenInBatch[key])
      {
        GilStorage.BackfillRetainerName(entry.ItemId, entry.SoldAt, (int)entry.Quantity, totalGil, retainerName);
        if (GilStorage.DeleteDuplicatePendingSale(entry.ItemId, (int)entry.Quantity, totalGil))
          dedupedCount++;
        continue;
      }

      var promoted = GilStorage.TryPromotePendingSale(
        entry.ItemId,
        (int)entry.Quantity,
        totalGil,
        (long)entry.SoldAt,
        retainerName,
        entry.Buyer);

      if (promoted)
      {
        promotedCount++;
      }
      else
      {
        Seam.RetainerSale.BookFromHistory(
          entry.ItemId,
          GetItemName(entry.ItemId),
          GetItemCategory(entry.ItemId),
          (int)entry.Quantity,
          totalGil,
          realUnitPrice,
          entry.IsHq,
          entry.Buyer,
          retainerName,
          (long)entry.SoldAt);

        newCount++;
      }

      // Sit time: if this item vanished from the sell list in the snapshot
      // that just ran, its first_seen tells how long it sat before selling.
      int? soldAfterDays = null;
      if (_recentDelistings.TryGetValue(retainerName, out var delistings)
          && delistings.TryGetValue((entry.ItemId, entry.IsHq), out var firstSeen)
          && (long)entry.SoldAt >= firstSeen)
        soldAfterDays = Durations.WholeDays((long)entry.SoldAt - firstSeen);

      GilStorage.UpsertLastSalePrice(entry.ItemId, entry.IsHq, realUnitPrice, (long)entry.SoldAt, soldAfterDays);

      // Outcome join: a confirmed sale fills time-to-clear on the item's open
      // decision receipts and marks them cleared, and upgrades the item's own
      // market-events disappearance from pulled/observed to sold/confirmed. Same
      // certainty-tier discipline as the flag heal - a confirm is the only thing that
      // says "sold"; foreign rows never move. Best-effort: a storage hiccup here must
      // not drop the sale that already recorded above.
      try { GilStorage.FillReceiptOutcomeOnSale(entry.ItemId, entry.IsHq, (long)entry.SoldAt, retainerName); }
      catch (Exception ex) { Svc.Log.Warning($"[Receipt] Outcome join failed for {entry.ItemId}: {ex.Message}"); }
    }

    if (newCount > 0 || promotedCount > 0 || dedupedCount > 0 || witnessed > 0)
      Svc.Log.Info($"[GilTrack] {newCount} new / {promotedCount} reconciled / {dedupedCount} deduped sale(s) from {retainerName}; {witnessed} new witness row(s) of {entries.Count}");
  }
}