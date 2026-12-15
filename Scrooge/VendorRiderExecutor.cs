using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using Scrooge.Windows;
using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Vendor rider executor. Unanimous Pull &amp; Vendor rows ride the current pinch, grouped
/// by retainer: snapshotted at pinch start and woven into each retainer's task chain
/// rather than a separate errand. Recomputed from live pile state so an abort leaves
/// any un-drained rows in the pile until their vendor sale completes.
///
/// <para>Row selection lives in the pure <see cref="VendorRider"/> core (linked into
/// Scrooge.Tests); this class executes the pull-then-vendor steps through
/// <see cref="SellListRowSteps"/>, logs to the pinch Run Log, and stamps routing receipts
/// so assent-clears-dissent registers the act.</para>
///
/// <para>Owns its own state, buyback-dismiss listener registration, and cleanup. Pinch
/// calls <see cref="Snapshot"/> at start, <see cref="Dispatch"/> per retainer visit, and
/// <see cref="Cleanup"/> on every exit.</para>
/// </summary>
internal sealed class VendorRiderExecutor
{
  private readonly TaskManager _taskManager;

  /// <summary>This pinch's riding rows, keyed by the retainer that will drain them.</summary>
  private Dictionary<string, List<PricingItem>> _byRetainer = new(StringComparer.Ordinal);

  private readonly HashSet<PricingItem> _playerResolved = [];

  private bool _listenerActive;

  internal VendorRiderExecutor(TaskManager taskManager) => _taskManager = taskManager;

  /// <summary>
  /// Snapshots the unanimous Pull &amp; Vendor rows the rider will drain this pinch,
  /// grouped by retainer, and arms the buyback-dismiss listener if any ride. Silent
  /// (empty map, no listener) when the rider is disabled or nothing qualifies - the
  /// dialog only appears once we have actually vendored, so the listener is armed
  /// only when rows are riding. Marks each riding row's queued action so the
  /// per-item steps have the skip contract they share with the manual triage
  /// executor.
  /// </summary>
  internal void Snapshot()
  {
    _byRetainer.Clear();
    _playerResolved.Clear();
    if (!Plugin.Configuration.PinchVendorRider) return;

    // Preserves any staged verb stamped by the candidate builder; un-staged rows default to Vendor.
    var candidates = Plugin.Accountant.PullVendorRiderCandidates();

    // Under Doman Enclave floor, never auto-vendor BelowFloor rows (worth 2x vendor at the
    // Enclave); rows explicitly staged to Vendor by the player still ride.
    if (Plugin.Configuration.PriceFloorMode == PriceFloorMode.DomanEnclave)
      candidates.RemoveAll(c => !c.PlayerResolved && c.Item.Result == PricingResult.BelowFloor);

    var riders = new List<PricingItem>(candidates.Count);
    foreach (var (item, playerResolved) in candidates)
    {
      if (item.QueuedAction == StandingAction.None)
        item.QueuedAction = StandingAction.Vendor;
      if (playerResolved)
        _playerResolved.Add(item);
      riders.Add(item);
    }
    _byRetainer = VendorRider.ByRetainer(riders, i => i.RetainerName);

    if (_byRetainer.Count > 0)
    {
      LiveActor.ConfirmVendorDismiss("Rider");
      _listenerActive = true;
    }
  }

  /// <summary>
  /// Inserts this retainer's rider steps ahead of the queued sell-list close, so
  /// they run while the list is still open (Insert prepends - build back-to-front:
  /// last item first, each item's steps reversed, so execution is forward order).
  /// A no-op when nothing rides here.
  /// </summary>
  internal void Dispatch(string retainerName)
  {
    if (!Plugin.Configuration.PinchVendorRider) return;
    if (!_byRetainer.TryGetValue(retainerName, out var riders) || riders.Count == 0) return;

    for (int r = riders.Count - 1; r >= 0; r--)
      InsertRiderItem(riders[r]);
  }

