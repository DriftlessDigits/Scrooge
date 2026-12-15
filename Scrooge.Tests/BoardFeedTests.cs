using System.Text.Json;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE BOARD FEED (round capsule 4): the market board fed as plain records, through the
/// same <see cref="BoardFeed"/> the live adapter feeds, then priced through the same
/// functions the pricing pass runs: <see cref="LaneEvaluation.Config"/>,
/// <see cref="LaneEvaluation.Evaluate"/>, and <see cref="LaneEvaluation.WriteAnchor"/> (the
/// feed's undercut write, then <see cref="PriceFloor.Effective"/>).
///
/// <para>The board is a real one (<c>Fixtures/board-feed-replay.json</c>): item 35586's
/// 22 rows as market memory banked them at a pinch on 2026-11-01, with our own row third,
/// and the 20 sales the tape held for it. Retainer and buyer names are replaced with
/// stand-ins; prices, quantities, quality, own-ness and times are the rows as banked.
/// Rows 1-10 are the offerings packet's page 1 (the snapshot's named rows); the proxy holds
/// all 22, as the search proxy does. Listing and retainer ids are made up (the snapshot
/// does not keep them).</para>
/// </summary>
public class BoardFeedTests
{
  private sealed record Row(long Price, int Quantity, bool Own, bool Hq, string Seller);
  private sealed record SaleRow(long Price, int Quantity, bool Hq, long Time);
  private sealed record Replay(uint Item, long SeenAt, List<Row> Board, List<SaleRow> Sales);

