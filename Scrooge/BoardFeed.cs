using System;
using System.Collections.Generic;
using System.Linq;
using Scrooge.Recording;

namespace Scrooge;

/// <summary>One row of an offerings batch as carried by the market board packet.</summary>
/// <param name="ItemId">The item the row lists.</param>
/// <param name="ListingId">The listing's own identity - the row-level dedup key.</param>
/// <param name="PricePerUnit">The asking price per unit.</param>
/// <param name="RetainerId">The selling retainer - own-ness is read off it through the Viewer.</param>
/// <param name="IsHq">The row's raw quality.</param>
/// <param name="RetainerName">The selling retainer's name, empty when the packet carried none.</param>
/// <param name="Quantity">The stack size.</param>
internal readonly record struct BoardOffering(
  uint ItemId, ulong ListingId, uint PricePerUnit, ulong RetainerId, bool IsHq, string RetainerName, uint Quantity);

/// <summary>One offerings batch: the game's request id and its rows (up to 10, price ascending).</summary>
internal sealed record OfferingsBatch(int RequestId, IReadOnlyList<BoardOffering> Listings);

/// <summary>
/// One settled sale from the board's history packet. <see cref="PurchasedAt"/> is unix
/// seconds: Dalamud builds the packet's purchase time as
/// <c>DateTimeOffset.FromUnixTimeSeconds(raw).UtcDateTime</c> (a UTC <see cref="DateTime"/>
/// from whole seconds), so the seconds are the packet's value with nothing lost.
/// </summary>
/// <param name="SalePrice">The settled unit price.</param>
/// <param name="PurchasedAt">When the sale settled, unix seconds.</param>
/// <param name="IsHq">The sale's quality.</param>
/// <param name="Quantity">Units sold.</param>
/// <param name="BuyerName">The buyer, empty when the packet carried none.</param>
internal readonly record struct BoardSale(uint SalePrice, long PurchasedAt, bool IsHq, uint Quantity, string BuyerName);

/// <summary>One history packet: the item it belongs to and its sales (the last ~20, however old).</summary>
internal sealed record SaleHistory(uint ItemId, IReadOnlyList<BoardSale> Sales);

/// <summary>
/// The settings the board reads, as they stand at the moment of the read.
/// </summary>
/// <param name="HqPricing">The HQ knob: price HQ items against HQ listings.</param>
/// <param name="UndercutSelf">Undercut our own listings on the first pass instead of matching them.</param>
/// <param name="Undercut">The undercut write's knobs.</param>
/// <param name="FloorMode">The price floor mode.</param>
/// <param name="MinimumListingPrice">The player's minimum listing price.</param>
internal readonly record struct BoardSettings(
  bool HqPricing, bool UndercutSelf, UndercutStyle Undercut, PriceFloorMode FloorMode, int MinimumListingPrice);

/// <summary>The item facts the board reads off the game's data sheet (static per patch, outside the order rule).</summary>
internal interface IItemFacts
{
  /// <summary>Whether the item has an HQ form at all.</summary>
  bool CanBeHq(uint itemId);

  /// <summary>The item's vendor sell price (the sheet's PriceLow).</summary>
  long VendorPrice(uint itemId);
}

