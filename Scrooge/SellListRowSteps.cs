using ECommons.DalamudServices;
using System;

namespace Scrooge;

/// <summary>
/// Shared sell-list row helpers on the game side. Used by both standing triage and
/// the pinch vendor rider so one bad row skips only that item rather than aborting
/// the queue:
///
/// <list type="bullet">
/// <item>a row is targeted by (item id, HQ) against the DISPLAYED rows, never by a
/// remembered slot index, which goes stale the moment anything sells;</item>
/// <item>a row that is no longer listed marks itself skipped, closes its ledger row,
/// and the chain walks past it;</item>
/// <item>a missing context-menu entry is a per-item skip, not a null return - a raw
/// null tells the TaskManager to abort the ENTIRE queue;</item>
/// <item>a pulled item gets a bounded wait to reach the bags, and a hard deadline
/// skips the item rather than wedging the run.</item>
/// </list>
///
/// <para>The pure skip predicate lives in <see cref="StandingMemory.ItemSkipped"/>
/// and is pinned in Scrooge.Tests; this holds the game addon reads, chat notices,
/// and actor clicks shared by both chains.</para>
/// </summary>
internal static class SellListRowSteps
{
  /// <summary>
  /// True when an item was marked skipped mid-batch (no longer listed or missing
  /// a menu entry) so queued follow-up steps no-op. Delegates to <see cref="StandingMemory.ItemSkipped"/>.
  /// </summary>
  internal static bool Skipped(PricingItem item)
    => StandingMemory.ItemSkipped(item.QueuedAction, item.Result);

  /// <summary>
  /// Translates a context-menu clicker's tri-state for the TaskManager: a null
  /// (entry missing - fail closed) becomes a per-item skip, because a raw null
  /// return tells the TaskManager to abort the whole queue. One bad menu costs one
  /// item, never the batch.
  /// </summary>
  internal static bool? FailClosed(PricingItem item, bool? clickResult)
  {
    if (clickResult != null) return clickResult;
    Svc.Chat.Print($"[Scrooge] {item.ItemName} — expected menu entry missing; item skipped (see /xllog).");
    item.QueuedAction = StandingAction.None;
    return true;
  }

  /// <summary>
  /// Opens the sell-list context menu for the item, re-resolving its row by
  /// (item id, HQ) against the sell list's DISPLAYED rows - recorded slot indexes
  /// are stale hints, never targeting data, and the RetainerMarket container orders
  /// slots differently than the display. An item that is no longer listed (sold since
  /// flagging) marks itself skipped and closes its row; the batch moves on.
  ///
  /// <para><paramref name="isReprice"/> picks WHICH skip mark a vanished row gets: a
  /// reprice pass is walking items it means to price, so the pass result goes
  /// Skipped; a pull pass is walking queued actions, so the action goes None. Both
  /// read as skipped afterwards.</para>
  /// </summary>
  internal static bool? OpenRow(PricingItem item, bool isReprice = false)
  {
    if (!LiveGame.IsReady("RetainerSellList"))
      return false; // navigation still in flight - retry

    if (LiveGame.SellListRow(item.ItemId, item.IsHq) is not { } row)
    {
      Svc.Chat.Print($"[Scrooge] {item.ItemName} is no longer listed on {item.RetainerName} — skipped (likely sold).");
      if (isReprice) item.Result = PricingResult.Skipped;
      else item.QueuedAction = StandingAction.None;
      Plugin.Accountant.RemoveItem(item); // row is moot - close its flags
      return true;
    }

    item.Quantity = row.Quantity; // live stack size (flag rows start unknown)
    return LiveActor.OpenItemContextMenu(row.RowIndex);
  }

  /// <summary>
  /// Builds the "wait for the pulled item to land in the bags" step: a server
  /// round-trip of variable latency, so the step retries each tick and clicks the
  /// item the moment it appears. A hard 5s deadline marks the ITEM skipped, so one
  /// slow arrival costs one item and never the run - the item stays in the player's
  /// bags either way, so nothing is lost by giving up on it.
  ///
  /// <para>Returns the step instead of enqueuing it, because the two callers put it
  /// on the queue differently (the triage <c>Enqueue</c>s forward, the rider
  /// <c>Insert</c>s in reverse) and each owns its own task name. The deadline is
  /// closed over per call, so two items in flight never share one clock.</para>
  /// </summary>
  internal static Func<bool?> BagArrivalWait(PricingItem item)
  {
    var arrivalDeadline = DateTime.MinValue;
    return () =>
    {
      if (Skipped(item)) return true;
      if (arrivalDeadline == DateTime.MinValue)
        arrivalDeadline = Plugin.Clock.UtcDateTime().AddMilliseconds(5000);
      if (GameNavigation.TryClickInventoryItemById(item.ItemId, item.IsHq))
        return true;
      if (Plugin.Clock.UtcDateTime() < arrivalDeadline)
        return false; // not in bags yet - retry
      Svc.Chat.Print($"[Scrooge] {item.ItemName} never arrived in bags — left unvendored (check inventory).");
      item.QueuedAction = StandingAction.None;
      return true;
    };
  }
}