  private static readonly Replay Real = JsonSerializer.Deserialize<Replay>(
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "board-feed-replay.json")),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

  private const ulong OwnRetainer = 900;

  /// <summary>The vendor price the stub sheet answers (no floor mode binds on it at these prices).</summary>
  private const long SheetVendorPrice = 40;

  /// <summary>The item sheet, stubbed: every item can be HQ, with one vendor price.</summary>
  private sealed class FakeItems(long vendorPrice = SheetVendorPrice, bool canBeHq = true) : IItemFacts
  {
    public bool CanBeHq(uint itemId) => canBeHq;
    public long VendorPrice(uint itemId) => vendorPrice;
  }

  /// <summary>One feed and everything it reads, the way the live adapter wires it.</summary>
  private sealed class Rig
  {
    internal FakeGame Game { get; } = new()
    {
      Retainers = new RetainerState([new RetainerEntry(OwnRetainer, "Own Retainer", true, 0, 0, 0)], null),
    };
    internal FakeClock Clock { get; }
    internal BoardSettings Settings { get; set; } = new(
      HqPricing: true, UndercutSelf: false, new UndercutStyle(UndercutMode.FixedAmount, 1, 3),
      PriceFloorMode.None, MinimumListingPrice: 0);
    internal List<int> Answers { get; } = [];
    internal List<int> LastCheckedAtAnswer { get; } = [];
    internal List<string> Log { get; } = [];
    internal List<(Exception Error, string Message)> Warnings { get; } = [];
    internal BoardFeed Feed { get; }
    internal IDice Dice { get; }

    internal Rig(long now, IDice? dice = null, IItemFacts? items = null)
    {
      Clock = FakeClock.AtUnix(now);
      Dice = dice ?? new FakeDice();
      Feed = new BoardFeed(Game, Clock, Dice, items ?? new FakeItems(),
        () => Settings,
        answer: price =>
        {
          Answers.Add(price);
          LastCheckedAtAnswer.Add(Feed!.LastCheckedPrice);
        },
        debug: Log.Add,
        warning: (ex, msg) => Warnings.Add((ex, msg)));
    }
  }

  /// <summary>Row <paramref name="index"/> (0-based) of the real board as a packet row.</summary>
  private static BoardOffering Offer(int index, uint? itemId = null)
  {
    var r = Real.Board[index];
    return new BoardOffering(itemId ?? Real.Item, ListingId(index), (uint)r.Price,
      r.Own ? OwnRetainer : 1000UL + (ulong)index, r.Hq, r.Seller, (uint)r.Quantity);
  }

  private static ulong ListingId(int index) => 5000UL + (ulong)index;

  private static OfferingsBatch Page(int requestId, int from, int count, uint? itemId = null)
    => new(requestId, Enumerable.Range(from, count).Select(i => Offer(i, itemId)).ToList());

  /// <summary>The search proxy holding the whole real board.</summary>
  private static BoardListState Proxy()
    => new(Real.Item, Real.Board.Count, Real.Board.Select((r, i) => new BoardRow(
      Real.Item, ListingId(i), r.Price, r.Own ? OwnRetainer : 1000UL + (ulong)i, r.Hq, r.Seller, r.Quantity)).ToList());

  private static SaleHistory History(uint? itemId = null)
    => new(itemId ?? Real.Item, Real.Sales
      .Select(s => new BoardSale((uint)s.Price, s.Time, s.Hq, (uint)s.Quantity, "Buyer")).ToList());

  /// <summary>The lane knobs at the plugin's shipped defaults (Configuration's initializers).</summary>
  private static readonly LaneSettings ShippedLane = new(
    UpwardRepriceMultiplier: 3.0f, RoutingDefaults.MinHistorySamples, HalfLifeDays: 30f, HqPremiumPercent: 25, SeatBudget: 4);

  /// <summary>
  /// The pinch's lane block over the feed: the lane config built the way the pipeline
  /// builds it (<see cref="LaneEvaluation.Config"/>), the spine over the packet's sales and
  /// the captured board, and the write for the decision's anchor through the same
  /// <see cref="LaneEvaluation.WriteAnchor"/> the pass calls - the undercut write on the
  /// feed's own dice, then the one floor law. The pass's own glue (the banked tape first,
  /// the receipts, what lands on the item) is pinned in <c>PricingPassTests</c>.
  /// </summary>
  private static (LaneAnswer Answer, AnchorVerdict Verdict) PriceLikeThePinch(BoardFeed feed, Rig rig, long? currentPrice)
  {
    const bool itemIsHq = false; // item 35586 is priced NQ
    var hqPricing = rig.Settings.HqPricing && itemIsHq;
    var answer = LaneEvaluation.Evaluate(
      feed.GetLaneSales(Real.Item), feed.GetBoard(Real.Item, hqPricing), itemIsHq, hqPricing,
      LaneEvaluation.Config(ShippedLane), rig.Clock.UnixSeconds(), communityProvider: () => null,
      fallbackVelocityProvider: () => feed.GetPacketVelocityPerDay(Real.Item), currentPrice);
    var verdict = LaneEvaluation.WriteAnchor(answer.Decision,
      (listing, crossQuality) => UndercutWrite.Apply(listing, isOwnListing: false, crossQuality, rig.Settings.Undercut, rig.Dice),
      () => PriceFloor.Effective(rig.Settings.FloorMode, SheetVendorPrice, rig.Settings.MinimumListingPrice));
    return (answer, verdict);
  }

  [Fact]
  public void TheFixtureIsTheBankedBoard()
  {
    Assert.Equal((35586u, 22, 20), (Real.Item, Real.Board.Count, Real.Sales.Count));
    Assert.Equal(2, Real.Board.FindIndex(r => r.Own));
    Assert.Equal(1696, Real.Board[0].Price);
  }

  [Fact]
  public void ARealBoard_FedAsRecords_IsCapturedOnceAndPricedTheWayThePinchPricesIt()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Game.BoardList = Proxy();
    var feed = rig.Feed;

    // A late page of some other item, before anything armed: an orphan, dropped.
    feed.ReceiveOfferings(Page(77, 0, 10, itemId: 4242));
    Assert.Equal(0u, feed.BoardItemId);
    Assert.Empty(rig.Answers);

    // The retainer's sell window (an NQ item), then the compare window: armed.
    feed.SellWindowOpened(itemIsHq: false);
    feed.SearchWindowOpened();

    // Page 1 founds the board and answers the first pass: 1696 undercut by 1.
    feed.ReceiveOfferings(Page(101, 0, 10));
    Assert.Equal(new[] { 1695 }, rig.Answers);
    Assert.Equal(1695, feed.LastCheckedPrice);
    Assert.Equal((35586u, 10, (int?)22), (feed.BoardItemId, feed.CurrentBoardDepth, feed.BoardTotal));
    Assert.False(feed.CurrentBoardComplete);

    // Page 1 again under a fresh request id (a retry crossing the answer): every row a no-op.
    feed.ReceiveOfferings(Page(102, 0, 10));
    // The same request again: the batch is already captured.
    feed.ReceiveOfferings(Page(101, 0, 10));
    // A page of another item after the first pass disarmed: an orphan, dropped.
    feed.ReceiveOfferings(Page(103, 0, 10, itemId: 4242));
    Assert.Equal(10, feed.CurrentBoardDepth);
    Assert.Equal(35586u, feed.BoardItemId);
    Assert.Equal(new[] { 1695 }, rig.Answers); // disarmed: nothing after the first pass answers

    feed.ReceiveHistory(History());

    // The proxy holds all 22: rows 1-10 dedup by listing id, rows 11-22 complete the board.
    feed.TryCompleteFromProxy(Real.Item);
    Assert.Equal(22, feed.CurrentBoardDepth);
    Assert.True(feed.CurrentBoardComplete);

    var board = feed.GetBoard(Real.Item, hqOnly: false);
    Assert.Equal(Real.Board.Select(r => (r.Price, r.Own)), board.Select(l => (l.UnitPrice, l.IsOwn)));
    var snapshot = feed.GetBoardSnapshot(Real.Item);
    Assert.Equal(Real.Board.Select(r => r.Seller), snapshot.Select(l => l.Retainer));
    Assert.Empty(feed.GetBoard(4242, hqOnly: false));

    // Priced the way the pinch prices it, our own listing at 1698 the one being repriced.
    var (answer, verdict) = PriceLikeThePinch(feed, rig, currentPrice: 1698);

    Assert.Equal(LaneOutcome.Undercut, answer.Decision.Outcome);
    Assert.True(answer.Decision.AnchorIsListing);
    Assert.Equal(1696, answer.Decision.Anchor);
    Assert.Equal(20, answer.Lane!.SampleCount);
    Assert.Equal(new AnchorVerdict(AnchorOutcome.Written, 1695), verdict);

    // The same board under a 1700 minimum: no legal listing, and the refused operand is the write.
    rig.Settings = rig.Settings with { MinimumListingPrice = 1700 };
    Assert.Equal(new AnchorVerdict(AnchorOutcome.BelowFloor, 1695), PriceLikeThePinch(feed, rig, currentPrice: 1698).Verdict);
  }

  [Fact]
  public void ASilentMarket_HoldsForThinHistory_AndTheWriteRollsNothing()
  {
    // Nobody but us on the board (our own 1698 row alone) and no history packet: no lane
    // anywhere, so the spine holds and the anchor write never runs the undercut.
    var dice = new FakeDice();
    var rig = new Rig(Real.SeenAt, dice);
    rig.Settings = rig.Settings with { Undercut = new UndercutStyle(UndercutMode.Humanized, 1, 3) };
    var whole = Proxy();
    rig.Game.BoardList = whole with { ListingCount = 1, Listings = [whole.Listings[2]] };
    rig.Feed.TryCompleteFromProxy(Real.Item);

    var (answer, verdict) = PriceLikeThePinch(rig.Feed, rig, currentPrice: 1698);

    Assert.Equal(LaneOutcome.HeldThinHistory, answer.Decision.Outcome);
    Assert.Equal(new AnchorVerdict(AnchorOutcome.HeldThinHistory, 0), verdict);
    Assert.Empty(dice.Asked);
  }

  [Fact]
  public void TheAnchorWrite_ListsALanePriceAsIs_AndWritesNothingWithoutAnAnchor()
  {
    var undercuts = 0;
    int Undercut(int price, bool cross) { undercuts++; return price - 1; }
    var noFloor = () => PriceFloor.Effective(PriceFloorMode.None, SheetVendorPrice, 0);

    var lanePrice = LaneEvaluation.WriteAnchor(
      new LaneDecision { Outcome = LaneOutcome.EmptyBoard, Anchor = 2300, AnchorIsListing = false, Evidence = "lane." }, Undercut, noFloor);
    var noAnchor = LaneEvaluation.WriteAnchor(
      new LaneDecision { Outcome = LaneOutcome.EmptyBoard, Anchor = null, Evidence = "none." }, Undercut, noFloor);

    Assert.Equal(new AnchorVerdict(AnchorOutcome.Written, 2300), lanePrice);
    Assert.Equal(new AnchorVerdict(AnchorOutcome.NoAnchor, 0), noAnchor);
    Assert.Equal(0, undercuts);
  }

  [Fact]
  public void AProxyReadThatThrows_IsSaidOutLoud_AndCostsNothingElse()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Game.BoardListFault = new InvalidOperationException("proxy torn down");
    rig.Feed.SearchWindowOpened();

    rig.Feed.ReceiveOfferings(Page(101, 0, 10)); // the batch's total read throws
    rig.Feed.TryCompleteFromProxy(Real.Item);    // and so does the completion read

    Assert.Equal(new[] { 1695 }, rig.Answers);
    Assert.Equal((35586u, 10, (int?)null), (rig.Feed.BoardItemId, rig.Feed.CurrentBoardDepth, rig.Feed.BoardTotal));
    Assert.Equal(2, rig.Warnings.Count);
    Assert.All(rig.Warnings, w => Assert.Equal("proxy torn down", w.Error.Message));
    Assert.Contains("[Board] proxy total read failed", rig.Warnings[0].Message, StringComparison.Ordinal);
    Assert.Contains("[Board] proxy read failed for item 35586", rig.Warnings[1].Message, StringComparison.Ordinal);
  }

  [Fact]
  public void AProxyFill_FoundsTheBoard_WhenThePacketNeverCame()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Game.BoardList = Proxy();

    rig.Feed.TryCompleteFromProxy(Real.Item);

    Assert.Equal((35586u, 22, (int?)22), (rig.Feed.BoardItemId, rig.Feed.CurrentBoardDepth, rig.Feed.BoardTotal));
    Assert.Empty(rig.Answers); // the proxy fills the board; only a packet answers the first pass
  }

  [Fact]
  public void AProxyFill_ForAnotherItem_IsNotOurs()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Game.BoardList = Proxy();
    rig.Feed.SearchWindowOpened();
    rig.Feed.ReceiveOfferings(Page(101, 0, 10));

    rig.Feed.TryCompleteFromProxy(4242);

    Assert.Equal((35586u, 10), (rig.Feed.BoardItemId, rig.Feed.CurrentBoardDepth));
    Assert.Contains(rig.Log, l => l.Contains("not ours", StringComparison.Ordinal));
  }

  [Fact]
  public void TheFirstPass_SetsLastCheckedPriceBeforeTheAnswerLeaves_EvenWhenTheFloorRefuses()
  {
    // The pipeline's handler reads LastCheckedPrice inside the answer; a vendor floor of
    // 2000 refuses the 1695 write, so the answer is -2 while the checked price is 1695.
    var rig = new Rig(Real.SeenAt, items: new FakeItems(vendorPrice: 2000));
    rig.Settings = rig.Settings with { FloorMode = PriceFloorMode.Vendor };
    rig.Feed.SearchWindowOpened();

    rig.Feed.ReceiveOfferings(Page(101, 0, 10));

    Assert.Equal(new[] { -2 }, rig.Answers);
    Assert.Equal(new[] { 1695 }, rig.LastCheckedAtAnswer);
  }

  [Fact]
  public void AnHqItem_SkipsNqRows_AndStaysArmedThroughABatchWithNoHqRow()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Feed.SellWindowOpened(itemIsHq: true);
    rig.Feed.SearchWindowOpened();

    // Page 1 is all NQ: no matching listing, -1, and the feed stays armed.
    rig.Feed.ReceiveOfferings(Page(101, 0, 10));
    // Page 2 carries an HQ row at its fifth slot (the 2025 row, made HQ here).
    var page2 = Page(102, 10, 10);
    var hqRow = page2.Listings[4] with { IsHq = true };
    var rows = page2.Listings.ToList();
    rows[4] = hqRow;
    rig.Feed.ReceiveOfferings(page2 with { Listings = rows });

    Assert.Equal(new[] { -1, 2024 }, rig.Answers);
    Assert.Equal(2025u, hqRow.PricePerUnit);
  }

  [Fact]
  public void OurOwnRowFirst_IsMatched_UnlessUndercutSelfIsOn()
  {
    var matched = new Rig(Real.SeenAt);
    matched.Feed.SearchWindowOpened();
    matched.Feed.ReceiveOfferings(Page(101, 2, 8)); // our own 1698 leads this page

    var undercut = new Rig(Real.SeenAt);
    undercut.Settings = undercut.Settings with { UndercutSelf = true };
    undercut.Feed.SearchWindowOpened();
    undercut.Feed.ReceiveOfferings(Page(101, 2, 8));

    Assert.Equal(new[] { 1698 }, matched.Answers);
    Assert.Equal(new[] { 1697 }, undercut.Answers);
  }

  [Fact]
  public void AnEmptyBatch_AnswersNoData_AndFoundsNothing()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Feed.SearchWindowOpened();

    rig.Feed.ReceiveOfferings(new OfferingsBatch(101, []));

    Assert.Equal(new[] { -1 }, rig.Answers);
    Assert.Equal(0u, rig.Feed.BoardItemId);
  }

  [Fact]
  public void TheHistoryWindow_CountsTheLastFourteenDays_CutoffInclusive_AndTheFloorRefusesWitnesses()
  {
    // The clock stands exactly fourteen days after the 1791321272 sale, so that sale sits
    // on the cutoff and counts; the 1791114367 sale before it does not.
    var rig = new Rig(1791321272 + 14 * 86400);
    rig.Feed.ReceiveHistory(History());
    var item = new PricingItem { ItemId = Real.Item, VendorPrice = (int)SheetVendorPrice };

    rig.Feed.PopulateHistoryStats(item);

    Assert.Equal(5, item.HistorySaleCount); // 2300, 2295, 1500, 1499, 2496
    Assert.Equal(2295, item.HistoryMedianPrice);

    // A 1600 minimum refuses the 1500 and 1499 sales as witnesses.
    rig.Settings = rig.Settings with { MinimumListingPrice = 1600 };
    var floored = new PricingItem { ItemId = Real.Item, VendorPrice = (int)SheetVendorPrice };
    rig.Feed.PopulateHistoryStats(floored);

    Assert.Equal(3, floored.HistorySaleCount);
    Assert.Equal(2300, floored.HistoryMedianPrice);
  }

  [Fact]
  public void TheHistoryWindow_ForAnotherItem_SaysNothing()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Feed.ReceiveHistory(History(itemId: 4242));
    var item = new PricingItem { ItemId = Real.Item };

    rig.Feed.PopulateHistoryStats(item);

    Assert.Equal(0, item.HistorySaleCount);
    Assert.Empty(rig.Feed.GetLaneSales(Real.Item));
    Assert.Null(rig.Feed.GetPacketVelocityPerDay(Real.Item));
  }

  [Fact]
  public void ThePacketVelocity_ReadsTheSpanToTheOneClock()
  {
    // Oldest sale 1788798820; at 1793573857 the span is 4,775,037 s (55.27 days).
    var rig = new Rig(Real.SeenAt);
    rig.Feed.ReceiveHistory(History());

    var perDay = rig.Feed.GetPacketVelocityPerDay(Real.Item);

    Assert.Equal(20 / (4_775_037 / 86400.0), perDay!.Value, 12);

    // A span under a day reads as one day.
    var fresh = new Rig(1788798820 + 3600);
    fresh.Feed.ReceiveHistory(History());
    Assert.Equal(20.0, fresh.Feed.GetPacketVelocityPerDay(Real.Item));
  }

  [Fact]
  public void ClearHistory_ForgetsTheBoardTheTotalAndTheTape()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Game.BoardList = Proxy();
    rig.Feed.SearchWindowOpened();
    rig.Feed.ReceiveOfferings(Page(101, 0, 10));
    rig.Feed.ReceiveHistory(History());

    rig.Feed.ClearHistory();

    Assert.Equal((0u, 0u, 0, (int?)null), (rig.Feed.BoardItemId, rig.Feed.HistoryItemId, rig.Feed.CurrentBoardDepth, rig.Feed.BoardTotal));
    Assert.Empty(rig.Feed.GetLaneSales(Real.Item));
  }

  [Fact]
  public void AHumanizedFirstPass_WithTheSameSeed_AnswersTheSamePrice()
  {
    var answers = new List<List<int>>();
    foreach (var _ in new[] { 1, 2 })
    {
      var rig = new Rig(Real.SeenAt, dice: new RandomDice(4));
      rig.Settings = rig.Settings with { Undercut = new UndercutStyle(UndercutMode.Humanized, 1, 3) };
      for (var request = 0; request < 8; request++)
      {
        rig.Feed.SearchWindowOpened();
        rig.Feed.ReceiveOfferings(Page(200 + request, 0, 10));
      }
      answers.Add(rig.Answers);
    }

    // Seed 4 rolls Clean Numbers, Clean Numbers, a match, a match, a 1-gil pinch, Clean
    // Numbers, a match, a match - against the 1696 front.
    Assert.Equal(new[] { 1675, 1675, 1696, 1696, 1695, 1675, 1696, 1696 }, answers[0]);
    Assert.Equal(answers[0], answers[1]);
  }

  [Fact]
  public void AnOfferingsBatchForAnotherItem_IsIgnoredWhileSellWindowExpectsB_AndFeedStaysArmed()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Feed.SellWindowOpened(itemIsHq: false, expectedItemId: Real.Item);
    rig.Feed.SearchWindowOpened();

    // Item A (4242) arrives first while item B (Real.Item) is open in the sell window.
    rig.Feed.ReceiveOfferings(Page(101, 0, 10, itemId: 4242));

    Assert.Empty(rig.Answers);
    Assert.Equal((0u, 0), (rig.Feed.BoardItemId, rig.Feed.CurrentBoardDepth));
    Assert.Contains(rig.Log, l => l.Contains("4242", StringComparison.Ordinal) && l.Contains(Real.Item.ToString(), StringComparison.Ordinal));

    // Item B arrives next: the feed stayed armed and prices item B cleanly.
    rig.Feed.ReceiveOfferings(Page(102, 0, 10));

    Assert.Equal(new[] { 1695 }, rig.Answers);
    Assert.Equal((Real.Item, 10), (rig.Feed.BoardItemId, rig.Feed.CurrentBoardDepth));
  }

  [Fact]
  public void ExpectItem_GuardsOfferingsUntilClearHistoryResetsIt()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Feed.SellWindowOpened(itemIsHq: false);
    rig.Feed.ExpectItem(Real.Item);
    rig.Feed.SearchWindowOpened();

    rig.Feed.ReceiveOfferings(Page(101, 0, 10, itemId: 4242));
    Assert.Empty(rig.Answers);

    rig.Feed.ReceiveOfferings(Page(102, 0, 10));
    Assert.Equal(new[] { 1695 }, rig.Answers);

    // ClearHistory resets the expected item id too, so a subsequent unguarded query is not blocked.
    rig.Feed.ClearHistory();
    rig.Feed.SearchWindowOpened();
    rig.Feed.ReceiveOfferings(Page(103, 0, 10, itemId: 4242));
    Assert.Equal(new[] { 1695, 1695 }, rig.Answers);
  }

  [Fact]
  public void ReplayBoard_ReadsOptionalItemIdFromSellWindowOpened_AndReplaysLegacyPayloadsCleanly()
  {
    var legacyRig = new Rig(Real.SeenAt);
    var legacyRecord = new Scrooge.Recording.CapsuleRecord(
      1, 0, 0, BoardFeed.Door, BoardFeed.SellWindowOpenedKind,
      JsonDocument.Parse("{\"itemIsHq\":false}").RootElement);
    Scrooge.Replaying.ReplayBoard.Feed(legacyRig.Feed, legacyRecord);
    legacyRig.Feed.SearchWindowOpened();
    legacyRig.Feed.ReceiveOfferings(Page(101, 0, 10, itemId: 4242));
    Assert.Equal(new[] { 1695 }, legacyRig.Answers);

    var typedRig = new Rig(Real.SeenAt);
    var typedRecord = new Scrooge.Recording.CapsuleRecord(
      2, 0, 0, BoardFeed.Door, BoardFeed.SellWindowOpenedKind,
      JsonDocument.Parse($"{{\"itemIsHq\":false,\"itemId\":{Real.Item}}}").RootElement);
    Scrooge.Replaying.ReplayBoard.Feed(typedRig.Feed, typedRecord);
    typedRig.Feed.SearchWindowOpened();
    typedRig.Feed.ReceiveOfferings(Page(102, 0, 10, itemId: 4242));
    Assert.Empty(typedRig.Answers);
    typedRig.Feed.ReceiveOfferings(Page(103, 0, 10));
    Assert.Equal(new[] { 1695 }, typedRig.Answers);
  }

  [Fact]
  public void SellWindowOpened_DisarmsPriorSearchRequest_UntilSellPanelOpensSearch()
  {
    var rig = new Rig(Real.SeenAt);

    // An earlier manual MB search armed the feed.
    rig.Feed.SearchWindowOpened();

    // Opening a sell panel (even with expectedItemId == 0) must disarm that prior search.
    rig.Feed.SellWindowOpened(itemIsHq: false, expectedItemId: 0);
    rig.Feed.ReceiveOfferings(Page(101, 0, 10));
    Assert.Empty(rig.Answers);

    // Once the sell panel itself opens Compare Prices / search, the next batch answers normally.
    rig.Feed.SearchWindowOpened();
    rig.Feed.ReceiveOfferings(Page(102, 0, 10));
    Assert.Equal(new[] { 1695 }, rig.Answers);
  }

  [Fact]
  public void TryConfirmEmptyBoard_ConfirmsWhenFreshHistoryArrivedAndZeroListingsExist()
  {
    var rig = new Rig(Real.SeenAt);
    rig.Game.BoardList = new BoardListState(Real.Item, 0, []);
    var feed = rig.Feed;

    feed.SellWindowOpened(itemIsHq: true, expectedItemId: Real.Item);
    feed.ExpectItem(Real.Item);
    feed.SearchWindowOpened();
    feed.ReceiveHistory(History(Real.Item));

    Assert.True(feed.TryConfirmEmptyBoard(Real.Item));
    Assert.Equal(new[] { -1 }, rig.Answers);
    Assert.Equal((Real.Item, 0, (int?)0), (feed.BoardItemId, feed.CurrentBoardDepth, feed.BoardTotal));
    Assert.True(feed.CurrentBoardComplete);
    Assert.Empty(feed.GetBoard(Real.Item, hqOnly: true));

    // Once disarmed, a repeat confirm returns false and does not emit a second answer.
    Assert.False(feed.TryConfirmEmptyBoard(Real.Item));
    Assert.Single(rig.Answers);

    // Downstream lane pricing evaluates the confirmed zero-listing board as EmptyBoard.
    var (answer, _) = PriceLikeThePinch(feed, rig, currentPrice: null);
    Assert.Equal(LaneOutcome.EmptyBoard, answer.Decision.Outcome);
  }

  [Fact]
  public void TryConfirmEmptyBoard_RefusesWithoutFreshHistoryOrWhenProxyHoldsListings()
  {
    var rig = new Rig(Real.SeenAt);
    var feed = rig.Feed;

    feed.SellWindowOpened(itemIsHq: true, expectedItemId: Real.Item);
    feed.SearchWindowOpened();

    // No history packet received yet: server may simply be silent.
    Assert.False(feed.TryConfirmEmptyBoard(Real.Item));
    Assert.Empty(rig.Answers);

    // Wrong item history does not confirm our queried item.
    feed.ReceiveHistory(History(itemId: 99999));
    Assert.False(feed.TryConfirmEmptyBoard(Real.Item));

    // Re-arming via ExpectItem clears prior history confirmation until a fresh reply arrives.
    feed.ReceiveHistory(History(Real.Item));
    feed.ExpectItem(Real.Item);
    Assert.False(feed.TryConfirmEmptyBoard(Real.Item));

    // Fresh history arrived, but the client proxy holds listings for this item: do not call empty.
    feed.ReceiveHistory(History(Real.Item));
    rig.Game.BoardList = Proxy();
    Assert.False(feed.TryConfirmEmptyBoard(Real.Item));
    Assert.Empty(rig.Answers);
  }
}