/// <summary>
/// Pure market board state machine fed plain packet and proxy records.
/// Window events arm it (<see cref="SellWindowOpened"/>, <see cref="SearchWindowOpened"/>),
/// offerings batches build the board and answer the first pass
/// (<see cref="ReceiveOfferings"/>), history packets update settled sales
/// (<see cref="ReceiveHistory"/>), the client proxy fills missing rows
/// (<see cref="TryCompleteFromProxy"/>), and getters supply the pricing pass.
/// <c>MarketBoardHandler</c> adapts Dalamud packets into these calls; tests and replays
/// feed the same methods directly.
///
/// <para>Reads <see cref="IGame"/> (own-ness and search proxy), <see cref="IClock"/>
/// (history age), <see cref="IDice"/> (Humanized undercut), <see cref="IItemFacts"/>,
/// and current settings. Dalamud-free and linked into <c>Scrooge.Tests</c>.</para>
///
/// <para><b>Recording.</b> When given a recorder with an open capsule, each input call
/// records its payload under door <c>board</c> (<c>sell-window-opened</c>,
/// <c>search-window-opened</c>, <c>offerings</c> as <see cref="OfferingsBatch"/>,
/// <c>history</c> as <see cref="SaleHistory"/>) before acting; proxy reads record via
/// <see cref="IGame"/>. Recording errors never propagate to callers.</para>
///
/// <para>The first-pass answer invokes the constructor callback after setting
/// <see cref="LastCheckedPrice"/> and before updating the request id and disarming.</para>
///
/// <para>The answer's sentinels:
/// &gt; 0 = valid price to set;
/// -1 = no MB listings found (or duplicate request);
/// -2 = the undercut price is below the effective floor.</para>
///
/// <para>Multi-batch behavior: the game sends multiple batches of 10 listings per MB
/// query, each with a unique RequestId. The armed flag is only cleared on a SUCCESSFUL
/// price resolution (not on -1 returns). This means if batch 1 has no valid listings (e.g.
/// no HQ matches), the feed stays armed and processes batch 2, 3, etc. until one
/// succeeds. This is especially important for HQ items where the first HQ listing may be
/// well beyond position 10 (observed at position 30+).</para>
/// </summary>
internal sealed class BoardFeed
{
  /// <summary>The door the feed's records come through.</summary>
  internal const string Door = "board";

  /// <summary>The sell window opened: <c>{itemIsHq}</c> (with optional <c>itemId</c>).</summary>
  internal const string SellWindowOpenedKind = "sell-window-opened";

  /// <summary>The search results window opened (the arm): <c>{}</c>.</summary>
  internal const string SearchWindowOpenedKind = "search-window-opened";

  /// <summary>An offerings batch, as fed (<see cref="OfferingsBatch"/>).</summary>
  internal const string OfferingsKind = "offerings";

  /// <summary>A history packet, as fed (<see cref="SaleHistory"/>).</summary>
  internal const string HistoryKind = "history";

  private readonly IGame _game;
  private readonly IClock _clock;
  private readonly IDice _dice;
  private readonly IItemFacts _items;
  private readonly Func<BoardSettings> _settings;
  private readonly Action<int> _answer;
  private readonly Action<string> _debug;
  private readonly Action<Exception, string> _warning;
  private readonly ICapsuleSink? _sink;

  private bool _newRequest;        // true when we're expecting MB data
  private bool _useHq;             // should we filter for HQ listings?
  private bool _itemHq;            // is the item we're pricing actually HQ?
  private uint _expectedItemId;    // item id open in the sell window when known
  private bool _historySeenThisSearch; // true once history arrived for the active query
  private int _lastRequestId = -1; // dedup: MB sends listings in batches of 10

  private IReadOnlyList<BoardSale>? _lastHistory;

  // Accumulates board listings (ascending batches of 10) until SetNewPrice evaluates the
  // lane against history and velocity. Retainer and quantity ride alongside price so market
  // memory can diff by soft identity while lane pricing reads price, own-ness, and quality.
  private readonly List<(long Price, bool IsOwn, bool IsHq, string Retainer, int Quantity)> _board = [];
  private readonly HashSet<int> _boardRequestIds = [];
  private readonly HashSet<ulong> _boardListingIds = [];

  /// <summary>A feed over its inputs; nothing is read until the first event arrives.</summary>
  /// <param name="game">The Viewer: own-ness off the retainer roster, and the search proxy.</param>
  /// <param name="clock">The one clock: the history window's age.</param>
  /// <param name="dice">The rolls behind the Humanized write.</param>
  /// <param name="items">The item sheet's HQ flag and vendor price.</param>
  /// <param name="settings">The settings as they stand, read at each read.</param>
  /// <param name="answer">Where the first-pass answer goes (live: the handler's NewPrice, which fires the pipeline's event).</param>
  /// <param name="debug">The quiet trail, the board's x-of-y and proxy experiment lines (live: the plugin log at Debug).</param>
  /// <param name="warning">The loud line: a proxy read that threw, with its exception (live: the plugin log at Warning).</param>
  /// <param name="recorder">
  /// Optional capsule recorder receiving each window open and packet batch before handling
  /// (live: <c>Plugin.Recorder</c>; null in tests or replays).
  /// </param>
  internal BoardFeed(IGame game, IClock clock, IDice dice, IItemFacts items,
    Func<BoardSettings> settings, Action<int> answer, Action<string> debug, Action<Exception, string> warning,
    ICapsuleSink? recorder = null)
  {
    _game = game;
    _clock = clock;
    _dice = dice;
    _items = items;
    _settings = settings;
    _answer = answer;
    _debug = debug;
    _warning = warning;
    _sink = recorder;
  }

