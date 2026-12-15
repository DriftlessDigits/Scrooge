using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons.DalamudServices;
using System;

namespace Scrooge;

/// <summary>
/// Captures pricing-pass facts at entry to <see cref="ItemPricingPipeline.SetNewPrice"/>
/// for <see cref="PricingPassEnding.Run"/>.
///
/// <para>Passing mode and outcome flags explicitly matters because
/// <see cref="PricingPassEnding.Run"/> executes in a <c>finally</c> block after an
/// exception may already have torn down <c>Plugin.CurrentRun</c>; re-reading mode there
/// would return null and let Recon passes fall into listing accounting.</para>
/// </summary>
/// <param name="Result">The item's final result, or Pending when there was no item.</param>
/// <param name="Item">The item under pricing, if there was one (the hotkey door has none).</param>
/// <param name="ItemPayload">Identity as the addon gave it, for the gil tracker.</param>
/// <param name="ListingQuantity">Stack size on the panel - the multiplier on unit value.</param>
/// <param name="IsReconRun">Recon books nothing: it listed nothing.</param>
/// <param name="IsHawkRun">The hawk is excluded from GilTracker's ask accounting.</param>
/// <param name="CachedRefused">A refused cached post read no board and posted nothing.</param>
/// <param name="Crashed">The pass threw: it decided nothing, so the self-heal closes nothing.</param>
/// <param name="MbHandler">The board captured this pass, for the market-memory diff.</param>
internal readonly record struct PricingPassOperands(
  PricingResult Result,
  PricingItem? Item,
  ItemPayload? ItemPayload,
  int ListingQuantity,
  bool IsReconRun,
  bool IsHawkRun,
  bool CachedRefused,
  bool Crashed,
  MarketBoardHandler MbHandler);

/// <summary>
/// Post-pass cleanup and accounting executed after every pricing pass (applied, held,
/// banned, refused, or thrown) behind isolated guards so a failure in one step never
/// blocks the others: listing value and receipt true-up, market-memory board diff,
/// standing-item collection, flag self-heal, and processed counter increment.
/// </summary>
internal static class PricingPassEnding
{
  internal static void Run(in PricingPassOperands ops)
  {
    var result = ops.Result;
    var currentItem = ops.Item;
    var isReconRun = ops.IsReconRun;
    var isHawkRun = ops.IsHawkRun;
    var cachedRefused = ops.CachedRefused;
    var itemPayload = ops.ItemPayload;
    var listingQuantity = ops.ListingQuantity;
    var mbHandler = ops.MbHandler;

    // Track listing value for run summary. Held results keep the current price on the
    // market rather than any rejected reprice target. Recon passes and refused cached
    // posts list nothing, so postedNothing zeros their value despite pre-filled panel asks.
    var listingValue = ListingAccounting.ListedUnitValue(
      result, currentItem?.FinalPrice, currentItem?.CurrentListingPrice,
      postedNothing: isReconRun || cachedRefused);
    if (listingValue > 0)
    {
      Plugin.RunLog.AddListingValue(ListingAccounting.ListedStackValue(listingValue, listingQuantity));
      if (!isHawkRun && itemPayload != null)
        GilTracker.RecordFinalPrice(itemPayload.ItemId, listingValue, listingQuantity);

      // Update the receipt's decided_price and retainer_name to match what actually stands
      // on the market. Cached Hawk posts adopt a receipt written during Recon on whichever
      // retainer slot was inspected, while Hawk lists onto the retainer with free capacity;
      // keeping retainer_name aligned ensures On Market views, pruning, and sale-confirm
      // joins match the listing retainer.
      if (currentItem?.ReceiptId is long receiptId)
      {
        try
        {
          GilStorage.UpdateReceiptDecidedPrice(receiptId, listingValue,
            currentItem.RetainerName);
        }
        catch (Exception rex) { Svc.Log.Debug($"[Receipt] decided_price true-up skipped: {rex.Message}"); }
      }
    }

    // Market memory: diff the captured board against the stored snapshot and append events
    // for every live board packet that arrived this pass, even if the pricer skipped or held.
    // Must run before ClearHistory wipes the captured board.
    if (mbHandler.BoardItemId != 0)
    {
      try
      {
        var boardId = mbHandler.BoardItemId;
        var snapshot = mbHandler.GetBoardSnapshot(boardId);
        if (snapshot.Count > 0)
          GilStorage.ApplyBoardScan(boardId, snapshot, Plugin.Clock.UnixSeconds());
      }
      catch (Exception ex)
      {
        Svc.Log.Warning($"[MarketMemory] Board diff failed: {ex.Message}");
      }
    }

    mbHandler.ClearHistory(); // history + captured board are per-item

    // Standing-listing collection - save standing held/skipped items for post-run review
    // (board pinch runs only; unlisted bag passes in Recon/Hawk never emit standing rows).
    if (currentItem != null && !isReconRun && !isHawkRun && RunData.IsStandingResult(result))
      Plugin.CurrentRun?.StandingItems.Add(currentItem);

    // Self-heal open flags whose rule did not re-fire: board passes match (item, hq, retainer),
    // while bag passes (Recon/Hawk) heal inventory-scoped flags across retainers.
    // Skipped, Banned, refused cached posts, and crashed passes did not evaluate the item
    // and therefore close nothing; see ListingAccounting.Evaluated.
    if (currentItem != null && currentItem.ItemId != 0
        && ListingAccounting.Evaluated(result, cachedRefused, ops.Crashed))
    {
      try
      {
        var scope = isReconRun || isHawkRun
          ? StandingMemory.FlagScope.Inventory
          : StandingMemory.FlagScope.Board;
        GilStorage.SelfHealStandingFlags(currentItem.ItemId, currentItem.IsHq,
          currentItem.RetainerName, currentItem.RaisedFlagReasons, scope);
      }
      catch (Exception ex)
      {
        Svc.Log.Warning($"[Standing] Self-heal round failed: {ex.Message}");
      }
    }

    if (ListingAccounting.EndingOwnsProcessedIncrement(result))
      Plugin.RunLog.IncrementProcessed();
  }
}
