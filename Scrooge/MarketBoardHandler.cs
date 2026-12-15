using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Network.Structures;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Live adapter around <see cref="BoardFeed"/>: subscribes Dalamud market-board
/// offerings/history events and addon lifecycle hooks, feeds incoming packets to
/// <see cref="BoardFeed"/>, banks history packets to <c>sale_history</c>, and raises
/// <see cref="NewPriceReceived"/> with the first-pass price or sentinel.
///
/// <para>Sentinel values for NewPrice (see <see cref="BoardFeed"/>):
///   &gt; 0 = valid price to set;
///   -1 = no MB listings found (or duplicate request);
///   -2 = undercut price is below the effective floor (vendor, Doman enclave or the minimum).</para>
/// </summary>
internal unsafe sealed class MarketBoardHandler : IDisposable
{
  private readonly BoardFeed _feed;

  /// <summary>Item ID the captured board belongs to.</summary>
  internal uint BoardItemId => _feed.BoardItemId;

  /// <summary>Item ID from the last HistoryReceived event. Used to validate history is for the correct item.</summary>
  internal uint HistoryItemId => _feed.HistoryItemId;

  /// <summary>The calculated undercut price BEFORE floor/min sentinel conversion. Used by triage UI.</summary>
  internal int LastCheckedPrice => _feed.LastCheckedPrice;

  /// <summary>
  /// Setting NewPrice fires the event - this is the bridge to the pricing pipeline.
  /// </summary>
  private int NewPrice
  {
    get => _newPrice;
    set
    {
      _newPrice = value;
      NewPriceReceived?.Invoke(this, new NewPriceEventArgs(NewPrice));
    }
  }
  private int _newPrice;

  /// <summary>The first-pass answer for the batch the run asked for (see the sentinels above); the pricing pipeline's bridge.</summary>
  public event EventHandler<NewPriceEventArgs>? NewPriceReceived;