  /// <summary>
  /// Whether the feed records what it is fed right now: it was handed a recorder and a capsule
  /// is open. Asked BEFORE a payload is built, so with none open the feed builds nothing.
  /// </summary>
  private bool Recording => _sink is { } sink && CapsuleWrites.IsOpen(sink);

  /// <summary>Records one thing the feed was fed; only called once <see cref="Recording"/> said yes. Never throws (the fault rule).</summary>
  private void Record(string kind, object payload) => CapsuleWrites.Write(_sink!, Door, kind, payload);

  /// <summary>Item ID the captured board belongs to.</summary>
  internal uint BoardItemId { get; private set; }

  /// <summary>Item ID from the last history packet. Used to validate history is for the correct item.</summary>
  internal uint HistoryItemId { get; private set; }

  /// <summary>The calculated undercut price BEFORE floor sentinel conversion. Used by triage UI.</summary>
  internal int LastCheckedPrice { get; private set; }

  /// <summary>The proxy's total listing count for the captured board, or null when the proxy never said.</summary>
  internal int? BoardTotal { get; private set; }

  /// <summary>
  /// The "Adjust Price" / "Sell" window opened: whether the item under the hand is HQ (read
  /// off the window's item name by the adapter) and its resolved item id when known.
  /// </summary>
  internal void SellWindowOpened(bool itemIsHq, uint expectedItemId = 0)
  {
    if (Recording)
    {
      object payload = expectedItemId != 0
        ? new { itemIsHq, itemId = expectedItemId }
        : new { itemIsHq };
      Record(SellWindowOpenedKind, payload);
    }
    _newRequest = false;
    _itemHq = itemIsHq;
    _expectedItemId = expectedItemId;
    _historySeenThisSearch = false;
  }

  /// <summary>
  /// Sets the expected item id for incoming offerings batches when resolved by the pricing
  /// ladder after the sell window opened. Zero is ignored.
  /// </summary>
  internal void ExpectItem(uint itemId)
  {
    if (itemId != 0)
    {
      _expectedItemId = itemId;
      _historySeenThisSearch = false;
    }
  }

  /// <summary>
  /// The MB search results window opened: the next incoming offerings batch is one we
  /// requested. Arms the feed and fixes the HQ filter (the HQ knob and the item's quality).
  /// </summary>
  internal void SearchWindowOpened()
  {
    if (Recording) Record(SearchWindowOpenedKind, new { });
    _newRequest = true;
    _historySeenThisSearch = false;
    _useHq = _settings().HqPricing && _itemHq;
  }

