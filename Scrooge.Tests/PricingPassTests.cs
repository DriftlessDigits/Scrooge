using System.Globalization;
using Scrooge.Windows;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE PRICING PASS'S DECISION, pinned branch by branch (round capsule 5). Every test
/// calls <see cref="PricingPass.Decide"/> - the very function
/// <c>ItemPricingPipeline.SetNewPrice</c> calls between its door and its apply - with a
/// snapshot built the way the door builds one, and reads the verdict the apply side
/// carries out. The expected sentences are written out from the old pass's composition
/// (the pre-split <c>ItemPricingPipeline</c> and <c>Communicator.Print*</c> bodies), not
/// derived from the new code.
/// </summary>
public class PricingPassTests
{
  private const long Now = 1_790_000_000;
  private const long Day = 86_400;
  private const string Name = "Test Ingot";

  /// <summary>One snapshot's worth of inputs, every lookup counted.</summary>
  private sealed class Rig
  {
    public readonly FakeClock Clock = FakeClock.AtUnix(Now);
    public List<LaneSale> Tape = [];
    public List<LaneListing> BoardRows = [];
    public IReadOnlyList<LaneSale>? Community;
    public (int Price, long Timestamp)? OwnSale;
    public FakeDice Dice = new();
    public FreshBoardRead? Fresh;
    public HashSet<uint> Banned = [];
    public PricingSettings Settings = Shipped;
    public int TapeReads, BoardReads, CommunityReads, VelocityReads, OwnSaleReads, FreshReads;

    public PricingSnapshot Snapshot(RunMode? mode, PricingItem? item, int panelAsk = 0, int? hotKey = null)
      => new()
      {
        Mode = mode,
        RawName = Name,
        CleanName = Name,
        Panel = item == null ? new PanelIdentity(100, false) : new PanelIdentity(item.ItemId, item.IsHq),
        PanelAsk = panelAsk,
        Item = item,
        HotKeyPrice = hotKey,
        Settings = Settings,
        BannedItemIds = Banned,
        BoardTotal = BoardRows.Count,
        RoundRunId = 42,
        Clock = Clock,
        Reads = new PassReads
        {
          Tape = _ => { TapeReads++; return Tape; },
          Board = (_, _) => { BoardReads++; return BoardRows.ToList(); },
          Community = _ => { CommunityReads++; return Community; },
          FallbackVelocity = (_, _) => { VelocityReads++; return null; },
          OwnLastSale = (_, _) => { OwnSaleReads++; return OwnSale; },
          Dice = Dice,
          FreshBoard = (_, _) => { FreshReads++; return Fresh; },
        },
      };
  }

  /// <summary>The knobs at Configuration's shipped defaults.</summary>
  private static readonly PricingSettings Shipped = new()
  {
    UpwardRepriceMultiplier = 3.0f,
    LaneMinHistorySamples = RoutingDefaults.MinHistorySamples,
    LaneHalfLifeDays = 30,
    HqPremiumPercent = 25,
    SeatBudget = 4,
    HqPricing = true,
    PriceFloorMode = PriceFloorMode.None,
    MinimumListingPrice = 0,
    UndercutMode = UndercutMode.FixedAmount,
    UndercutAmount = 1,
    HumanizedMaxPinch = 3,
    UndercutSelf = false,
    EnableMaxPriceIncreaseCap = false,
    MaxPriceIncreasePercentage = 50f,
    StalePriceDays = 30,
    AutoVendorSellOnPriceCheckFail = false,
  };

  private static PricingItem Item(int? listed = null, bool hq = false, uint id = 100, int vendor = 10)
    => new()
    {
      SlotIndex = 3,
      ItemId = id,
      ItemName = Name,
      IsHq = hq,
      Quantity = 1,
      RetainerName = "Retainer A",
      CurrentListingPrice = listed,
      VendorPrice = vendor,
    };

  /// <summary>Five NQ sales at 1,000, a day apart: a tape that speaks.</summary>
  private static List<LaneSale> GoodTape()
    => Enumerable.Range(1, 5).Select(d => new LaneSale(1000, Now - d * Day, false)).ToList();

  /// <summary>Three foreign sellers in a cluster from 1,000.</summary>
  private static List<LaneListing> Cluster() => [new(1000, false), new(1010, false), new(1020, false)];

  /// <summary>A rig over a market that prices: the cluster, and a tape that agrees with it.</summary>
  private static Rig Priced()
  {
    var rig = new Rig { Tape = GoodTape(), BoardRows = Cluster() };
    return rig;
  }

  /// <summary>A rig over a genuinely silent market: nobody on the board, nothing on the tape.</summary>
  private static Rig Silent() => new();

  /// <summary>Pins chat's N0 to the separators the sentences are written with.</summary>
  private sealed class EnglishCulture : IDisposable
  {
    private readonly CultureInfo _was = CultureInfo.CurrentCulture;
    public EnglishCulture() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
    public void Dispose() => CultureInfo.CurrentCulture = _was;
  }

  // --- The plain write --------------------------------------------------------