  /// <summary>
  /// Builds the live <see cref="BoardFeed"/> over the plugin viewer, clock, dice, item sheet,
  /// live settings, and capsule recorder, and subscribes offerings/history events plus the
  /// <c>RetainerSell</c> and <c>ItemSearchResult</c> lifecycle hooks.
  /// </summary>
  public MarketBoardHandler()
  {
    _feed = new BoardFeed(Plugin.Game, Plugin.Clock, Plugin.Dice,
      new SheetItemFacts(Svc.Data.GetExcelSheet<Item>()), ReadSettings,
      answer: price => NewPrice = price, debug: msg => Svc.Log.Debug(msg),
      warning: (ex, msg) => Svc.Log.Warning(ex, msg), recorder: Plugin.Recorder);

    Plugin.MarketBoard.OfferingsReceived += MarketBoardOnOfferingsReceived;
    Plugin.MarketBoard.HistoryReceived += OnHistoryReceived;

    Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "RetainerSell", AddonRetainerSellPostSetup);
    Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "ItemSearchResult", ItemSearchResultPostSetup);
  }

  /// <summary>Unsubscribes the board events and the two window listeners.</summary>
  public void Dispose()
  {
    Plugin.MarketBoard.OfferingsReceived -= MarketBoardOnOfferingsReceived;
    Plugin.MarketBoard.HistoryReceived -= OnHistoryReceived;
    Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "RetainerSell", AddonRetainerSellPostSetup);
    Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "ItemSearchResult", ItemSearchResultPostSetup);
  }

  /// <summary>
  /// The settings the feed reads, as they stand at this moment - through the one pricing
  /// settings read. The feed reads no lane knob, so the half-life is resolved for no item.
  /// </summary>
  private static BoardSettings ReadSettings() => LivePricingSettings.Read(0).Board;

  private void OnHistoryReceived(IMarketBoardHistory history)
  {
    var record = new SaleHistory(history.ItemId, history.HistoryListings
      .Select(h => new BoardSale(h.SalePrice,
        ((DateTimeOffset)h.PurchaseTime.ToUniversalTime()).ToUnixTimeSeconds(),
        h.IsHq, h.Quantity, h.BuyerName ?? ""))
      .ToList());
    _feed.ReceiveHistory(record);
    Svc.Log.Debug($"[SaleHistory] Received {record.Sales.Count} history entries for item {history.ItemId}");
    BankSaleHistory(record);
  }

  /// <summary>
  /// Banks the incoming history window into <c>sale_history</c> before the packet is
  /// superseded or cleared. Best-effort: storage failures log at Warning with exception
  /// details so missed history windows are visible without failing the pinch.
  /// </summary>
  private static void BankSaleHistory(SaleHistory history)
  {
    if (history.Sales.Count == 0)
      return;

    var itemId = history.ItemId;
    try
    {
      var seenAt = Plugin.Clock.UnixSeconds();
      var rows = history.Sales.Select(h => new SaleHistorySchema.SaleRow(
        itemId, h.IsHq, (long)h.SalePrice, (int)h.Quantity, h.BuyerName,
        h.PurchasedAt, seenAt)).ToList();

      var banked = GilStorage.BankSaleHistory(rows);
      if (banked > 0)
        Svc.Log.Debug($"[SaleHistory] Banked {banked} new of {rows.Count} window entries for item {itemId}");
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, $"[SaleHistory] Banking failed for item {itemId} — pinch unaffected, this window's tape is missed");
    }
  }

  /// <summary>
  /// Called when the game receives MB listing data: the batch goes to the feed as a
  /// record, and the feed answers the first pass through <see cref="NewPrice"/>.
  /// </summary>
  /// <param name="currentOfferings">Batch of up to 10 MB listings for the queried item, sorted by price ascending.</param>
  private void MarketBoardOnOfferingsReceived(IMarketBoardCurrentOfferings currentOfferings)
    => _feed.ReceiveOfferings(new OfferingsBatch(currentOfferings.RequestId, currentOfferings.ItemListings
      .Select(l => new BoardOffering(l.ItemId, l.ListingId, l.PricePerUnit, l.RetainerId, l.IsHq,
        l.RetainerName ?? "", l.ItemQuantity))
      .ToList()));

  /// <summary>The proxy's total listing count for the captured board, or null when the proxy never said.</summary>
  internal int? BoardTotal => _feed.BoardTotal;

  /// <summary>Whether the captured board holds every row the game says exists (see <see cref="BoardFeed.CurrentBoardComplete"/>).</summary>
  internal bool CurrentBoardComplete => _feed.CurrentBoardComplete;

  /// <summary>How many rows the captured board holds right now - the completeness gauge.</summary>
  internal int CurrentBoardDepth => _feed.CurrentBoardDepth;

  /// <summary>Updates the expected item id for incoming offerings (see <see cref="BoardFeed.ExpectItem"/>).</summary>
  internal void ExpectItem(uint itemId) => _feed.ExpectItem(itemId);

  /// <summary>Completes the board from the game's own search proxy (see <see cref="BoardFeed.TryCompleteFromProxy"/>).</summary>
  internal void TryCompleteFromProxy(uint expectedItemId) => _feed.TryCompleteFromProxy(expectedItemId);

  /// <summary>Confirms a zero-listing board when history arrived without offerings (see <see cref="BoardFeed.TryConfirmEmptyBoard"/>).</summary>
  internal bool TryConfirmEmptyBoard(uint expectedItemId) => _feed.TryConfirmEmptyBoard(expectedItemId);

  /// <summary>The captured board for the lane decision (see <see cref="BoardFeed.GetBoard"/>).</summary>
  internal List<LaneListing> GetBoard(uint itemId, bool hqOnly) => _feed.GetBoard(itemId, hqOnly);

  /// <summary>The full-identity captured board for market memory (see <see cref="BoardFeed.GetBoardSnapshot"/>).</summary>
  internal List<MarketEvents.BoardListing> GetBoardSnapshot(uint itemId) => _feed.GetBoardSnapshot(itemId);

  /// <summary>Settled sales for the lane from the history packet (see <see cref="BoardFeed.GetLaneSales"/>).</summary>
  internal List<LaneSale> GetLaneSales(uint itemId) => _feed.GetLaneSales(itemId);

  /// <summary>Sales/day derived from the history packet span (see <see cref="BoardFeed.GetPacketVelocityPerDay"/>).</summary>
  internal double? GetPacketVelocityPerDay(uint itemId) => _feed.GetPacketVelocityPerDay(itemId);

  /// <summary>
  /// Triggered when the MB search results window opens - signals that
  /// the next incoming offerings batch is one we requested.
  /// </summary>
  private void ItemSearchResultPostSetup(AddonEvent type, AddonArgs args)
    => _feed.SearchWindowOpened();

  /// <summary>
  /// Triggered when the "Adjust Price" / "Sell" window opens. Captures whether the
  /// item is HQ by checking for the HQ icon (U+E03C) in the item name text, and resolves
  /// its item id to guard incoming offerings batches against stale cross-item packets.
  /// </summary>
  private unsafe void AddonRetainerSellPostSetup(AddonEvent type, AddonArgs args)
  {
    var addon = (AddonRetainerSell*)args.Addon.Address;
    if (addon == null || addon->ItemName == null) return;
    var rawName = addon->ItemName->NodeText.ToString();
    var expectedItemId = Communicator.RawItemNameToItemPayload(rawName)?.ItemId ?? 0;
    _feed.SellWindowOpened(rawName.Contains(Windows.Format.HqChar), expectedItemId);
  }

  /// <summary>Clears stored history and captured board after use.</summary>
  internal void ClearHistory() => _feed.ClearHistory();

#if DEBUG
  /// <summary>
  /// Replays a recorded market-board record into the underlying <see cref="BoardFeed"/>
  /// and banks any replayed sale history via <see cref="BankSaleHistory"/>. Debug-only.
  /// </summary>
  internal void ReplayFeed(Recording.CapsuleRecord record)
  {
    if (Replaying.ReplayBoard.Feed(_feed, record) is { } history)
      BankSaleHistory(history);
  }
#endif

  /// <summary>Populates 14-day sale history stats on the given PricingItem (see <see cref="BoardFeed.PopulateHistoryStats"/>).</summary>
  internal void PopulateHistoryStats(PricingItem item) => _feed.PopulateHistoryStats(item);

  /// <summary>The item sheet's HQ flag and vendor price, read off the live sheet the way the handler always read them.</summary>
  private sealed class SheetItemFacts(Lumina.Excel.ExcelSheet<Item> items) : IItemFacts
  {
    /// <inheritdoc/>
    public bool CanBeHq(uint itemId) => items.GetRow(itemId).CanBeHq;

    /// <inheritdoc/>
    public long VendorPrice(uint itemId) => ItemCatalog.VendorPrice(itemId);
  }
}