  /// <summary>
  /// One offerings batch arrived. Captures it into the board, then - when armed - finds
  /// the cheapest relevant listing, writes the undercut, applies the one floor law, and
  /// answers through the callback.
  /// </summary>
  /// <param name="batch">Up to 10 listings for the queried item, sorted by price ascending.</param>
  internal void ReceiveOfferings(OfferingsBatch batch)
  {
    if (Recording) Record(OfferingsKind, batch);
    if (_newRequest && _expectedItemId != 0 && batch.Listings.Count > 0 && batch.Listings[0].ItemId != _expectedItemId)
    {
      _debug($"[Board] Ignoring offerings for item {batch.Listings[0].ItemId} while expecting item {_expectedItemId}");
      return;
    }
    CaptureBoard(batch);

    if (!_newRequest)
      return;

    var listings = batch.Listings;

    // Empty batch (nothing listed for this item) - every listings[0] access below would
    // throw. Treat as "no matching listing."
    if (listings.Count == 0)
    {
      _answer(-1);
      return;
    }

    // Find the first listing that matches our HQ filter.
    // All listings in one response are for the same item, sorted by price ascending.
    var i = 0;
    if (_useHq && _items.CanBeHq(listings[0].ItemId))
    {
      // Skip NQ listings to find the cheapest HQ one
      while (i < listings.Count && !listings[i].IsHq)
        i++;
    }
    // NQ path: i stays at 0 (first listing). Empty batches fall through to the guard below.
    // Outlier classification runs downstream in SetNewPrice against settled sales.

    // Guard: no matching listing found, or we already processed this batch
    if (i >= listings.Count || batch.RequestId == _lastRequestId)
    {
      _answer(-1);
      return;
    }
    else
    {
      var settings = _settings();
      var listingPrice = (int)listings[i].PricePerUnit;
      var isOwnRetainer = !settings.UndercutSelf && _game.IsOwnRetainer(listings[i].RetainerId);
      var price = UndercutWrite.Apply(listingPrice, isOwnRetainer, crossQuality: false, settings.Undercut, _dice);

      LastCheckedPrice = price; // capture before sentinel conversion

      // Single effective floor check: PriceFloor.Effective enforces max(minimum, mode floor)
      // identically across the board feed, lane guard, cached-post gate, and preview.
      var itemId = listings[0].ItemId;
      var vendorPrice = _items.VendorPrice(itemId);
      var floor = PriceFloor.Effective(settings.FloorMode, vendorPrice, settings.MinimumListingPrice);

      if (price > 0 && floor.Refuses(price))
        price = -2; // sentinel: no legal ask - the honest price is under the floor

      _answer(price);
    }

    _lastRequestId = batch.RequestId;
    _newRequest = false;
  }

  /// <summary>One history packet arrived: it replaces the last one whole.</summary>
  internal void ReceiveHistory(SaleHistory history)
  {
    if (Recording) Record(HistoryKind, history);
    HistoryItemId = history.ItemId;
    _lastHistory = history.Sales;
    if (history.ItemId != 0 && (_expectedItemId == 0 || history.ItemId == _expectedItemId))
      _historySeenThisSearch = true;
  }

  /// <summary>
  /// Confirms an empty board when the game omits the offerings packet for an item with zero
  /// total listings while still returning its history packet. Requires a fresh history reply
  /// for <paramref name="expectedItemId"/> on the active armed search and a search proxy that
  /// does not report non-zero listings for it.
  /// </summary>
  internal bool TryConfirmEmptyBoard(uint expectedItemId)
  {
    if (!_newRequest || expectedItemId == 0 || !_historySeenThisSearch || HistoryItemId != expectedItemId)
      return false;

    BoardListState? proxy;
    try
    {
      proxy = _game.BoardList;
      if (proxy is { } p && p.SearchItemId == expectedItemId && p.ListingCount > 0)
        return false;
    }
    catch (Exception ex)
    {
      _warning(ex, $"[Board] proxy empty-board check failed for item {expectedItemId} - keeping retry");
      return false;
    }

    ResetBoard(expectedItemId);
    BoardTotal = 0;
    var proxyState = proxy is { } state ? $"{state.SearchItemId}:{state.ListingCount}" : "none";
    _debug($"[Board] empty board confirmed for item {expectedItemId} (history arrived, zero listings, proxy={proxyState})");
    _answer(-1);
    _newRequest = false;
    return true;
  }

  /// <summary>
  /// Accumulates board listings across offerings batches for the current item, including
  /// late pages arriving after the first-pass price resolves so lane pricing sees full depth.
  ///
  /// <para>A new board starts only when a query is armed; because the server delivers pages
  /// of 10 and late pages can arrive after the pricing door moves on, orphan batches for
  /// a different item are dropped so they do not corrupt snapshots with tail fragments.</para>
  /// </summary>
  private void CaptureBoard(OfferingsBatch batch)
  {
    if (batch.Listings.Count == 0)
      return;

    var itemId = batch.Listings[0].ItemId;
    if (itemId != BoardItemId)
    {
      if (!_newRequest)
      {
        _debug($"[Board] Orphan offerings batch for item {itemId} dropped - no armed query, a late page of a flushed board");
        return;
      }
      ResetBoard(itemId);
    }

    if (!_boardRequestIds.Add(batch.RequestId))
      return; // batch already captured

    // Row-level dedup by ListingId: if a retry crosses a late initial response, the game
    // restarts the board under a new RequestId and re-sends page 1. Deduping rows keeps
    // the board count accurate for completeness checks.
    foreach (var listing in batch.Listings)
    {
      if (!_boardListingIds.Add(listing.ListingId))
        continue;
      _board.Add(((long)listing.PricePerUnit, _game.IsOwnRetainer(listing.RetainerId),
        listing.IsHq, listing.RetainerName, (int)listing.Quantity));
    }

    // Read the search proxy's listing total on each batch so transient proxy hiccups do
    // not overwrite an earlier valid count.
    if (ProxyListingTotal() is int total && total > 0)
      BoardTotal = total;
    _debug($"[Board] x-of-y: item {itemId} seen {_board.Count} of {BoardTotal?.ToString() ?? "?"} (proxy total)");
  }