  /// <summary>
  /// The per-item pull-then-vendor chain, inserted in reverse. Mirrors the manual
  /// triage executor's vendor path: re-resolve the row by id at the open sell list
  /// (a no-longer-listed row marks itself skipped and the chain no-ops), pull it to
  /// inventory, wait for it to land, then vendor it. Bookkeeping is pinch-flavored:
  /// the run log, not a triage summary, and the routing-receipt stamp the pull path
  /// otherwise omits.
  /// </summary>
  private void InsertRiderItem(PricingItem item)
  {
    if (item.QueuedAction == StandingAction.Vendor)
    {
      _taskManager.Insert(() => { if (!SellListRowSteps.Skipped(item)) BookSale(item); return true; },
        $"RiderTrack_{item.ItemName}");
      _taskManager.InsertDelayNext(Pacing.Panel());
      _taskManager.Insert(() => SellListRowSteps.Skipped(item) ? true : SellListRowSteps.FailClosed(item, LiveActor.ClickVendorSellItem()),
        $"RiderVendor_{item.ItemName}");
      _taskManager.InsertDelayNext(Pacing.Panel());

      // Wait for the pulled item to reach the bags (server round-trip, variable
      // latency); a hard deadline marks the ITEM skipped so one slow arrival costs
      // one item, never the whole pinch. The item stays in the bags either way.
      _taskManager.Insert(SellListRowSteps.BagArrivalWait(item), $"RiderClickInv_{item.ItemName}");
      _taskManager.InsertDelayNext(Pacing.Settle(1000));
    }
    else
    {
      // Pull-for-X (Melt / Gc): retrieve only (no vendor step or bag-arrival wait);
      // BookPull banks the destination intent on completion.
      _taskManager.Insert(() => { if (!SellListRowSteps.Skipped(item)) BookPull(item); return true; },
        $"RiderPulled_{item.ItemName}");
      _taskManager.InsertDelayNext(Pacing.Settle(800));
    }

    _taskManager.Insert(() => SellListRowSteps.Skipped(item) ? true : SellListRowSteps.FailClosed(item, LiveActor.ClickReturnToInventory()),
      $"RiderReturn_{item.ItemName}");
    _taskManager.InsertDelayNext(Pacing.Panel());
    _taskManager.Insert(() => SellListRowSteps.OpenRow(item), $"RiderOpenRow_{item.ItemName}");
  }

  /// <summary>
  /// Books a completed rider PULL: the standing book loses the ask, open receipts
  /// close never-cleared (the listing left without a market sale), and for
  /// pull-for-melt/GC the destination intent is banked on completion only. A plain
  /// pull banks nothing ("off the board", not "where next").
  /// </summary>
  private static void BookPull(PricingItem item)
  {
    var qty = item.Quantity > 0 ? item.Quantity : 1;
    if (item.CurrentListingPrice is int ask && ask > 0)
      StandingBookFeed.Removed(item.ItemId, item.IsHq, item.RetainerName, ask, qty, "rider");

    Plugin.RunLog.SetCurrentRetainer(item.RetainerName);
    var dest = item.QueuedAction switch
    {
      StandingAction.Melt => "melt",
      StandingAction.Gc => "GC turn-in",
      _ => "inventory",
    };
    var was = item.CurrentListingPrice is int p && p > 0 ? $" (was listed at {p:N0})" : "";
    Plugin.RunLog.AddEntry(ItemOutcome.Banned, item.ItemName, $"Pulled for {dest}{was}");

    if (item.QueuedAction is StandingAction.Melt or StandingAction.Gc)
      try { GilStorage.UpsertPullIntent(item.ItemId, item.IsHq, item.QueuedAction.ToString()); }
      catch (Exception ex) { Svc.Log.Warning($"[Rider] Pull intent not banked for {item.ItemName}: {ex.Message}"); }

    RoutingReceiptStamp.NeverCleared(item.ItemId, item.IsHq);

    Plugin.Accountant.RemoveItem(item);
  }

  /// <summary>
  /// Books a completed rider vendor sale. The sale itself - price, gil, ledger line,
  /// chat line, transaction row, executed receipt - is
  /// <see cref="VendorSaleBook.Record"/>, the same booking the hawk and the manual
  /// triage make. What is the rider's own is on either side of it: the standing book
  /// loses the ASK the listing was standing at (the vendor gil is what the item then
  /// fetched in the bags, a different fact entirely, and an unknown ask books nothing
  /// rather than a guessed zero), the open receipts close never-cleared because the
  /// pull evicted the listing without a market sale, and the ledger row retires.
  /// </summary>
  private void BookSale(PricingItem item)
  {
    var qty = item.Quantity > 0 ? item.Quantity : 1;

    if (item.CurrentListingPrice is int ask && ask > 0)
      StandingBookFeed.Removed(item.ItemId, item.IsHq, item.RetainerName, ask, qty, "rider");

    var floor = PriceFloor.Effective(
      Plugin.Configuration.PriceFloorMode,
      item.VendorPrice,
      Plugin.Configuration.MinimumListingPrice);
    var reason = VendorRider.VendorReason(_playerResolved.Contains(item), floor);

    VendorSaleBook.Record(item.ItemId, item.ItemName, item.IsHq, qty, reason);

    // Pull evicted the listing without an MB sale - the spot it took never got its test.
    RoutingReceiptStamp.NeverCleared(item.ItemId, item.IsHq);

    Plugin.Accountant.RemoveItem(item);
  }

  /// <summary>Tears down the rider's per-run state: the buyback listener and the riding rows.</summary>
  internal void Cleanup()
  {
    if (_listenerActive)
    {
      LiveActor.StopConfirmingVendorDismiss("Rider");
      _listenerActive = false;
    }
    _byRetainer.Clear();
    _playerResolved.Clear();
  }
}
