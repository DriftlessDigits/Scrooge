using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scrooge.Tests;

public class ReviewModelTests
{
  private static ReviewBagInput BagItem(
    uint id, string name,
    long? list = null, long? melt = null, long? gc = null, long? vendor = 100,
    RoutingExit? verdictExit = null,
    bool isReview = false,
    MeltGrade meltGrade = MeltGrade.None,
    DesynthSkillupColor? skillup = null,
    ExitDoors? doors = null,
    PastRuling? pastRuling = null,
    int communitySamples = 0,
    long? cheapestAsk = null,
    int competitiveCount = 0,
    long? goingRate = null,
    int saleCount = 0,
    double? velocity = null,
    int? lastSalePrice = null,
    int? lastSaleAgeDays = null)
  {
    var d = doors ?? new ExitDoors(List: true, Desynth: melt is not null, Gc: gc is not null, Vendor: (vendor ?? 0) > 0);
    var scores = new RoutingScores(list, gc, melt, vendor, meltGrade);
    var chosen = verdictExit ?? PickHighest(list, melt, gc, vendor, d);
    return new ReviewBagInput
    {
      Key = BoardKeys.Bag("Inventory1", (int)id, id, false),
      ItemId = id,
      Name = name,
      Ilvl = 640,
      Quantity = 1,
      Verdict = new RoutingVerdict(chosen, "", IsReview: isReview, Scores: scores),
      Doors = d,
      CurrentExit = chosen,
      PlayerOverrode = false,
      PastRuling = pastRuling,
      CommunitySampleCount = communitySamples,
      CheapestCompetitiveAsk = cheapestAsk,
      CompetitiveAskCount = competitiveCount,
      GoingRate = goingRate,
      SaleCount = saleCount,
      MarketVelocity = velocity,
      LastSalePrice = lastSalePrice ?? 0,
      LastSaleAgeDays = lastSaleAgeDays,
      SkillupColor = skillup,
    };
  }

  private static RoutingExit PickHighest(long? list, long? melt, long? gc, long? vendor, ExitDoors d)
  {
    var best = RoutingExit.Vendor;
    long bestScore = long.MinValue;
    if (d.List && list is long l && l > bestScore) { bestScore = l; best = RoutingExit.List; }
    if (d.Gc && gc is long g && g > bestScore) { bestScore = g; best = RoutingExit.Gc; }
    if (d.Desynth && melt is long m && m > bestScore) { bestScore = m; best = RoutingExit.Desynth; }
    if (d.Vendor && vendor is long v && v > bestScore) { best = RoutingExit.Vendor; }
    return best;
  }

  [Fact]
  public void SamuraiBlade_With3RecentSalesAndWideLead_PrePicksList_NotCloseCall()
  {
    // List=10,679 vs GC=2,464 with thin tape (Verdict.IsReview=true from 3 recent sales).
    // Under Principle B, wide lead (> 15%) goes straight to List (N) - NOT Needs Eye.
    var blade = BagItem(
      39001, "Samurai Blade",
      list: 10_679, gc: 2_464, vendor: 250,
      verdictExit: RoutingExit.List,
      isReview: true,
      communitySamples: 3);

    var board = ReviewModel.Build([blade], [], freeSellSlots: 40, reviewBandPct: 15);

    Assert.Empty(board.NeedsEyeRows);
    var listRow = Assert.Single(board.RowsInSection(ReviewSection.List));
    Assert.Equal("Samurai Blade", listRow.Name);
    Assert.Equal(RoutingExit.List, listRow.CurrentExit);
    Assert.Equal(NeedsEyeKind.None, listRow.NeedsEyeKind);
    Assert.True(board.CanContinue);
  }

  [Fact]
  public void ShisuiMengu_Within15PercentBand_FlagsCloseCallInNeedsEye_PrePicksBestExit()
  {
    // GC=1,662 vs Desynth=1,432 -> 13.84% apart (<= 15% review band).
    var mengu = BagItem(
      18289, "Shisui Mengu of Maiming",
      melt: 1_432, gc: 1_662, vendor: 180,
      verdictExit: RoutingExit.Gc,
      isReview: true,
      meltGrade: MeltGrade.Measured,
      doors: new ExitDoors(List: false, Desynth: true, Gc: true, Vendor: true));

    var board = ReviewModel.Build([mengu], [], freeSellSlots: 40, reviewBandPct: 15);

    var eyeRow = Assert.Single(board.NeedsEyeRows);
    Assert.Equal("Shisui Mengu of Maiming", eyeRow.Name);
    Assert.Equal(RoutingExit.Gc, eyeRow.CurrentExit);
    Assert.Equal(RoutingExit.Gc, eyeRow.PrePickExit);
    Assert.Equal(NeedsEyeKind.CloseCall, eyeRow.NeedsEyeKind);
    Assert.Empty(board.RowsInSection(ReviewSection.Gc));
    Assert.True(board.CanContinue);
  }