  /// <summary>
  /// True when the captured board holds at least as many rows as the search proxy reports.
  /// An unknown total counts as complete so missing proxy data never stalls pricing.
  /// Callers gate on a first-pass response first, guaranteeing the board matches the item.
  /// </summary>
  internal bool CurrentBoardComplete
    => BoardTotal is not int total || _board.Count >= total;

  /// <summary>How many rows the captured board holds right now - the completeness gauge.</summary>
  internal int CurrentBoardDepth => _board.Count;

  /// <summary>
  /// Completes the captured board from the game's client-side search proxy without sending
  /// additional server requests.
  ///
  /// <para>The compare-price offerings packet only delivers page 1, whereas the client
  /// proxy behind ItemSearchResult holds up to 100 listings populated via AddPage packets.
  /// Reads rows through <see cref="IGame.BoardList"/> after verifying item identity and
  /// deduping by ListingId.</para>
  /// </summary>
  internal void TryCompleteFromProxy(uint expectedItemId)
  {
    try
    {
      if (_game.BoardList is not { } proxy) return;
      if (proxy.SearchItemId != expectedItemId)
      {
        _debug($"[Board] proxy read: proxy holds item {proxy.SearchItemId}, pricing {expectedItemId} - not ours, skipped");
        return;
      }

      // If the offerings packet was dropped while the proxy populated for the expected item,
      // initialize the board directly. Back-to-back listings of the same variant can briefly
      // share proxy rows from the prior query, which is acceptable since own rows do not compete.
      if (BoardItemId != expectedItemId)
        ResetBoard(expectedItemId);

      var held = proxy.ListingCount;
      var before = _board.Count;
      foreach (var l in proxy.Listings)
      {
        if (l.ItemId != BoardItemId) continue;
        if (!_boardListingIds.Add(l.ListingId)) continue;
        _board.Add((l.UnitPrice, _game.IsOwnRetainer(l.RetainerId),
          l.IsHq, l.Seller, l.Quantity));
      }
      // Populate BoardTotal from the proxy when no packet total was banked yet; the proxy
      // carries the full listing count before all pages finish streaming.
      if (BoardTotal is null && held > 0)
        BoardTotal = held;
      _debug($"[Board] proxy read: item {BoardItemId} - proxy holds {held}, " +
        $"captured {before} -> {_board.Count} of {BoardTotal?.ToString() ?? "?"}");
    }
    catch (Exception ex)
    {
      _warning(ex, $"[Board] proxy read failed for item {expectedItemId} - the board stays as captured");
    }
  }

  /// <summary>
  /// The total listing count the game's own search proxy holds for the current
  /// query - the "y" behind the ItemSearchResult window's count, available (if
  /// populated) before all pages have streamed. Null when the proxy is absent, or
  /// when its read threw - which is said out loud, and never costs the batch.
  /// </summary>
  private int? ProxyListingTotal()
  {
    try
    {
      return _game.BoardList?.ListingCount;
    }
    catch (Exception ex)
    {
      _warning(ex, "[Board] proxy total read failed - this batch's total is unknown");
      return null;
    }
  }

  /// <summary>
  /// The captured board for the lane decision. HQ pricing competes with HQ
  /// listings only; NQ pricing walks the COMBINED physical queue with each
  /// row's quality flagged (A12) - the walk classifies cross-quality rows
  /// itself. Empty when the board belongs to a different item.
  /// </summary>
  internal List<LaneListing> GetBoard(uint itemId, bool hqOnly)
  {
    if (itemId != BoardItemId)
      return [];

    return LaneListing.From(_board, hqOnly, static l => l.Price, static l => l.IsOwn, static l => l.IsHq);
  }