  [Fact]
  public void APinchWrite_UndercutsTheCluster_AndSaysTheMoveInTheOldWords()
  {
    using var _ = new EnglishCulture();
    var rig = Priced();
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 1100)));

    Assert.Equal(PassOutcome.Repriced, v.Outcome);
    Assert.Equal(PanelClose.Confirm, v.Close);
    Assert.Equal(999, v.Ask);
    Assert.Equal(new PriceCacheEntry(Name, 999), v.PriceCache);
    Assert.Equal(PassCounter.Adjusted, v.Counter);
    Assert.Equal(LaneOutcome.Undercut, v.Final!.Lane!.Outcome);
    Assert.Equal((PricingResult.Applied, (int?)999), (v.Final.Result, v.Final.FinalPrice));
    Assert.Equal((PricingResult.Pending, (int?)999), (v.Priced!.Result, v.Priced.FinalPrice));

    // The old PrintPriceUpdate: link + ": Pinching from 1,100 to 999 gil, a cut of 9.18%";
    // its unlinked spelling has no "gil".
    var chat = Assert.Single(v.Chat);
    Assert.Equal((ChatGate.PriceAdjustments, false, (string?)null), (chat.Gate, chat.IsError, chat.Before));
    Assert.Equal(": Pinching from 1,100 to 999 gil, a cut of 9.18%", chat.After);
    Assert.Equal("Test Ingot: Pinching from 1,100 to 999, a cut of 9.18%", chat.Unlinked);

    // An Undercut has nothing to say in the run log (PricingVoice.LaneOutcomeEntry).
    Assert.Empty(v.Rows);
    Assert.Equal(["Setting new price"], v.LogLines.Select(l => l.Text));

    // Order is the old pass's: log, cache, the ask, chat, counter.
    Assert.Equal([typeof(PluginLogLine), typeof(PriceCacheEntry), typeof(AskWrite), typeof(ChatPrint), typeof(CounterBump)],
      v.Effects.Select(e => e.GetType()));

    // The lookups: tape and board once, no community or own-sale read; a fixed-amount
    // undercut rolls nothing.
    Assert.Equal((1, 1, 0, 0), (rig.TapeReads, rig.BoardReads, rig.CommunityReads, rig.OwnSaleReads));
    Assert.Empty(rig.Dice.Asked);
    Assert.False(v.Final.CommunityQueued);
  }

  [Fact]
  public void TheUndercut_WritesInTheSnapshotsStyle_OnTheSnapshotsDice_InTheFeedsOrder()
  {
    // Humanized: Next(3) picks the style (0 = pinch), then Next(1, max + 1) the pinch -
    // the board feed's own write, rolled on the snapshot's dice, under the snapshot's
    // knobs. The receipt's posture is composed from the same knobs.
    var rig = Priced();
    rig.Dice = new FakeDice(0, 2);
    rig.Settings = Shipped with { UndercutMode = UndercutMode.Humanized, HumanizedMaxPinch = 3 };
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 1100)));

    Assert.Equal(998, v.Ask);
    Assert.Equal([(0, 3), (1, 4)], rig.Dice.Asked);
    Assert.Equal(UndercutPosture.Compose(UndercutMode.Humanized, 1, false, false, 50f, 3.0f), v.Receipt!.UndercutPosture);
  }

  [Fact]
  public void TheReceipt_CarriesTheAnchorNotTheWrite_AndGradesFirst()
  {
    var rig = Priced();
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 1100)));

    var r = v.Receipt!;
    Assert.Equal((100u, false, "Retainer A", (string?)null), (r.ItemId, r.IsHq, r.RetainerName, r.ArmId));
    Assert.Equal(1000, r.DecidedPrice); // the anchor - PricingPassEnding trues it up to the write
    Assert.Equal("Undercut", r.Outcome);
    Assert.Equal(v.Final!.Lane!.Evidence, r.Evidence);
    Assert.Equal(UndercutPosture.Compose(UndercutMode.FixedAmount, 1, false, false, 50f, 3.0f), r.UndercutPosture);
    Assert.Equal(GoodTape().Select(s => new ReceiptGrading.Settle(s.UnitPrice, s.Timestamp)), r.GradeSettles);
    Assert.Equal([1000L, 1010L, 1020L], r.GradeForeignAsks);
    Assert.Equal(3, r.Coordinates.BoardDepth);

    // The evidence the held flags remember: standing 1,100, five sales, newest a day ago, cheapest 1,000.
    Assert.Equal(new StandingMemory.EvidenceSnapshot(1100, 5, Now - Day, 1000), v.Final.LaneEvidence);
  }

  [Fact]
  public void AnEmptyBoard_ListsTheLanePriceAsIs_RollsNoDice_AndSaysTheOutcome()
  {
    // Humanized, with no rolls scripted: a lane price that rolled would throw.
    var rig = new Rig { Tape = GoodTape(), Settings = Shipped with { UndercutMode = UndercutMode.Humanized } };
    var item = Item(listed: 900);
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, item));

    Assert.Equal(LaneOutcome.EmptyBoard, v.Final!.Lane!.Outcome);
    Assert.Empty(rig.Dice.Asked);

    // The lane row lands after the write, priced off the final ask (the old
    // LogLaneOutcome, through PricingVoice.LaneOutcomeEntry): the five sales at 1,000
    // list at the band's top, and the row says the move and the seat (our 900 already
    // stood first on an empty queue, so MoveClause says "still").
    Assert.Equal(1000, v.Ask);
    var row = Assert.Single(v.Rows);
    Assert.Equal((ItemOutcome.EmptyBoard, Name, "Reprice: From 900 to 1,000, still 1st in line."),
      (row.Outcome, row.Name, row.Line));
    Assert.StartsWith("sells at 1,000", row.Hover);
    Assert.IsType<RunLogRow>(v.Effects[^1]);
  }

  // --- The kept ask -----------------------------------------------------------

  [Fact]
  public void AKeptAsk_CountsHeld_AndSaysNothingInChat()
  {
    var rig = Priced();
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 999)));

    Assert.Equal(PassOutcome.Kept, v.Outcome);
    Assert.Equal(PanelClose.Confirm, v.Close);
    Assert.Equal(999, v.Ask);
    Assert.Equal(PassCounter.Held, v.Counter);
    Assert.Empty(v.Chat);  // PrintPriceUpdate said nothing on an unmoved ask
    Assert.Empty(v.Flags); // 999 is no crasher in front of a 1,000 line
  }

  [Fact]
  public void AKeptAskThatReadsAsTheCrasher_RaisesTheCrasherSeatFlag_InTheOldWords()
  {
    using var _ = new EnglishCulture();
    // The write lands on our own 500 (a 500-gil fixed undercut off the 1,000 front)
    // while three real sellers stand from 1,000.
    var rig = Priced();
    rig.Settings = Shipped with { UndercutAmount = 500 };
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 500)));

    Assert.Equal(PassOutcome.Kept, v.Outcome);
    Assert.Equal(PassCounter.Held, v.Counter);
    var flag = Assert.Single(v.Flags);
    Assert.Equal("crasher_seat", flag.Reason);
    Assert.Equal("You read as the crasher here - your 500 stands alone, and the 3 real sellers "
      + "behind you start 100% higher at 1,000. A lone lowball puts no pressure on them, and a "
      + "buyer takes your discount first. Raise?", flag.Detail);
    Assert.Equal((100u, false, "Retainer A", 3, 500, 1000), (flag.ItemId, flag.IsHq, flag.RetainerName, flag.SlotIndex, flag.OldPrice, flag.FlaggedPrice));
    Assert.Equal(StandingMemory.ScopeTag(StandingMemory.FlagScope.Board), flag.Scope);
    Assert.Equal((v.Final!.LaneEvidence, 3), (flag.Evidence, flag.MinHistorySamples));

    // Counter, then the flag (the old IncrementHeld; PersistCrasherSeatFlag).
    var types = v.Effects.Select(e => e.GetType()).ToList();
    Assert.True(types.IndexOf(typeof(CounterBump)) < types.IndexOf(typeof(FlagRaise)));
  }

  // --- The capped climb ------------------------------------------------------

  [Fact]
  public void ARaisePastTheCap_ClampsAndClimbs_AndKeepsTheProposal()
  {
    using var _ = new EnglishCulture();
    var rig = Priced();
    rig.Settings = Shipped with { EnableMaxPriceIncreaseCap = true };
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 500)));

    Assert.Equal(PassOutcome.Capped, v.Outcome);
    Assert.Equal(PanelClose.Confirm, v.Close);
    Assert.Equal(750, v.Ask);                                // max(501, floor(500 * 1.5))
    Assert.Equal(new PriceCacheEntry(Name, 999), v.PriceCache);
    Assert.Equal(PassCounter.Adjusted, v.Counter);
    Assert.Equal(": Pinching from 500 to 750 gil, an increase of 50%", Assert.Single(v.Chat).After);
    var row = Assert.Single(v.Rows);
    Assert.Equal(ItemOutcome.RepriceCapped, row.Outcome);
    Assert.Equal("Reprice: From 500 to 750, climbing toward 999 - capped, one step per pinch.", row.Line);
    Assert.Equal((PricingResult.Applied, (float?)50f, (int?)999, (int?)999),
      (v.Final!.Result, v.Final.PriceChangePercent, v.Final.RejectedPrice, v.Final.FinalPrice));
    Assert.Empty(v.LogLines); // the capped write never said "Setting new price"
  }

  [Fact]
  public void ACappedRaise_CachesUncappedTarget_SoLaterRetainersApplyTheirOwnCap()
  {
    var rig = new Rig
    {
      Tape = Enumerable.Range(1, 5).Select(d => new LaneSale(2000, Now - d * Day, false)).ToList(),
      BoardRows = [new(2001, false)],
      Settings = Shipped with { EnableMaxPriceIncreaseCap = true, MaxPriceIncreasePercentage = 50f },
    };

    var vA = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 500)));
    Assert.Equal((PassOutcome.Capped, PanelClose.Confirm, (int?)750), (vA.Outcome, vA.Close, vA.Ask));
    Assert.Equal(new PriceCacheEntry(Name, 2000), vA.PriceCache);

    var retainerB = Item(listed: 1800);
    retainerB.RetainerName = "Retainer B";
    retainerB.FromPriceCache = true;
    retainerB.FinalPrice = vA.PriceCache!.Price;
    var vB = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, retainerB));
    Assert.Equal((PassOutcome.Repriced, PanelClose.Confirm, (int?)2000), (vB.Outcome, vB.Close, vB.Ask));

    var retainerC = Item(listed: 600);
    retainerC.RetainerName = "Retainer C";
    retainerC.FromPriceCache = true;
    retainerC.FinalPrice = vA.PriceCache!.Price;
    var vC = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, retainerC));
    Assert.Equal((PassOutcome.Capped, PanelClose.Confirm, (int?)900), (vC.Outcome, vC.Close, vC.Ask));
    Assert.Equal(new PriceCacheEntry(Name, 2000), vC.PriceCache);
  }

  [Fact]
  public void TheCap_IsThePinchsAlone_AndABypassedRepriceRidesPastIt()
  {
    var capped = Shipped with { EnableMaxPriceIncreaseCap = true };

    var bypass = Item(listed: 500);
    bypass.BypassPriceGuards = true;
    var rig = Priced();
    rig.Settings = capped;
    Assert.Equal((PassOutcome.Repriced, (int?)999), Outcome(PricingPass.Decide(rig.Snapshot(RunMode.Pinch, bypass))));

    var hotkey = Priced();
    hotkey.Settings = capped;
    Assert.Equal((PassOutcome.Listed, (int?)999),
      Outcome(PricingPass.Decide(hotkey.Snapshot(null, Item(), panelAsk: 500))));

    static (PassOutcome, int?) Outcome(PricingVerdict v) => (v.Outcome, v.Ask);
  }

  // --- Thin history ----------------------------------------------------------

  [Fact]
  public void ASilentMarket_HoldsAtThePinch_ConfirmsTheStandingAsk_AndFlagsTheBoard()
  {
    using var _ = new EnglishCulture();
    var rig = Silent();
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 700)));

    Assert.Equal(PassOutcome.LaneHeld, v.Outcome);
    Assert.Equal(PanelClose.Confirm, v.Close); // the standing ask is kept
    Assert.Null(v.Ask);
    Assert.Null(v.Counter);
    Assert.Equal((PricingResult.LaneHeld, (int?)null), (v.Final!.Result, v.Final.FinalPrice));

    // The miss queued a community fetch, and the evidence says so.
    Assert.Equal(1, rig.CommunityReads);
    Assert.True(v.Final.CommunityQueued);
    const string evidence = "nothing on the board and no sales in window, need 3 to judge the board. "
      + "Flagged for a ruling. Checking community sales history — will retry next pinch.";

    // Row, chat, flag - the old LaneHeld branch's order.
    Assert.Equal([typeof(RunLogRow), typeof(ChatPrint), typeof(FlagRaise)], v.Effects.Select(e => e.GetType()));
    var row = Assert.Single(v.Rows);
    Assert.Equal((ItemOutcome.LaneHeld, "Skip: Left at 700. Not enough sales to judge the board against."),
      (row.Outcome, row.Line));
    Assert.Equal(RunLogVoice.Skip(700, RunLogVoice.Reasons.TooFewSales, v.Final.Lane!.Census, evidence).Hover, row.Hover);
    var chat = Assert.Single(v.Chat);
    Assert.Equal(": Held - Not enough sales to judge the board against.", chat.After);
    Assert.Equal("Test Ingot: Held - Not enough sales to judge the board against.", chat.Unlinked);
    var flag = Assert.Single(v.Flags);
    Assert.Equal(("lane_held", $"Held (not enough sales) - {evidence}", 700, 0),
      (flag.Reason, flag.Detail, flag.OldPrice, flag.FlaggedPrice));
    Assert.Equal(StandingMemory.ScopeTag(StandingMemory.FlagScope.Board), flag.Scope);
  }

  [Fact]
  public void ASilentMarket_AtTheHawk_CancelsAndFlagsTheInventory()
  {
    var v = PricingPass.Decide(Silent().Snapshot(RunMode.Hawk, Item()));

    Assert.Equal((PassOutcome.LaneHeld, PanelClose.Cancel, (int?)null), (v.Outcome, v.Close, v.Ask));
    var flag = Assert.Single(v.Flags);
    Assert.Equal(StandingMemory.ScopeTag(StandingMemory.FlagScope.Inventory), flag.Scope);
    Assert.Equal("Skip: Nothing posted. Not enough sales to judge the board against.", Assert.Single(v.Rows).Line);
  }

  [Fact]
  public void ABoardThatNeverAnswered_HoldsAcrossPinchHawkAndRecon_AndNeverPricesOffTapeOrOwnSale()
  {
    using var _ = new EnglishCulture();
    static Rig TwentySalesSilentBoard(bool autoVendor = false)
    {
      var rig = new Rig
      {
        Tape = Enumerable.Range(1, 20).Select(d => new LaneSale(1000, Now - d * Day, false)).ToList(),
        BoardRows = [],
        OwnSale = (800, Now - Day),
        Settings = Shipped with { AutoVendorSellOnPriceCheckFail = autoVendor },
      };
      return rig;
    }

    // Pinch: confirms (keeps old ask), flags lane_held with "Held (board didn't answer)",
    // writes no receipt, and reads neither tape, board, nor own sale.
    var pinchRig = TwentySalesSilentBoard();
    var pinchItem = Item(listed: 1100);
    pinchItem.MbTimedOut = true;
    pinchItem.MbAttempts = 4;
    var pinch = PricingPass.Decide(pinchRig.Snapshot(RunMode.Pinch, pinchItem));
    Assert.Equal((PassOutcome.LaneHeld, PanelClose.Confirm, (int?)null), (pinch.Outcome, pinch.Close, pinch.Ask));
    Assert.Equal((PricingResult.LaneHeld, (int?)null), (pinch.Final!.Result, pinch.Final.FinalPrice));
    Assert.Null(pinch.Receipt);
    Assert.Equal((0, 0, 0), (pinchRig.TapeReads, pinchRig.BoardReads, pinchRig.OwnSaleReads));
    Assert.Equal("Skip: Left at 1,100. The market board didn't respond - trying again next pinch.",
      Assert.Single(pinch.Rows).Line);
    var pinchFlag = Assert.Single(pinch.Flags);
    Assert.Equal(("lane_held",
        "Held (board didn't answer) - market board didn't respond (4 attempts) - held; will retry next pinch.",
        StandingMemory.ScopeTag(StandingMemory.FlagScope.Board)),
      (pinchFlag.Reason, pinchFlag.Detail, pinchFlag.Scope));

    // Hawk: cancels (never posts and never falls back to VendorSell), flags inventory lane_held.
    var hawkRig = TwentySalesSilentBoard(autoVendor: true);
    var hawkItem = Item();
    hawkItem.MbTimedOut = true;
    hawkItem.MbAttempts = 4;
    var hawk = PricingPass.Decide(hawkRig.Snapshot(RunMode.Hawk, hawkItem));
    Assert.Equal((PassOutcome.LaneHeld, PanelClose.Cancel, (int?)null), (hawk.Outcome, hawk.Close, hawk.Ask));
    Assert.Equal((PricingResult.LaneHeld, (int?)null), (hawk.Final!.Result, hawk.Final.FinalPrice));
    Assert.Null(hawk.Receipt);
    Assert.Equal((0, 0, 0), (hawkRig.TapeReads, hawkRig.BoardReads, hawkRig.OwnSaleReads));
    Assert.Equal("Skip: Nothing posted. The market board didn't respond - trying again next pinch.",
      Assert.Single(hawk.Rows).Line);
    var hawkFlag = Assert.Single(hawk.Flags);
    Assert.Equal(("lane_held",
        "Held (board didn't answer) - market board didn't respond (4 attempts) - held; will retry next pinch.",
        StandingMemory.ScopeTag(StandingMemory.FlagScope.Inventory)),
      (hawkFlag.Reason, hawkFlag.Detail, hawkFlag.Scope));

    // Recon: cancels, flags inventory lane_held, writes a Recon Hold row, and banks NO LookBank
    // so the item stays stale for the next recon.
    var reconRig = TwentySalesSilentBoard();
    var reconItem = Item();
    reconItem.MbTimedOut = true;
    reconItem.MbAttempts = 4;
    var recon = PricingPass.Decide(reconRig.Snapshot(RunMode.Recon, reconItem));
    Assert.Equal((PassOutcome.Reconned, PanelClose.Cancel, (int?)null), (recon.Outcome, recon.Close, recon.Ask));
    Assert.Equal(PricingResult.Reconned, recon.Final!.Result);
    Assert.Null(recon.Receipt);
    Assert.Null(recon.Look);
    Assert.Equal((0, 0, 0), (reconRig.TapeReads, reconRig.BoardReads, reconRig.OwnSaleReads));
    Assert.Equal([typeof(FlagRaise), typeof(RunLogRow)], recon.Effects.Select(e => e.GetType()));
    var reconRow = Assert.Single(recon.Rows);
    Assert.Equal((ItemOutcome.Reconned, "Bag Scan: Hold. The market board didn't respond - trying again next pinch."),
      (reconRow.Outcome, reconRow.Line));
    var reconFlag = Assert.Single(recon.Flags);
    Assert.Equal(("lane_held",
        "Held (board didn't answer) - market board didn't respond (4 attempts) - held; will retry next pinch.",
        StandingMemory.ScopeTag(StandingMemory.FlagScope.Inventory)),
      (reconFlag.Reason, reconFlag.Detail, reconFlag.Scope));
  }

  [Fact]
  public void ATriageBypass_BeatsTheHold_AndRidesTheFirstPassPrice()
  {
    var item = Item(listed: 700);
    item.BypassPriceGuards = true;
    item.FinalPrice = 650; // the first pass's answer
    var v = PricingPass.Decide(Silent().Snapshot(RunMode.Pinch, item));

    Assert.Equal((PassOutcome.Repriced, (int?)650), (v.Outcome, v.Ask));
    Assert.Equal(LaneOutcome.HeldThinHistory, v.Final!.Lane!.Outcome);
  }

  // --- The own-sale fallback --------------------------------------------------

  [Fact]
  public void ASilentMarket_PricesOffTheOwnLastSale_AndSaysSo()
  {
    using var _ = new EnglishCulture();
    var rig = Silent();
    rig.OwnSale = (800, Now - 3 * Day);
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 700)));

    Assert.Equal((PassOutcome.Repriced, (int?)800), (v.Outcome, v.Ask));
    Assert.Equal((PricingResult.Pending, (int?)800), (v.Priced!.Result, v.Priced.FinalPrice));
    var chats = v.Chat.ToList();
    Assert.Equal(2, chats.Count);
    Assert.Equal(": Market is silent - using your own sale history (800 gil, sold 3d ago)", chats[0].After);
    Assert.Equal("Test Ingot: Market is silent - using your own sale history (800 gil, sold 3d ago)", chats[0].Unlinked);
    Assert.Equal(": Pinching from 700 to 800 gil, an increase of 14.29%", chats[1].After);
    Assert.IsType<ChatPrint>(v.Effects[0]); // the fallback speaks before the act
    Assert.Empty(v.Flags);
  }

  [Fact]
  public void AStaleOwnSale_DoesNotPrice_AndTheItemHolds()
  {
    var rig = Silent();
    rig.OwnSale = (800, Now - 40 * Day);
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 700)));
    Assert.Equal((PassOutcome.LaneHeld, 1), (v.Outcome, rig.OwnSaleReads));

    var unlimited = Silent();
    unlimited.OwnSale = (800, Now - 40 * Day);
    unlimited.Settings = Shipped with { StalePriceDays = 0 };
    Assert.Equal(800, PricingPass.Decide(unlimited.Snapshot(RunMode.Pinch, Item(listed: 700))).Ask);
  }

  [Fact]
  public void AnOwnSaleBelowTheFloor_IsRefused_AndEmitsNoFallbackLine()
  {
    using var _ = new EnglishCulture();
    var rig = Silent();
    rig.OwnSale = (40, Now - 3 * Day);
    rig.Settings = Shipped with { MinimumListingPrice = 75 };

    var pinch = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 120)));
    Assert.Equal((PassOutcome.BelowFloor, PanelClose.Cancel, (int?)null), (pinch.Outcome, pinch.Close, pinch.Ask));
    Assert.Equal((PricingResult.BelowFloor, (int?)null, (int?)40),
      (pinch.Final!.Result, pinch.Final.FinalPrice, pinch.Final.RejectedPrice));
    var pinchChat = Assert.Single(pinch.Chat);
    Assert.Equal((ChatGate.Errors, true, ": Market price (40g) is below your 75g minimum."),
      (pinchChat.Gate, pinchChat.IsError, pinchChat.After));
    Assert.Null(pinch.PriceCache);

    var hawk = PricingPass.Decide(rig.Snapshot(RunMode.Hawk, Item()));
    Assert.Equal((PassOutcome.BelowFloor, PanelClose.Cancel, (int?)null), (hawk.Outcome, hawk.Close, hawk.Ask));
    Assert.Equal((PricingResult.BelowFloor, (int?)null, (int?)40),
      (hawk.Final!.Result, hawk.Final.FinalPrice, hawk.Final.RejectedPrice));
    var hawkChat = Assert.Single(hawk.Chat);
    Assert.Equal((ChatGate.Errors, true, ": Market price (40g) is below your 75g minimum."),
      (hawkChat.Gate, hawkChat.IsError, hawkChat.After));
    Assert.Null(hawk.PriceCache);
  }

  [Fact]
  public void TheFallback_AsksTheOwnSaleOnlyWhereTheMarketIsProvenSilent()
  {
    // A priced item never asks. A below-floor refusal never asks. A per-run cache hit
    // whose spine never ran (no board count, -1) never asks either - the gate's other
    // arm, a hold WITH listings, cannot be reached through the spine today (it holds
    // only on an empty queue).
    var priced = Priced();
    PricingPass.Decide(priced.Snapshot(RunMode.Pinch, Item(listed: 1100)));
    Assert.Equal(0, priced.OwnSaleReads);

    var floored = Priced();
    floored.Settings = Shipped with { MinimumListingPrice = 5000 };
    floored.OwnSale = (6000, Now - Day);
    PricingPass.Decide(floored.Snapshot(RunMode.Pinch, Item(listed: 1100)));
    Assert.Equal(0, floored.OwnSaleReads);

    var cacheHit = Silent();
    cacheHit.OwnSale = (800, Now - Day);
    var held = Item(listed: 700);
    held.FromPriceCache = true;
    held.Result = PricingResult.LaneHeld;
    var v = PricingPass.Decide(cacheHit.Snapshot(RunMode.Pinch, held));
    Assert.Equal((0, 0, PassOutcome.LaneHeld), (cacheHit.OwnSaleReads, cacheHit.TapeReads, v.Outcome));
  }

  // --- The floor ---------------------------------------------------------------

  [Fact]
  public void BelowTheFloor_TheWriteIsRefused_AndTheLineNamesTheBindingFloor()
  {
    using var _ = new EnglishCulture();
    var rig = Priced();
    rig.Settings = Shipped with { MinimumListingPrice = 5000 };
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 1100)));

    Assert.Equal((PassOutcome.BelowFloor, PanelClose.Cancel, (int?)null), (v.Outcome, v.Close, v.Ask));
    Assert.Equal((PricingResult.BelowFloor, (int?)null, (int?)999),
      (v.Final!.Result, v.Final.FinalPrice, v.Final.RejectedPrice));
    var chat = Assert.Single(v.Chat);
    Assert.Equal((ChatGate.Errors, true), (chat.Gate, chat.IsError));
    Assert.Equal(": Market price (999g) is below your 5,000g minimum.", chat.After);
    var row = Assert.Single(v.Rows);
    Assert.Equal((ItemOutcome.Skipped, "Skip: Left at 1,100. Market price (999g) is below your 5,000g minimum."),
      (row.Outcome, row.Line));
  }

  [Fact]
  public void BelowTheFloorAtTheHawk_WithAutoVendor_GoesToTheVendor_ButNeverUnderTheEnclave()
  {
    var vendoring = Priced();
    vendoring.Settings = Shipped with { MinimumListingPrice = 5000, AutoVendorSellOnPriceCheckFail = true };
    var v = PricingPass.Decide(vendoring.Snapshot(RunMode.Hawk, Item()));
    Assert.Equal((PassOutcome.VendorSell, PanelClose.Cancel), (v.Outcome, v.Close));
    Assert.Equal((PricingResult.VendorSell, (PricingResult?)PricingResult.BelowFloor),
      (v.Final!.Result, v.Final.VendorFallbackFrom));
    Assert.Equal(["[HawkRun] Price check failed — will vendor-sell"], v.LogLines.Select(l => l.Text));
    Assert.Empty(v.Chat);
    Assert.Empty(v.Rows);

    using var _ = new EnglishCulture();
    var doman = Priced();
    doman.Settings = Shipped with { PriceFloorMode = PriceFloorMode.DomanEnclave, AutoVendorSellOnPriceCheckFail = true };
    var refused = PricingPass.Decide(doman.Snapshot(RunMode.Hawk, Item(vendor: 600)));
    Assert.Equal((PassOutcome.BelowFloor, PricingResult.BelowFloor), (refused.Outcome, refused.Final!.Result));
    Assert.Equal(": Market price (999g) is below Doman Enclave (1,200g).", Assert.Single(refused.Chat).After);
  }

  [Fact]
  public void BelowTheFloorAtTheHawk_WithAutoVendorAndZeroVendorPrice_HoldsWithReasonSpoken()
  {
    using var _ = new EnglishCulture();
    // Moth Pupa shape: listable item with PriceLow == 0 under a 75 gil minimum floor.
    var vendoring = Priced();
    vendoring.Settings = Shipped with
    {
      PriceFloorMode = PriceFloorMode.Vendor,
      MinimumListingPrice = 75,
      AutoVendorSellOnPriceCheckFail = true,
    };
    vendoring.BoardRows = [new(50, false), new(55, false), new(60, false)];
    vendoring.Tape = Enumerable.Range(1, 5).Select(d => new LaneSale(55, Now - d * Day, false)).ToList();

    var v = PricingPass.Decide(vendoring.Snapshot(RunMode.Hawk, Item(vendor: 0)));

    Assert.Equal((PassOutcome.BelowFloor, PanelClose.Cancel), (v.Outcome, v.Close));
    Assert.Equal((PricingResult.BelowFloor, (int?)null), (v.Final!.Result, v.Final.FinalPrice));
    Assert.Equal(": Market price (49g) is below your 75g minimum.", Assert.Single(v.Chat).After);
    var row = Assert.Single(v.Rows);
    Assert.Equal((ItemOutcome.Skipped, "Skip: Nothing posted. Market price (49g) is below your 75g minimum."),
      (row.Outcome, row.Line));
  }

  // --- No data -----------------------------------------------------------------

  [Fact]
  public void NoPriceToSet_SaysTheBoardCameBackEmpty_InChatAndTheLog()
  {
    // An item the sheet could not name (id 0): the spine never runs, nothing prices.
    var v = PricingPass.Decide(Silent().Snapshot(RunMode.Pinch, Item(id: 0)));

    Assert.Equal((PassOutcome.NoData, PanelClose.Cancel, PricingResult.NoData), (v.Outcome, v.Close, v.Final!.Result));
    Assert.Equal(["SetNewPrice: No price to set"], v.LogLines.Select(l => l.Text));
    Assert.Equal(PassLogLevel.Warning, v.LogLines.Single().Level);
    var chat = Assert.Single(v.Chat);
    Assert.Equal((ChatGate.Errors, true, "No price to set for "), (chat.Gate, chat.IsError, chat.Before));
    Assert.Equal(" - Nothing came back from the board. Set it manually if you want it up.", chat.After);
    Assert.Equal("No price to set for Test Ingot - Nothing came back from the board. Set it manually if you want it up.", chat.Unlinked);
    var row = Assert.Single(v.Rows);
    Assert.Equal((ItemOutcome.NoData, Name, "Skip: Nothing posted. Nothing came back from the board."),
      (row.Outcome, row.Name, row.Line));
  }

  // --- The cached post -----------------------------------------------------------

  [Fact]
  public void ACachedPost_MeetingAPanelItWasNotBuiltFor_IsRefused_AndReadsNothing()
  {
    var item = Item();
    item.CachedPost = new CachedPostPlan(CachedPostRoute.PostCached, 100, IsHq: true, 900, Now - 3600, "fresh", ReceiptId: 77);
    var rig = Silent();
    rig.OwnSale = (800, Now - Day);
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Hawk, item));

    Assert.True(v.CachedRefused);
    Assert.Null(v.AdoptedReceiptId);
    Assert.Equal((PassOutcome.NoData, PanelClose.Cancel, (int?)null), (v.Outcome, v.Close, v.Ask));
    Assert.Null(v.Receipt);
    Assert.Equal((0, 0, 0, 0), (rig.TapeReads, rig.BoardReads, rig.OwnSaleReads, rig.FreshReads));
    Assert.Equal([
      "[Bell] Cached post refused: the panel opened on 100, the banked decision was for 100 HQ - nothing posted.",
      "SetNewPrice: No price to set",
    ], v.LogLines.Select(l => l.Text));
  }

  [Fact]
  public void AHawkPostFromALook_PostsTheBankedPrice_AdoptsItsReceipt_AndAsksNoBoard()
  {
    var item = Item();
    item.CachedPost = new CachedPostPlan(CachedPostRoute.PostCached, 100, IsHq: false, 900, Now - 7200, "fresh", ReceiptId: 77);
    var rig = Silent();
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Hawk, item));

    Assert.Equal((PassOutcome.Listed, PanelClose.Confirm, (int?)900), (v.Outcome, v.Close, v.Ask));
    Assert.Equal(77, v.AdoptedReceiptId);
    Assert.False(v.CachedRefused);
    Assert.Null(v.Receipt);
    Assert.Equal((PricingResult.Listed, (int?)900), (v.Final!.Result, v.Final.FinalPrice));
    Assert.Equal((0, 0, 1), (rig.TapeReads, rig.BoardReads, rig.FreshReads));
    var row = Assert.Single(v.Rows);
    Assert.Equal(RunLogRow.Of(ItemOutcome.PostedFromRecon, Name, CachedPostNote.Line(900, Now - 7200, Now)), row);
    Assert.Empty(v.Chat); // a fresh post has no price it changed from
    Assert.Equal(PassCounter.Adjusted, v.Counter);
    Assert.Null(v.PriceCache); // the hawk caches nothing
    Assert.IsType<RunLogRow>(v.Effects[0]); // the provenance row precedes the act
  }

  // --- The ban list ----------------------------------------------------------------

  [Fact]
  public void ABannedItem_KeepsItsAsk_AndTheRowSaysWhereItIs()
  {
    using var _ = new EnglishCulture();
    var rig = Priced();
    rig.Settings = Shipped with { UndercutMode = UndercutMode.Humanized }; // a roll would throw
    rig.Banned.Add(100);
    var item = Item(listed: 1500);
    item.MbPrice = 1400;
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Pinch, item));

    Assert.Equal((PassOutcome.Banned, PanelClose.Confirm, (int?)null), (v.Outcome, v.Close, v.Ask));
    Assert.Equal(PricingResult.Banned, v.Final!.Result);
    Assert.Equal(new RunLogRow(ItemOutcome.Banned, Name, "Listed at 1,500, MB at 1,400", null), Assert.Single(v.Effects));
    Assert.Equal((0, 0), (rig.TapeReads, rig.BoardReads));
    Assert.Empty(rig.Dice.Asked);

    // The HQ variant bans separately from NQ, and its row name stays clean without an HQ mark.
    var hq = Priced();
    hq.Banned.Add(ItemVariant.Encode(100, isHq: true));
    var hqv = PricingPass.Decide(hq.Snapshot(RunMode.Hawk, Item(hq: true)));
    Assert.Equal(PanelClose.Cancel, hqv.Close);
    Assert.Equal(new RunLogRow(ItemOutcome.Banned, Name, "Not listed, no MB data", null), Assert.Single(hqv.Effects));
    Assert.Equal(PricingResult.Pending, PricingPass.Decide(hq.Snapshot(RunMode.Hawk, Item())).Priced!.Result);

    // Recon cancels.
    Assert.Equal(PanelClose.Cancel, PricingPass.Decide(rig.Snapshot(RunMode.Recon, Item(listed: 1500))).Close);
  }

  [Fact]
  public void ABannedItem_ConfirmsOnlyOnPinch_AndCancelsOnHawkReconAndPostPinch()
  {
    var rig = Priced();
    rig.Banned.Add(100);

    Assert.Equal((PassOutcome.Banned, PanelClose.Confirm),
      CloseOf(PricingPass.Decide(rig.Snapshot(RunMode.Pinch, Item(listed: 1500), panelAsk: 1500))));
    Assert.Equal((PassOutcome.Banned, PanelClose.Cancel),
      CloseOf(PricingPass.Decide(rig.Snapshot(RunMode.Hawk, Item(), panelAsk: 1))));
    Assert.Equal((PassOutcome.Banned, PanelClose.Cancel),
      CloseOf(PricingPass.Decide(rig.Snapshot(null, Item(), panelAsk: 1))));
    Assert.Equal((PassOutcome.Banned, PanelClose.Cancel),
      CloseOf(PricingPass.Decide(rig.Snapshot(RunMode.Recon, Item(), panelAsk: 1))));

    static (PassOutcome, PanelClose) CloseOf(PricingVerdict v) => (v.Outcome, v.Close);
  }

  // --- Recon ------------------------------------------------------------------------

  [Fact]
  public void Recon_BanksThePricedLook_AgainstAMarkedReceipt_AndSpeaksAVerdict()
  {
    var rig = Priced();
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Recon, Item()));

    Assert.Equal((PassOutcome.Reconned, PanelClose.Cancel, (int?)null), (v.Outcome, v.Close, v.Ask));
    Assert.Equal("recon", v.Receipt!.ArmId);
    Assert.Equal((PricingResult.Pending, (int?)999), (v.Priced!.Result, v.Priced.FinalPrice));
    Assert.Equal(PricingResult.Reconned, v.Final!.Result);
    var lane = v.Final.Lane!;
    Assert.Equal(new LookBank(100, false, 999, "Undercut", lane.Evidence, 42, Now), v.Look);
    var row = Assert.Single(v.Rows);
    Assert.Equal(RunLogRow.Of(ItemOutcome.Reconned, Name,
      RunLogVoice.Recon(999, lane.Census, RunLogVoice.Reasons.NothingWorthStandingBehind, lane.Evidence)), row);
    Assert.StartsWith("Bag Scan: Would ask 999.", row.Line);
    Assert.Equal([typeof(LookBank), typeof(RunLogRow)], v.Effects.Select(e => e.GetType()));
  }

  [Fact]
  public void Recon_BanksAGuardRefusal_AsAHold_InTheGuardsOwnWords()
  {
    var rig = Priced();
    rig.Settings = Shipped with { MinimumListingPrice = 5000 };
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Recon, Item()));

    var look = v.Look!;
    Assert.Equal(((long?)null, "BelowFloor"), (look.Price, look.Outcome));
    Assert.Equal("Bag Scan: Hold. Market price (999g) is below your 5,000g minimum.",
      Assert.Single(v.Rows).Line);
  }

  [Fact]
  public void Recon_BanksAThinHold_InTheLanesWords_AndStillRaisesTheFlag()
  {
    var v = PricingPass.Decide(Silent().Snapshot(RunMode.Recon, Item()));

    Assert.Equal(((long?)null, "HeldThinHistory"), (v.Look!.Price, v.Look.Outcome));
    var flag = Assert.Single(v.Flags);
    Assert.Equal(("lane_held", StandingMemory.ScopeTag(StandingMemory.FlagScope.Inventory)), (flag.Reason, flag.Scope));
    Assert.Equal([typeof(FlagRaise), typeof(LookBank), typeof(RunLogRow)], v.Effects.Select(e => e.GetType()));
    Assert.Equal("Bag Scan: Hold. Not enough sales to judge the board against.", Assert.Single(v.Rows).Line);
  }

  [Fact]
  public void Recon_WithNoLane_BanksNothing_AndSaysTheItemStaysStale()
  {
    var item = Item();
    item.FromPriceCache = true;
    item.FinalPrice = 900;
    var v = PricingPass.Decide(Priced().Snapshot(RunMode.Recon, item));

    Assert.Null(v.Look);
    Assert.Null(v.Receipt);
    Assert.Equal(PricingResult.Reconned, v.Final!.Result);
    var line = Assert.Single(v.LogLines);
    Assert.Equal((PassLogLevel.Debug, "[Recon] Test Ingot: no lane decision this pass - nothing banked, stays stale"),
      (line.Level, line.Text));

    // No item at all: recon cancels and says nothing.
    var none = PricingPass.Decide(Priced().Snapshot(RunMode.Recon, null));
    Assert.Equal((PanelClose.Cancel, 0, (ItemLanding?)null), (none.Close, none.Effects.Count, none.Final));
  }

  /// <summary>Every branch's inputs, by name, under any mode.</summary>
  public static TheoryData<string> Branches() =>
    ["write", "kept", "crasher", "capped", "thin", "timedout", "fallback", "stale", "floor", "vendor", "nodata", "refused", "look", "banned", "hotkey", "hotkey-none"];

  private static PricingSnapshot Branch(string name, RunMode? mode)
  {
    var rig = name is "thin" or "timedout" or "fallback" or "stale" or "nodata" or "refused" or "look" or "hotkey-none" ? Silent() : Priced();
    var item = Item(listed: 1100);
    switch (name)
    {
      case "kept": item = Item(listed: 999); break;
      case "crasher": item = Item(listed: 500); rig.Settings = Shipped with { UndercutAmount = 500 }; break;
      case "capped": item = Item(listed: 500); rig.Settings = Shipped with { EnableMaxPriceIncreaseCap = true }; break;
      case "timedout": item.MbTimedOut = true; item.MbAttempts = 4; break;
      case "fallback": rig.OwnSale = (800, Now - Day); break;
      case "stale": rig.OwnSale = (800, Now - 40 * Day); break;
      case "floor": rig.Settings = Shipped with { MinimumListingPrice = 5000 }; break;
      case "vendor": rig.Settings = Shipped with { MinimumListingPrice = 5000, AutoVendorSellOnPriceCheckFail = true }; break;
      case "nodata": item = Item(id: 0); break;
      case "refused": item.CachedPost = new CachedPostPlan(CachedPostRoute.PostCached, 100, true, 900, Now, "fresh", 77); break;
      case "look": item.CachedPost = new CachedPostPlan(CachedPostRoute.PostCached, 100, false, 900, Now, "fresh", 77); break;
      case "banned": rig.Banned.Add(100); break;
      case "hotkey": item = Item(); break;
      case "hotkey-none": return rig.Snapshot(mode, null, panelAsk: 1000, hotKey: 1200);
    }
    return rig.Snapshot(mode, item);
  }

  [Theory]
  [MemberData(nameof(Branches))]
  public void ReconNeverWrites_OnAnyBranch(string branch)
  {
    var snapshot = Branch(branch, RunMode.Recon);
    var v = PricingPass.Decide(snapshot);

    Assert.Equal(PanelClose.Cancel, v.Close);
    Assert.Null(v.Ask);
    Assert.Empty(v.Effects.OfType<AskWrite>());
    Assert.Null(v.PriceCache);
    Assert.Null(v.Counter);
    // The ending books listing value off these operands; recon's pass posts nothing.
    if (v.Final is { } final)
      Assert.Equal(0, ListingAccounting.ListedUnitValue(final.Result, final.FinalPrice,
        snapshot.Item!.CurrentListingPrice, postedNothing: snapshot.Mode == RunMode.Recon || v.CachedRefused));
  }

  [Theory]
  [MemberData(nameof(Branches))]
  public void Deciding_LeavesTheSnapshotsItemUntouched_AndIsRepeatable(string branch)
  {
    var snapshot = Branch(branch, RunMode.Pinch);
    var before = snapshot.Item is { } i ? ItemLanding.Of(i) : null;
    var first = PricingPass.Decide(snapshot);
    var second = PricingPass.Decide(snapshot);

    Assert.Equal(before, snapshot.Item is { } after ? ItemLanding.Of(after) : null);
    Assert.Equal(first.Effects, second.Effects);
    Assert.Equal((first.Outcome, first.Close, first.Priced, first.Final), (second.Outcome, second.Close, second.Priced, second.Final));
  }

  // --- The unified Post'n'Pinch hotkey door ---------------------------------------

  [Fact]
  public void PostPinch_WithNoItem_FailsClosed_EvenWithLegacyHotKeyPrice()
  {
    var rig = Silent();
    var empty = PricingPass.Decide(rig.Snapshot(null, null, panelAsk: 1000, hotKey: 1200));

    Assert.Equal((PassOutcome.NoData, PanelClose.Cancel, (int?)null), (empty.Outcome, empty.Close, empty.Ask));
    var row = Assert.Single(empty.Rows);
    Assert.Equal((ItemOutcome.NoData, Name, "Skip: Nothing posted. Nothing came back from the board."),
      (row.Outcome, row.Name, row.Line));
  }

  [Fact]
  public void PostPinch_StepsPastCrasher_AndListsWithoutPinchChatOrCache()
  {
    using var _ = new EnglishCulture();
    var rig = new Rig
    {
      BoardRows = [
        new(2, false),
        new(50_000, false), new(50_000, false), new(50_000, false), new(50_000, false), new(50_000, false),
      ],
      Tape = Enumerable.Range(1, 5).Select(d => new LaneSale(50_000, Now - d * Day, false)).ToList(),
    };

    var v = PricingPass.Decide(rig.Snapshot(null, Item(), panelAsk: 1));

    Assert.Equal((PassOutcome.Listed, PanelClose.Confirm, (int?)49_999), (v.Outcome, v.Close, v.Ask));
    Assert.Equal((PricingResult.Listed, (int?)49_999), (v.Final!.Result, v.Final.FinalPrice));
    Assert.Null(v.PriceCache);
    Assert.Empty(v.Chat);
    Assert.Empty(v.Flags);
    Assert.Empty(v.Rows);
    Assert.Null(v.Receipt);
    Assert.Equal(["Setting new listing price"], v.LogLines.Select(l => l.Text));
  }

  [Fact]
  public void PostPinch_BelowFloor_CancelsAndReportsFloorInPlainEnglish()
  {
    using var _ = new EnglishCulture();
    var rig = new Rig
    {
      BoardRows = [new(30, false), new(35, false), new(40, false)],
      Tape = Enumerable.Range(1, 5).Select(d => new LaneSale(35, Now - d * Day, false)).ToList(),
      Settings = Shipped with { MinimumListingPrice = 75 },
    };

    var v = PricingPass.Decide(rig.Snapshot(null, Item(vendor: 10), panelAsk: 1));

    Assert.Equal((PassOutcome.BelowFloor, PanelClose.Cancel, (int?)null), (v.Outcome, v.Close, v.Ask));
    var chat = Assert.Single(v.Chat);
    Assert.Equal(": Market price (29g) is below your 75g minimum.", chat.After);
  }

  [Fact]
  public void PostPinch_MbTimedOut_AndThinHistory_CancelWithoutStandingFlag()
  {
    var timedOutItem = Item();
    timedOutItem.MbTimedOut = true;
    timedOutItem.MbAttempts = 4;
    var timedOut = PricingPass.Decide(Silent().Snapshot(null, timedOutItem, panelAsk: 1));
    Assert.Equal((PassOutcome.LaneHeld, PanelClose.Cancel, (int?)null), (timedOut.Outcome, timedOut.Close, timedOut.Ask));
    Assert.Empty(timedOut.Flags);

    var thin = PricingPass.Decide(Silent().Snapshot(null, Item(), panelAsk: 1));
    Assert.Equal((PassOutcome.LaneHeld, PanelClose.Cancel, (int?)null), (thin.Outcome, thin.Close, thin.Ask));
    Assert.Empty(thin.Flags);
  }

  // --- A crashed pass --------------------------------------------------------------

  [Fact]
  public void AThrowInsideDecide_EscapesWithNoVerdict_SoNothingIsLandedOrWritten()
  {
    // Ruled 2026-11-02: a crashed pass decided nothing. A lookup that throws is not
    // swallowed here: it leaves Decide with no verdict, so the pipeline's handler gets it
    // before apply can land, write or bank anything, and the snapshot's item is as given.
    var rig = Priced();
    var item = Item(listed: 1100);
    var snapshot = rig.Snapshot(RunMode.Recon, item) with
    {
      Reads = rig.Snapshot(RunMode.Recon, item).Reads with { Board = (_, _) => throw new InvalidOperationException("feed torn down") },
    };
    var before = ItemLanding.Of(item);

    Assert.Equal("feed torn down", Assert.Throws<InvalidOperationException>(() => PricingPass.Decide(snapshot)).Message);
    Assert.Equal(before, ItemLanding.Of(item));
    Assert.Null(item.ReceiptId);
  }

  // --- Laziness ---------------------------------------------------------------------

  [Fact]
  public void TheCommunityLookup_IsAskedOnlyForAThinLane_AndOnlyAMissMarksTheItem()
  {
    var good = Priced();
    Assert.False(PricingPass.Decide(good.Snapshot(RunMode.Pinch, Item(listed: 1100))).Final!.CommunityQueued);
    Assert.Equal(0, good.CommunityReads);

    var answered = Silent();
    answered.Community = [new LaneSale(900, Now - Day, false)]; // an answer, too thin to price
    var v = PricingPass.Decide(answered.Snapshot(RunMode.Pinch, Item(listed: 700)));
    Assert.Equal((1, false), (answered.CommunityReads, v.Final!.CommunityQueued));
  }

  // --- Full new-listing logging in RunMode.Hawk -----------------------------------

  [Fact]
  public void AHawkRoutineUndercut_EmitsListedRow_WithVoiceAndCensusHover()
  {
    using var _ = new EnglishCulture();
    var rig = Priced();
    var v = PricingPass.Decide(rig.Snapshot(RunMode.Hawk, Item()));

    Assert.Equal((PassOutcome.Listed, PanelClose.Confirm, (int?)999), (v.Outcome, v.Close, v.Ask));
    var row = Assert.Single(v.Rows);
    Assert.Equal(ItemOutcome.Listed, row.Outcome);
    Assert.Equal(Name, row.Name);
    Assert.Equal("List: Posted at 999, 1st in line.", row.Line);
    Assert.Contains("3 sellers", row.Hover);
  }

  [Fact]
  public void AHawkPriceCacheHit_AndOwnSalesFallback_EmitListedRow()
  {
    using var _ = new EnglishCulture();
    var cached = Item(hq: true);
    cached.FromPriceCache = true;
    cached.FinalPrice = 1_450;
    var cachedVerdict = PricingPass.Decide(Silent().Snapshot(RunMode.Hawk, cached));

    var cachedRow = Assert.Single(cachedVerdict.Rows);
    Assert.Equal((ItemOutcome.Listed, "Test Ingot HQ", "List: Posted at 1,450."),
      (cachedRow.Outcome, cachedRow.Name, cachedRow.Line));

    var rig = Silent();
    rig.OwnSale = (2_200, Now - 2 * Day);
    var fallbackVerdict = PricingPass.Decide(rig.Snapshot(RunMode.Hawk, Item()));

    var fallbackRow = Assert.Single(fallbackVerdict.Rows);
    Assert.Equal((ItemOutcome.Listed, Name, "List: Posted at 2,200."),
      (fallbackRow.Outcome, fallbackRow.Name, fallbackRow.Line));
  }

  [Fact]
  public void AHawkSpecialLaneOutcome_EmitsOnlyItsLaneRow_AndCachedPostEmitsOnlyPostedFromRecon()
  {
    using var _ = new EnglishCulture();
    var emptyRig = new Rig { Tape = GoodTape() };
    var emptyVerdict = PricingPass.Decide(emptyRig.Snapshot(RunMode.Hawk, Item()));
    var emptyRow = Assert.Single(emptyVerdict.Rows);
    Assert.Equal(ItemOutcome.EmptyBoard, emptyRow.Outcome);
    Assert.StartsWith("List: Posted at 1,000", emptyRow.Line);

    var crazyRig = new Rig
    {
      Tape = GoodTape(),
      BoardRows = [new(100, false), new(1000, false), new(1010, false), new(1020, false)],
    };
    var crazyVerdict = PricingPass.Decide(crazyRig.Snapshot(RunMode.Hawk, Item()));
    var crazyRow = Assert.Single(crazyVerdict.Rows);
    Assert.Equal(ItemOutcome.CrazySkipped, crazyRow.Outcome);
    Assert.StartsWith("List: Posted at 999", crazyRow.Line);

    var reconItem = Item();
    reconItem.CachedPost = new CachedPostPlan(CachedPostRoute.PostCached, 100, IsHq: false, 900, Now - 600, "fresh", ReceiptId: 77);
    var reconVerdict = PricingPass.Decide(Silent().Snapshot(RunMode.Hawk, reconItem));
    var reconRow = Assert.Single(reconVerdict.Rows);
    Assert.Equal(ItemOutcome.PostedFromRecon, reconRow.Outcome);
  }
}