  [Fact]
  public void DiadochosPlanisphere_WithAugustOverride_NeverAutoAppliesOldRuling_ShowsDatedContextOnly()
  {
    // List=24,999, GC=2,528, Desynth=1,864 + persisted Aug 12 override = Desynth.
    // Must pre-pick List (fresh routing wins) and expose read-only "You chose Desynth on Aug 12".
    var aug12 = new DateTimeOffset(2026, 8, 12, 18, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    var planisphere = BagItem(
      39642, "Diadochos Planisphere",
      list: 24_999, gc: 2_528, melt: 1_864, vendor: 400,
      verdictExit: RoutingExit.List,
      meltGrade: MeltGrade.Measured,
      pastRuling: new PastRuling(RoutingExit.Desynth, aug12));

    var board = ReviewModel.Build([planisphere], [], freeSellSlots: 40, reviewBandPct: 15, utcOffset: TimeSpan.Zero);

    var row = Assert.Single(board.RowsInSection(ReviewSection.List));
    Assert.Equal(RoutingExit.List, row.CurrentExit);
    Assert.False(row.IsPlayerOverride);
    Assert.Equal("You chose Desynth on Aug 12", row.PastRulingNote);
  }

  [Fact]
  public void SkillupEligibleDesynthRow_DisplaysSkillUpLabelInsteadOfKnobGil()
  {
    var rod = BagItem(
      41920, "Riversbreath Grimoire",
      list: 1_200, melt: 100_000, vendor: 200,
      verdictExit: RoutingExit.Desynth,
      meltGrade: MeltGrade.Skillup,
      skillup: DesynthSkillupColor.Red);

    var board = ReviewModel.Build([rod], [], freeSellSlots: 40, reviewBandPct: 15);
    var row = Assert.Single(board.RowsInSection(ReviewSection.Desynth));
    var desynthCell = row.CellFor(RoutingExit.Desynth);

    Assert.Equal("Skill-up", desynthCell.Text);
    Assert.DoesNotContain("100,000", desynthCell.Text);
    Assert.Equal(DesynthSkillupColor.Red, desynthCell.SkillupColor);

    var priorItem = BagItem(
      41921, "Prior Helm",
      list: 800, melt: 2_400, vendor: 200,
      verdictExit: RoutingExit.Desynth,
      meltGrade: MeltGrade.Prior);
    var board2 = ReviewModel.Build([priorItem], [], freeSellSlots: 40, reviewBandPct: 15);
    var priorCell = Assert.Single(board2.RowsInSection(ReviewSection.Desynth)).CellFor(RoutingExit.Desynth);
    Assert.Equal("~2,400", priorCell.Text);
  }

  [Fact]
  public void CapacityWarning_FiresAt47QueuedVs31FreeSlots_AndClearsOn16Overrides_WithZeroGcSealWarnings()
  {
    var items = new List<ReviewBagInput>();
    for (uint i = 1; i <= 47; i++)
      items.Add(BagItem(50_000 + i, $"Listed Gear {i}", list: 15_000, gc: 2_000, melt: 1_500, vendor: 100));
    for (uint i = 1; i <= 47; i++)
      items.Add(BagItem(60_000 + i, $"GC Gear {i}", list: null, gc: 5_000, melt: 1_000, vendor: 100,
        doors: new ExitDoors(false, true, true, true)));

    var before = ReviewModel.Build(items, [], freeSellSlots: 31, reviewBandPct: 15);

    Assert.Equal(47, before.QueuedListCount);
    Assert.Equal(47, before.RowsInSection(ReviewSection.Gc).Count);
    Assert.Equal("47 items queued to list - 31 free retainer slots", before.SellSlotWarning);

    // Override 16 queued listings to Desynth or GC.
    for (var i = 0; i < 16; i++)
    {
      items[i] = items[i] with
      {
        CurrentExit = i % 2 == 0 ? RoutingExit.Desynth : RoutingExit.Gc,
        PlayerOverrode = true,
      };
    }

    var after = ReviewModel.Build(items, [], freeSellSlots: 31, reviewBandPct: 15);

    Assert.Equal(31, after.QueuedListCount);
    Assert.Equal(31, after.RowsInSection(ReviewSection.List).Count);
    Assert.Null(after.SellSlotWarning);
    // Group headers reflect live counts immediately.
    Assert.Equal("List (31)", ReviewModel.GroupHeader(ReviewSection.List, after.RowsInSection(ReviewSection.List).Count));
    Assert.Equal("Desynth (8)", ReviewModel.GroupHeader(ReviewSection.Desynth, after.RowsInSection(ReviewSection.Desynth).Count));
    Assert.Equal("GC Turn-in (55)", ReviewModel.GroupHeader(ReviewSection.Gc, after.RowsInSection(ReviewSection.Gc).Count));
  }

  [Fact]
  public void BlockedStandingListing_LandsInNeedsEyeWithPlainVerbsAndConciseFacts()
  {
    var standing = new ReviewStandingInput
    {
      Key = BoardKeys.Listed(34846, false, "RetainerA"),
      ItemId = 34846,
      Name = "Grade 7 Strength Alkahest",
      RetainerName = "RetainerA",
      PricingResult = PricingResult.BelowFloor,
      CurrentAsk = 75,
      FloorPrice = 75,
      FloorBindingLabel = "your 75 gil minimum",
      RejectedPrice = 71,
      VendorPrice = 12,
      Scores = new RoutingScores(null, null, null, 12),
      Doors = new ExitDoors(true, false, false, true),
    };

    var board = ReviewModel.Build([], [standing], freeSellSlots: 20, reviewBandPct: 15);

    var row = Assert.Single(board.NeedsEyeRows);
    Assert.True(row.IsStanding);
    Assert.Equal(NeedsEyeKind.BlockedStanding, row.NeedsEyeKind);
    Assert.True(row.Facts.Count is >= 2 and <= 5);
    Assert.DoesNotContain(row.Facts, f => f.Value.Contains("SILENCE", StringComparison.OrdinalIgnoreCase));
    Assert.DoesNotContain(row.Facts, f => f.Value.Contains("Melt one", StringComparison.OrdinalIgnoreCase));
    Assert.Equal(["Keep Listed", "Pull & Vendor", "Pull to Bags"], row.StandingVerbs.Select(v => v.Label).ToList());
    Assert.Equal("below floor", row.StatusBadge);
    Assert.Contains("71", row.NeedsEyeSummary);
  }

  [Fact]
  public void TableBadges_StayCompactWhileNeedsEyeSummaryKeepsDetailSentence()
  {
    var closeCall = BagItem(
      18289, "Shisui Mengu of Maiming",
      list: null, gc: 1_662, melt: 1_432, vendor: 200,
      verdictExit: RoutingExit.Gc,
      doors: new ExitDoors(false, true, true, true));
    var heldStanding = new ReviewStandingInput
    {
      Key = BoardKeys.Listed(19001, true, "RetainerB"),
      ItemId = 19001,
      Name = "Teak Choker of Slaying",
      IsHq = true,
      RetainerName = "RetainerB",
      PricingResult = PricingResult.LaneHeld,
      CurrentAsk = 39_990,
      Scores = new RoutingScores(null, 2_100, 1_500, 80),
      Doors = new ExitDoors(true, true, true, true),
    };

    var board = ReviewModel.Build([closeCall], [heldStanding], freeSellSlots: 20, reviewBandPct: 15);

    var bagRow = board.NeedsEyeRows.Single(r => !r.IsStanding);
    var standingRow = board.NeedsEyeRows.Single(r => r.IsStanding);

    Assert.Equal("close call", bagRow.StatusBadge);
    Assert.Contains("Close call", bagRow.NeedsEyeSummary);
    Assert.Equal("low sales", standingRow.StatusBadge);
    Assert.Contains("Not enough sales", standingRow.NeedsEyeSummary);
  }

  [Fact]
  public void RepriceListingsMode_ExcludesAllBagItemsAndSellSlotWarnings_WhileKeepingStandingRows()
  {
    var bagCloseCall = BagItem(
      18289, "Shisui Mengu of Maiming",
      list: null, gc: 1_662, melt: 1_432, vendor: 200,
      verdictExit: RoutingExit.Gc,
      doors: new ExitDoors(false, true, true, true));
    var bagListings = Enumerable.Range(1, 25)
      .Select(i => BagItem((uint)(50_000 + i), $"Bag Gear {i}", list: 15_000, gc: 2_000, vendor: 100))
      .ToList();
    bagListings.Add(bagCloseCall);

    var standing = new ReviewStandingInput
    {
      Key = BoardKeys.Listed(34846, false, "RetainerA"),
      ItemId = 34846,
      Name = "Grade 7 Strength Alkahest",
      RetainerName = "RetainerA",
      PricingResult = PricingResult.BelowFloor,
      CurrentAsk = 75,
      FloorPrice = 75,
      FloorBindingLabel = "your 75 gil minimum",
      RejectedPrice = 71,
      VendorPrice = 12,
      Scores = new RoutingScores(null, null, null, 12),
      Doors = new ExitDoors(true, false, false, true),
    };

    var board = ReviewModel.Build(
      bagListings,
      [standing],
      freeSellSlots: 5,
      reviewBandPct: 15,
      mode: RoundMode.RepriceListings);

    var only = Assert.Single(board.AllRows);
    Assert.True(only.IsStanding);
    Assert.Equal(standing.Key, only.Key);
    Assert.Single(board.NeedsEyeRows);
    foreach (var section in board.ExitSections)
      Assert.Empty(board.RowsInSection(section));
    Assert.Equal(0, board.QueuedListCount);
    Assert.Null(board.SellSlotWarning);
  }

  [Fact]
  public void BuildBagFacts_UsesTildeOnlyForEstimatedExits_AndOmitsForExactVendorAndMeasuredDesynth()
  {
    var vendorItem = BagItem(
      1001, "Exact Vendor Helm",
      list: null, melt: null, gc: null, vendor: 250,
      verdictExit: RoutingExit.Vendor,
      doors: new ExitDoors(false, false, false, true));

    var measuredMeltItem = BagItem(
      1002, "Measured Desynth Helm",
      list: null, melt: 2_000, gc: 1_000, vendor: 200,
      verdictExit: RoutingExit.Desynth,
      meltGrade: MeltGrade.Measured,
      doors: new ExitDoors(false, true, true, true));

    var priorMeltItem = BagItem(
      1003, "Prior Desynth Helm",
      list: null, melt: 2_000, gc: 1_000, vendor: 200,
      verdictExit: RoutingExit.Desynth,
      meltGrade: MeltGrade.Prior,
      doors: new ExitDoors(false, true, true, true));

    var gcItem = BagItem(
      1004, "Estimated GC Helm",
      list: null, melt: null, gc: 2_500, vendor: 200,
      verdictExit: RoutingExit.Gc,
      doors: new ExitDoors(false, false, true, true));

    var listItem = BagItem(
      1005, "Estimated List Helm",
      list: 5_000, melt: null, gc: 1_000, vendor: 200,
      verdictExit: RoutingExit.List,
      doors: new ExitDoors(true, false, true, true));

    var board = ReviewModel.Build(
      [vendorItem, measuredMeltItem, priorMeltItem, gcItem, listItem],
      [],
      freeSellSlots: 40,
      reviewBandPct: 15);

    static string DecisionOf(ReviewRow row)
      => row.Facts.Single(f => f.Label == "Decision").Value;

    Assert.Equal("Pre-picked Vendor (250 gil, highest legal exit)",
      DecisionOf(Assert.Single(board.RowsInSection(ReviewSection.Vendor))));
    Assert.Equal("Pre-picked Desynth (2,000 gil, highest legal exit)",
      DecisionOf(board.RowsInSection(ReviewSection.Desynth).Single(r => r.ItemId == 1002)));
    Assert.Equal("Pre-picked Desynth (~2,000 gil, highest legal exit)",
      DecisionOf(board.RowsInSection(ReviewSection.Desynth).Single(r => r.ItemId == 1003)));
    Assert.Equal("Pre-picked GC (~2,500 gil, highest legal exit)",
      DecisionOf(Assert.Single(board.RowsInSection(ReviewSection.Gc))));
    Assert.Equal("Pre-picked List (~5,000 gil, highest legal exit)",
      DecisionOf(Assert.Single(board.RowsInSection(ReviewSection.List))));
  }

  [Fact]
  public void ApplySavedOverride_PreservesValidDoor_FallsBackWhenClosed_AndDetectsRevertToPrePick()
  {
    var allOpen = new ExitDoors(true, true, true, true);
    var (pile, overrode) = ReviewModel.ApplySavedOverride(RoutingExit.Desynth, RoutingExit.List, allOpen);
    Assert.Equal(RoutingExit.Desynth, pile);
    Assert.True(overrode);

    var (samePile, sameFlag) = ReviewModel.ApplySavedOverride(RoutingExit.List, RoutingExit.List, allOpen);
    Assert.Equal(RoutingExit.List, samePile);
    Assert.False(sameFlag);

    var gcClosed = new ExitDoors(true, true, false, true);
    var (fallbackPile, fallbackFlag) = ReviewModel.ApplySavedOverride(RoutingExit.Gc, RoutingExit.List, gcClosed);
    Assert.Equal(RoutingExit.List, fallbackPile);
    Assert.False(fallbackFlag);
  }

  [Fact]
  public void Build_DuplicateStandingLaneKeys_DeduplicatesCleanlyWithoutThrowing()
  {
    var first = new ReviewStandingInput
    {
      Key = BoardKeys.Listed(19001, true, "RetainerA"),
      ItemId = 19001,
      Name = "Teak Choker of Slaying",
      IsHq = true,
      RetainerName = "RetainerA",
      PricingResult = PricingResult.LaneHeld,
      CurrentAsk = 12_000,
      Doors = new ExitDoors(true, true, true, true),
    };
    var twin = new ReviewStandingInput
    {
      Key = BoardKeys.Listed(19001, true, "RetainerA"),
      ItemId = 19001,
      Name = "Teak Choker of Slaying",
      IsHq = true,
      RetainerName = "RetainerA",
      PricingResult = PricingResult.LaneHeld,
      CurrentAsk = 12_500,
      Doors = new ExitDoors(true, true, true, true),
    };

    var board = ReviewModel.Build([], [first, twin], freeSellSlots: 20, reviewBandPct: 15);
    var single = Assert.Single(board.NeedsEyeRows);
    Assert.Equal(12_000, single.CurrentAsk);
  }

  [Fact]
  public void ScoreCells_UseTildeConsistentlyWithDetailFacts_EstimatedVsExact()
  {
    var item = BagItem(
      39642, "Measured Desynth Sword",
      list: 24_999, gc: 2_528, melt: 1_864, vendor: 709,
      verdictExit: RoutingExit.List,
      meltGrade: MeltGrade.Measured,
      doors: new ExitDoors(true, true, true, true));

    var board = ReviewModel.Build([item], [], freeSellSlots: 40, reviewBandPct: 15);
    var row = Assert.Single(board.RowsInSection(ReviewSection.List));

    Assert.Equal("~24,999", row.CellFor(RoutingExit.List).Text);
    Assert.Equal("1,864", row.CellFor(RoutingExit.Desynth).Text);
    Assert.Equal("~2,528", row.CellFor(RoutingExit.Gc).Text);
    Assert.Equal("709", row.CellFor(RoutingExit.Vendor).Text);
  }

  [Fact]
  public void StandingRow_BelowFloor_DisablesListRepriceCell_AndHidesRepriceButton()
  {
    var blocked = new ReviewStandingInput
    {
      Key = BoardKeys.Listed(34846, false, "RetainerA"),
      ItemId = 34846,
      Name = "Grade 7 Strength Alkahest",
      RetainerName = "RetainerA",
      PricingResult = PricingResult.BelowFloor,
      CurrentAsk = 75,
      FloorPrice = 75,
      FloorBindingLabel = "your 75 gil minimum",
      RejectedPrice = 71,
      RelistPreview = 71,
      VendorPrice = 12,
      Scores = new RoutingScores(null, null, null, 12),
      Doors = new ExitDoors(true, false, false, true),
    };

    var board = ReviewModel.Build([], [blocked], freeSellSlots: 20, reviewBandPct: 15);
    var row = Assert.Single(board.NeedsEyeRows);
    var listCell = row.CellFor(RoutingExit.List);

    Assert.Equal("75", listCell.Text);
    Assert.False(listCell.DoorOpen);
    Assert.DoesNotContain(row.StandingVerbs, v => v.Action == StandingAction.Reprice);
  }

  [Fact]
  public void StandingRow_ClosedVendorDoor_OmitsPullAndVendorVerb()
  {
    var noVendor = new ReviewStandingInput
    {
      Key = BoardKeys.Listed(34847, false, "RetainerA"),
      ItemId = 34847,
      Name = "Unsellable Housing Trophy",
      RetainerName = "RetainerA",
      PricingResult = PricingResult.LaneHeld,
      CurrentAsk = 50_000,
      Doors = new ExitDoors(true, false, false, false),
    };

    var board = ReviewModel.Build([], [noVendor], freeSellSlots: 20, reviewBandPct: 15);
    var row = Assert.Single(board.NeedsEyeRows);

    Assert.DoesNotContain(row.StandingVerbs, v => v.Action == StandingAction.Vendor);
    Assert.Equal(["Keep Listed", "Pull to Bags"], row.StandingVerbs.Select(v => v.Label).ToList());
  }

  [Fact]
  public void ClassifyBagEye_ExcludesSkillupPlaceholderValuesFromCloseCallCheck()
  {
    // List = 95,000 gil vs Red Skill-up Desynth peg = 100,000 (~5% apart numerically).
    // Must NOT flag as a close call because 100,000 is a skill-up priority weight, not gil.
    var skillupVsList = BagItem(
      41999, "High-Value Skillup Weapon",
      list: 95_000, melt: 100_000, gc: 2_000, vendor: 500,
      verdictExit: RoutingExit.Desynth,
      meltGrade: MeltGrade.Skillup,
      skillup: DesynthSkillupColor.Red,
      doors: new ExitDoors(true, true, true, true));

    var board = ReviewModel.Build([skillupVsList], [], freeSellSlots: 40, reviewBandPct: 15);
    Assert.Empty(board.NeedsEyeRows);
    var row = Assert.Single(board.RowsInSection(ReviewSection.Desynth));
    Assert.Equal(NeedsEyeKind.None, row.NeedsEyeKind);

    // Same if List won over Red Skill-up peg (List = 105,000 vs Skill-up 100,000, GC = 2,000):
    var listOverSkillup = BagItem(
      42000, "Pricey Skillup Armor",
      list: 105_000, melt: 100_000, gc: 2_000, vendor: 500,
      verdictExit: RoutingExit.List,
      meltGrade: MeltGrade.Skillup,
      skillup: DesynthSkillupColor.Red,
      doors: new ExitDoors(true, true, true, true));

    var board2 = ReviewModel.Build([listOverSkillup], [], freeSellSlots: 40, reviewBandPct: 15);
    Assert.Empty(board2.NeedsEyeRows);
    Assert.Single(board2.RowsInSection(ReviewSection.List));
  }

  [Fact]
  public void StandingRow_WithKeepListedStaged_StaysInNeedsEyeWithBadgeAndOverrideFlag()
  {
    var stagedKeep = new ReviewStandingInput
    {
      Key = BoardKeys.Listed(5333, true, "RetainerA"),
      ItemId = 5333,
      Name = "Astral Silk",
      IsHq = true,
      RetainerName = "RetainerA",
      PricingResult = PricingResult.BelowFloor,
      CurrentAsk = 75,
      FloorPrice = 75,
      FloorBindingLabel = "your 75 gil minimum",
      RejectedPrice = 50,
      VendorPrice = 12,
      Scores = new RoutingScores(null, null, null, 12),
      Doors = new ExitDoors(true, false, false, true),
      KeepListedStaged = true,
    };

    var board = ReviewModel.Build([], [stagedKeep], freeSellSlots: 20, reviewBandPct: 15);
    var row = Assert.Single(board.NeedsEyeRows);

    Assert.True(row.KeepListedStaged);
    Assert.True(row.IsPlayerOverride);
    Assert.Equal("-> Keep Listed", row.StatusBadge);
    Assert.Equal(StandingAction.None, row.StagedAction);
    Assert.All(row.Cells, cell => Assert.False(cell.IsActive));
  }

  [Fact]
  public void AstralSilkHq_StandingBelowFloor_ShowsDreamerFreeFactsWithoutDuplicateIssueOrHonestRelist()
  {
    var astralSilk = new ReviewStandingInput
    {
      Key = BoardKeys.Listed(5333, true, "RetainerA"),
      ItemId = 5333,
      Name = "Astral Silk",
      IsHq = true,
      RetainerName = "RetainerA",
      PricingResult = PricingResult.BelowFloor,
      CurrentAsk = 75,
      FloorPrice = 75,
      FloorBindingLabel = "your 75 gil minimum",
      RejectedPrice = 50,
      VendorPrice = 12,
      Scores = new RoutingScores(null, null, null, 12),
      Doors = new ExitDoors(true, false, false, true),
      CheapestCompetitiveAsk = 55,
      CompetitiveAskCount = 2,
      GoingRate = 50,
      SaleCount = 3,
      LastSalePrice = 192,
      LastSaleAgeDays = 23,
    };

    var board = ReviewModel.Build([], [astralSilk], freeSellSlots: 20, reviewBandPct: 15);
    var row = Assert.Single(board.NeedsEyeRows);

    Assert.Equal("Below floor (~50 < 75)", row.NeedsEyeSummary);
    Assert.DoesNotContain(row.Facts, f => f.Label == "Issue");
    Assert.Equal("55 gil (2 competitive)", row.Facts.Single(f => f.Label == "Cheapest ask").Value);
    Assert.Equal("~50 gil (3 sales)", row.Facts.Single(f => f.Label == "Recent sales").Value);
    Assert.Equal("192 gil (23d ago)", row.Facts.Single(f => f.Label == "Your last sale").Value);
    Assert.DoesNotContain("honest relist", row.CellFor(RoutingExit.List).Tooltip, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void StandingRow_WithRelistAndNullSaleAge_UsesSuggestedRelistAndPlainSalePrice()
  {
    var standing = new ReviewStandingInput
    {
      Key = BoardKeys.Listed(19002, false, "RetainerA"),
      ItemId = 19002,
      Name = "Mythrite Ingot",
      RetainerName = "RetainerA",
      PricingResult = PricingResult.CapBlocked,
      CurrentAsk = 200,
      RelistPreview = 420,
      FlaggedPrice = 420,
      VendorPrice = 10,
      Scores = new RoutingScores(420, null, null, 10),
      Doors = new ExitDoors(true, false, false, true),
      CheapestCompetitiveAsk = 421,
      CompetitiveAskCount = 0,
      GoingRate = 410,
      SaleCount = 1,
      LastSalePrice = 500,
      LastSaleAgeDays = null,
    };

    var board = ReviewModel.Build([], [standing], freeSellSlots: 20, reviewBandPct: 15);
    var row = Assert.Single(board.NeedsEyeRows);

    Assert.Equal("Suggested relist ~420 gil", row.Facts.Single(f => f.Label == "Relist").Value);
    Assert.DoesNotContain("honest", row.Facts.Single(f => f.Label == "Relist").Value, StringComparison.OrdinalIgnoreCase);
    Assert.Equal("421 gil", row.Facts.Single(f => f.Label == "Cheapest ask").Value);
    Assert.Equal("~410 gil (1 sale)", row.Facts.Single(f => f.Label == "Recent sales").Value);
    Assert.Equal("500 gil", row.Facts.Single(f => f.Label == "Your last sale").Value);
  }

  [Fact]
  public void BuildBagFacts_ShowsCheapestCompetitiveAsk_RecentSales_AndYourLastSale()
  {
    var full = BagItem(
      7001, "Rakshasa Blade",
      list: 2_399, gc: 800, vendor: 120,
      cheapestAsk: 2_400, competitiveCount: 4,
      goingRate: 2_200, saleCount: 12, velocity: 1.5,
      lastSalePrice: 2_500, lastSaleAgeDays: 5);

    var dcFallback = new ReviewBagInput
    {
      Key = BoardKeys.Bag("Inventory1", 2, 7002, false),
      ItemId = 7002,
      Name = "Ophiotauroskin Jacket",
      Ilvl = 640,
      Verdict = new RoutingVerdict(RoutingExit.List, "", IsReview: false, Scores: new RoutingScores(1_800, 600, null, 100)),
      Doors = new ExitDoors(true, false, true, true),
      CurrentExit = RoutingExit.List,
      CommunityMedian = 1_800,
      CommunitySampleCount = 6,
    };

    var noRead = BagItem(
      7003, "Silent Blade",
      list: 500, gc: 100, vendor: 50);

    var board = ReviewModel.Build([full, dcFallback, noRead], [], freeSellSlots: 40, reviewBandPct: 15);
    var listRows = board.RowsInSection(ReviewSection.List);

    var fullRow = listRows.Single(r => r.ItemId == 7001);
    Assert.Equal("2,400 gil (4 competitive)", fullRow.Facts.Single(f => f.Label == "Cheapest ask").Value);
    Assert.Equal("~2,200 gil (12 sales), ~1.5/day", fullRow.Facts.Single(f => f.Label == "Recent sales").Value);
    Assert.Equal("2,500 gil (5d ago)", fullRow.Facts.Single(f => f.Label == "Your last sale").Value);

    var dcRow = listRows.Single(r => r.ItemId == 7002);
    Assert.DoesNotContain(dcRow.Facts, f => f.Label == "Cheapest ask");
    Assert.Equal("~1,800 gil (6 sales)", dcRow.Facts.Single(f => f.Label == "Recent sales").Value);
    Assert.DoesNotContain(dcRow.Facts, f => f.Label == "Your last sale");

    var silentRow = listRows.Single(r => r.ItemId == 7003);
    Assert.Equal("No recent board read", silentRow.Facts.Single(f => f.Label == "Market").Value);
  }

  [Fact]
  public void NextEyeSelection_AdvancesToNextNeedsEyeRow_StaysOnLast_AndReturnsNullOutsideNeedsEye()
  {
    string[] visibleEye = ["A", "B", "C", "D"];

    Assert.Equal("C", ReviewModel.NextEyeSelection(visibleEye, "B"));
    Assert.Equal("D", ReviewModel.NextEyeSelection(visibleEye, "D"));
    Assert.Null(ReviewModel.NextEyeSelection(visibleEye, "Z"));
    Assert.Null(ReviewModel.NextEyeSelection([], "A"));
  }

  [Fact]
  public void NextEyeSelectionAfterRemoval_AdvancesMiddle_StepsBackOnLast_AndReturnsNullOnSoleOrNonEye()
  {
    string[] visibleEye = ["A", "B", "C", "D"];

    Assert.Equal("C", ReviewModel.NextEyeSelectionAfterRemoval(visibleEye, "B"));
    Assert.Equal("C", ReviewModel.NextEyeSelectionAfterRemoval(visibleEye, "D"));
    Assert.Null(ReviewModel.NextEyeSelectionAfterRemoval(["A"], "A"));
    Assert.Null(ReviewModel.NextEyeSelectionAfterRemoval(visibleEye, "X"));
    Assert.Null(ReviewModel.NextEyeSelectionAfterRemoval(visibleEye, "b"));
    Assert.Null(ReviewModel.NextEyeSelectionAfterRemoval([], "A"));
  }

  [Fact]
  public void ResolveSelection_KeepsPresentKey_HoldsIndexOnRemoval_AndClampsAtEnd()
  {
    string[] previous = ["A", "B", "C", "D"];

    Assert.Equal("B", ReviewModel.ResolveSelection("B", previous, ["A", "B", "C", "D"]));
    Assert.Equal("D", ReviewModel.ResolveSelection("C", previous, ["A", "B", "D"]));
    Assert.Equal("C", ReviewModel.ResolveSelection("D", previous, ["A", "B", "C"]));
    Assert.Equal("B", ReviewModel.ResolveSelection("A", previous, ["B", "C", "D"]));
    Assert.Equal("A", ReviewModel.ResolveSelection(null, previous, ["A", "B", "D"]));
    Assert.Null(ReviewModel.ResolveSelection("A", ["A"], []));
  }

  [Fact]
  public void MarketSummaryFromCensus_ExcludesDreamersAndCrashers_AndHandlesDreamerOnlyBoard()
  {
    var clock = FakeClock.AtUnix(L.Now);
    var salesRaw = new[]
    {
      new SaleHistorySchema.BankedSale(50, 1, IsHq: true, L.Now - 86_400, "Buyer1"),
      new SaleHistorySchema.BankedSale(50, 1, IsHq: true, L.Now - 2 * 86_400, "Buyer2"),
      new SaleHistorySchema.BankedSale(50, 1, IsHq: true, L.Now - 3 * 86_400, "Buyer3"),
    };
    var astralBoard = new[]
    {
      new MarketEvents.BoardListing("Own", 1, IsHq: true, UnitPrice: 75, IsOwn: true),
      new MarketEvents.BoardListing("Comp1", 1, IsHq: true, UnitPrice: 55, IsOwn: false),
      new MarketEvents.BoardListing("Comp2", 1, IsHq: true, UnitPrice: 100, IsOwn: false),
      new MarketEvents.BoardListing("Dream1", 1, IsHq: true, UnitPrice: 1_123, IsOwn: false),
      new MarketEvents.BoardListing("Dream2", 1, IsHq: true, UnitPrice: 1_194, IsOwn: false),
      new MarketEvents.BoardListing("Dream3", 1, IsHq: true, UnitPrice: 1_200, IsOwn: false),
    };

    var answer = LaneEvaluation.EvaluateBanked(
      clock, salesRaw, astralBoard, isHq: true, hqPricing: true, L.Cfg(),
      communityProvider: null, fallbackVelocityProvider: null, currentAsk: 75);
    ReviewMarketInfo summary = ReviewModel.MarketSummaryFromCensus(answer.Decision.Census);

    Assert.Equal(55, summary.CheapestCompetitiveAsk);
    Assert.Equal(2, summary.CompetitiveAskCount);
    Assert.Equal(50, summary.GoingRate);
    Assert.Equal(3, summary.SaleCount);

    var dreamerOnlyBoard = new[]
    {
      new MarketEvents.BoardListing("Dream1", 1, IsHq: true, UnitPrice: 1_123, IsOwn: false),
      new MarketEvents.BoardListing("Dream2", 1, IsHq: true, UnitPrice: 1_194, IsOwn: false),
    };
    var dreamerAnswer = LaneEvaluation.EvaluateBanked(
      clock, salesRaw, dreamerOnlyBoard, isHq: true, hqPricing: true, L.Cfg(),
      communityProvider: null, fallbackVelocityProvider: null, currentAsk: 75);
    ReviewMarketInfo dreamerSummary = ReviewModel.MarketSummaryFromCensus(dreamerAnswer.Decision.Census);

    Assert.Null(dreamerSummary.CheapestCompetitiveAsk);
    Assert.Equal(0, dreamerSummary.CompetitiveAskCount);
    Assert.Equal(50, dreamerSummary.GoingRate);
    Assert.Equal(3, dreamerSummary.SaleCount);
  }

  [Fact]
  public void ShowSearchFilter_HidesInRepriceListingsAtOrBelowFiveRows_AndShowsOtherwise()
  {
    Assert.False(ReviewModel.ShowSearchFilter(RoundMode.RepriceListings, 0));
    Assert.False(ReviewModel.ShowSearchFilter(RoundMode.RepriceListings, 1));
    Assert.False(ReviewModel.ShowSearchFilter(RoundMode.RepriceListings, 5));
    Assert.True(ReviewModel.ShowSearchFilter(RoundMode.RepriceListings, 6));
    Assert.True(ReviewModel.ShowSearchFilter(RoundMode.FullRound, 0));
    Assert.True(ReviewModel.ShowSearchFilter(RoundMode.FullRound, 3));
  }
}