  /// <summary>
  /// Full-identity board snapshot for market memory (both qualities, retainer, stack size,
  /// price, and own-ness). Empty when the captured board belongs to another item.
  /// </summary>
  internal List<MarketEvents.BoardListing> GetBoardSnapshot(uint itemId)
  {
    if (itemId != BoardItemId)
      return [];

    return _board
      .Select(l => new MarketEvents.BoardListing(l.Retainer, l.Quantity, l.IsHq, l.Price, l.IsOwn))
      .ToList();
  }

  /// <summary>
  /// Settled sales for the lane, from the MB history packet (the last ~20
  /// board sales, however old - the lane discounts by age, never discards).
  /// Empty when history belongs to a different item or never arrived.
  /// </summary>
  internal List<LaneSale> GetLaneSales(uint itemId)
  {
    if (HistoryFor(itemId) is not { } history)
      return [];

    return history
      .Select(h => new LaneSale((long)h.SalePrice, h.PurchasedAt, h.IsHq))
      .ToList();
  }

  /// <summary>
  /// Sales/day derived from the history packet span, against the one clock. Null when
  /// no history. Feeds the race join/decline call in the lane decision.
  /// </summary>
  internal double? GetPacketVelocityPerDay(uint itemId)
  {
    if (HistoryFor(itemId) is not { Count: > 0 } history)
      return null;

    var oldest = PurchaseTime(history.Min(h => h.PurchasedAt));
    var spanDays = Math.Max(1.0, (_clock.UtcDateTime() - oldest).TotalDays);
    return history.Count / spanDays;
  }

  /// <summary>Clears stored history, expected item id, and captured board after use.</summary>
  internal void ClearHistory()
  {
    _lastHistory = null;
    HistoryItemId = 0;
    _expectedItemId = 0;
    _historySeenThisSearch = false;
    ResetBoard(0);
  }

  /// <summary>
  /// Empties the captured board and assigns it to <paramref name="itemId"/> (0 = none).
  /// Clears <see cref="BoardTotal"/> together with the rows so a prior item's proxy count
  /// cannot make an empty board appear incomplete.
  /// </summary>
  private void ResetBoard(uint itemId)
  {
    _board.Clear();
    _boardRequestIds.Clear();
    _boardListingIds.Clear();
    BoardItemId = itemId;
    BoardTotal = null;
  }

  /// <summary>The last history packet when it belongs to <paramref name="itemId"/>; null when it never arrived or is another item's.</summary>
  private IReadOnlyList<BoardSale>? HistoryFor(uint itemId)
    => _lastHistory != null && HistoryItemId == itemId ? _lastHistory : null;

  /// <summary>
  /// Populates 14-day sale history stats on the given PricingItem for contradiction reporting.
  /// Sales refused by the effective price floor are excluded because they cannot support a
  /// legal listing above the floor.
  ///
  /// <para>The 14-day cutoff compares UTC timestamps reconstructed from packet unix seconds
  /// (<see cref="BoardSale"/>).</para>
  /// </summary>
  internal void PopulateHistoryStats(PricingItem item)
  {
    if (HistoryFor(item.ItemId) is not { Count: > 0 } history)
      return;

    var settings = _settings();
    var floor = PriceFloor.Effective(settings.FloorMode, item.VendorPrice, settings.MinimumListingPrice);
    var cutoff = _clock.UtcDateTime().AddDays(-14);
    var recent = history
      .Where(h => PurchaseTime(h.PurchasedAt) >= cutoff)
      .Where(h => !_useHq || !_itemHq || h.IsHq)
      .Select(h => (int)h.SalePrice)
      .Where(p => !floor.Refuses(p))
      .ToList();

    item.HistorySaleCount = recent.Count;
    if (recent.Count == 0)
      return;

    recent.Sort();
    item.HistoryMedianPrice = recent[recent.Count / 2];
  }

  /// <summary>A sale's settle time as the packet carried it: the UTC <see cref="DateTime"/> of its unix seconds.</summary>
  private static DateTime PurchaseTime(long purchasedAt) => DateTimeOffset.FromUnixTimeSeconds(purchasedAt).UtcDateTime;
}
