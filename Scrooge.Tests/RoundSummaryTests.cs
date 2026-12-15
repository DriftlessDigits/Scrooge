using System;
using System.Collections.Generic;
using Scrooge.Windows;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Pure tests for Run Log filtering (<see cref="RunLogFilter"/>), collapsible stage
/// grouping (<see cref="RunLogStageSections"/>), and the end-of-Round digest
/// (<see cref="RoundSummary"/>).
/// </summary>
public class RoundSummaryTests
{
  private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeSeconds(1_790_000_000);

  private static LogEntry Entry(ItemOutcome outcome, string item, string message, string retainer = "RetainerA")
    => new(outcome, retainer, item, message) { WrittenAt = At };

  // --- RunLogFilter ----------------------------------------------------------

  [Fact]
  public void Filter_Skipped_ShowsOnlySkippedAndBanned_NeverCrazySkipped()
  {
    var skipped = Entry(ItemOutcome.Skipped, "Chalicotherium Leather", "Skip: Left at 85. Market price (29g) is below your 75g minimum.");
    var banned = Entry(ItemOutcome.Banned, "Wind Shard", "Not listed, no MB data");
    var crazyReprice = Entry(ItemOutcome.CrazySkipped, "Alpine Round Table", "Reprice: From 298 to 295, 1st in line. Front 1 are low balls at 50.");
    var crazyHeld = Entry(ItemOutcome.CrazySkipped, "Alpine Chair", "Held: 295 stands, still 1st in line. Front 1 are low balls at 50.");

    Assert.True(RunLogFilter.Matches(skipped, "", 3));
    Assert.True(RunLogFilter.Matches(banned, "", 3));
    Assert.False(RunLogFilter.Matches(crazyReprice, "", 3));
    Assert.False(RunLogFilter.Matches(crazyHeld, "", 3));
  }

  [Fact]
  public void Filter_Changes_IncludesListedAndNonHeldCrazySkipped_AndExcludesHeldCrazySkipped()
  {
    var listed = Entry(ItemOutcome.Listed, "Metallic Orange Dye", "List: Posted at 72,650, 1st in line.");
    var reconPost = Entry(ItemOutcome.PostedFromRecon, "Glaze", "List: Posted at 1,800. Priced from your bag scan, 5 minutes old.");
    var crazyReprice = Entry(ItemOutcome.CrazySkipped, "Alpine Round Table", "Reprice: From 298 to 295.");
    var crazyHeld = Entry(ItemOutcome.CrazySkipped, "Alpine Chair", "Held: 295 stands.");
    var held = Entry(ItemOutcome.LaneHeld, "Rare Ore", "Skip: Left at 500. Not enough sales to judge the board against.");
    var reconned = Entry(ItemOutcome.Reconned, "Cotton Yarn", "Bag Scan: Would ask 1,200.");

    Assert.True(RunLogFilter.Matches(listed, "", 1));
    Assert.True(RunLogFilter.Matches(reconPost, "", 1));
    Assert.True(RunLogFilter.Matches(crazyReprice, "", 1));
    Assert.False(RunLogFilter.Matches(crazyHeld, "", 1));
    Assert.False(RunLogFilter.Matches(held, "", 1));
    Assert.False(RunLogFilter.Matches(reconned, "", 1));

    Assert.True(RunLogFilter.Matches(Entry(ItemOutcome.EmptyBoard, "A", "List: Posted at 500."), "", 1));
    Assert.True(RunLogFilter.Matches(Entry(ItemOutcome.PremiumFromNq, "B", "Reprice: From 600 to 550."), "", 1));
    Assert.True(RunLogFilter.Matches(Entry(ItemOutcome.VendorSold, "C", "Vendor: Sold 1 for 100. Best exit."), "", 1));
    Assert.True(RunLogFilter.Matches(Entry(ItemOutcome.TurnedIn, "D", "turned in for 500 seals"), "", 1));
    Assert.True(RunLogFilter.Matches(Entry(ItemOutcome.Desynthed, "E", "desynthed"), "", 1));
    Assert.True(RunLogFilter.Matches(Entry(ItemOutcome.Unlocked, "F", "unlocked from a Venture Coffer"), "", 1));
    Assert.True(RunLogFilter.Matches(Entry(ItemOutcome.RepriceCapped, "G", "Reprice: From 500 to 750."), "", 1));
  }

  [Fact]
  public void Filter_WarningsAndSearchQuery_WorkCaseInsensitivelyAcrossNameAndMessage()
  {
    var warned = Entry(ItemOutcome.Warned, "Grade 2 Gemsap", "Warn: Ask is low.");
    var noData = Entry(ItemOutcome.NoData, "Mystery Item", "Skip: Nothing posted. Nothing came back from the board.");
    var laneHeld = Entry(ItemOutcome.LaneHeld, "Slow Cloth", "Skip: Left at 500. Not enough sales to judge the board against.");

    Assert.True(RunLogFilter.Matches(warned, "", 2));
    Assert.True(RunLogFilter.Matches(noData, "", 2));
    Assert.True(RunLogFilter.Matches(laneHeld, "", 2));
    Assert.False(RunLogFilter.Matches(Entry(ItemOutcome.Listed, "Fast Dye", "List: Posted at 500."), "", 2));

    Assert.True(RunLogFilter.Matches(laneHeld, "slow", 2));
    Assert.True(RunLogFilter.Matches(laneHeld, "NOT ENOUGH", 0));
    Assert.False(RunLogFilter.Matches(laneHeld, "missing-query", 2));
  }

  // --- RunLogStageSections ---------------------------------------------------

  [Fact]
  public void StageSections_SplitsMultiStageTranscript_CleansTitles_AndCountsLogEntriesOrHeadlines()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Listings Started - 9:00 PM") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Listings Complete - 9:05 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "103 repriced, 16 held") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1,254,773 gil on market (checked)") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "--- Desynth Started — 9:06 PM ---") { WrittenAt = At },
      Entry(ItemOutcome.Desynthed, "Iron Ring", "desynthed", ""),
      new YieldEntry("Iron Ore", 2, false, 300) { WrittenAt = At },
      Entry(ItemOutcome.Desynthed, "Bronze Ring", "desynthed", ""),
      new RunEntry(RunEvent.End, "Desynth Complete - 9:07 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "2 desynthed") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "Retainer Listings Started - 9:08 PM") { WrittenAt = At },
      Entry(ItemOutcome.Listed, "Metallic Orange Dye", "List: Posted at 25,000, 1st in line.", "RetainerA"),
      new RunEntry(RunEvent.End, "Retainer Listings Complete - 9:10 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 listed") { WrittenAt = At },
    ];

    var sections = RunLogStageSections.Group(entries);

    Assert.Equal(3, sections.Count);
    Assert.Equal(("stage_0", "Listings", 119, 4),
      (sections[0].Key, sections[0].Title, sections[0].Count, sections[0].Entries.Count));
    Assert.Equal(("stage_1", "Desynth", 2, 6),
      (sections[1].Key, sections[1].Title, sections[1].Count, sections[1].Entries.Count));
    Assert.Equal(("stage_2", "Retainer Listings", 1, 4),
      (sections[2].Key, sections[2].Title, sections[2].Count, sections[2].Entries.Count));
  }

  [Fact]
  public void StageSections_PreservesPreHeaderOrphanedItems_AndEmptyInputReturnsEmpty()
  {
    Assert.Empty(RunLogStageSections.Group([]));

    IReadOnlyList<ILogItem> orphaned =
    [
      new RetainerHeader("RetainerA") { WrittenAt = At },
      Entry(ItemOutcome.VendorSold, "Cheap Sword", "Vendor: Sold 1 for 50. Best exit.", "RetainerA"),
      new RunEntry(RunEvent.Start, "GC Turn-in Started - 9:12 PM") { WrittenAt = At },
      Entry(ItemOutcome.TurnedIn, "Bronze Sword", "turned in for 400 seals", "Grand Company"),
      new RunEntry(RunEvent.End, "GC Turn-in Complete - 9:13 PM") { WrittenAt = At },
    ];

    var sections = RunLogStageSections.Group(orphaned);

    Assert.Equal(2, sections.Count);
    Assert.Equal(("stage_0", 1, 2), (sections[0].Key, sections[0].Count, sections[0].Entries.Count));
    Assert.False(string.IsNullOrWhiteSpace(sections[0].Title));
    Assert.Equal(("stage_1", "GC Turn-in", 1, 3),
      (sections[1].Key, sections[1].Title, sections[1].Count, sections[1].Entries.Count));
  }

  // --- RoundSummary ----------------------------------------------------------

  [Fact]
  public void Build_WorkedExample_ProducesExactRollupsAndWorthALookHighlights()
  {
    IReadOnlyList<ILogItem> entries =
    [
      // 1. Listings (Pinch): 103 repriced, 16 held, 1,254,773g checked,
      //    5 stepped past crashers, 2 empty boards repriced, 2 below-floor skips (1 later vendored from Review).
      new RunEntry(RunEvent.Start, "Listings Started - 9:00 PM") { WrittenAt = At },
      new RetainerHeader("RetainerA") { WrittenAt = At },
      Entry(ItemOutcome.CrazySkipped, "Alpine Round Table", "Reprice: From 298 to 295, 1st in line.", ""),
      Entry(ItemOutcome.EmptyBoard, "Cedar Plank", "Reprice: From 800 to 950, 1st in line.", ""),
      Entry(ItemOutcome.Skipped, "Old Hat", "Skip: Left at 80. Market price (40g) is below your 75g minimum.", ""),
      new RetainerHeader("RetainerB") { WrittenAt = At },
      Entry(ItemOutcome.Skipped, "Chalicotherium Leather", "Skip: Left at 85. Market price (29g) is below your 75g minimum.", ""),
      new RunEntry(RunEvent.End, "Listings Complete - 9:05 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "103 repriced, 16 held") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "5 items stepped past crashers") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "2 empty boards repriced") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1,254,773 gil on market (checked)") { WrittenAt = At },

      // 2. Retainer Updates: Old Hat was pulled & vendored from Review -> excluded from KeptCount.
      new RunEntry(RunEvent.Start, "Retainer Updates Started - 9:06 PM") { WrittenAt = At },
      new RetainerHeader("RetainerA") { WrittenAt = At },
      Entry(ItemOutcome.VendorSold, "Old Hat", "Vendor: Sold 1 for 50. Pulled & vendored from Review.", ""),
      new RunEntry(RunEvent.End, "Retainer Updates Complete - 9:07 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 worked") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 vendor-sold for 50 gil") { WrittenAt = At },

      // 3. Desynth (with Coffer rider): 2 coffers, 30 desynthed, ~33,214g mats.
      new RunEntry(RunEvent.Start, "Venture Coffers Started - 9:08 PM") { WrittenAt = At },
      new RetainerHeader("Venture Coffers") { WrittenAt = At },
      Entry(ItemOutcome.Unlocked, "Metallic Orange Dye", "unlocked 2x from a Venture Coffer", ""),
      Entry(ItemOutcome.Unlocked, "Pastel Blue Dye", "unlocked 2x from a Venture Coffer", ""),
      new RunEntry(RunEvent.Summary, "2 coffers -> 4 items unlocked") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Venture Coffers Complete - 9:09 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "2 coffers opened") { WrittenAt = At },

      new RunEntry(RunEvent.Start, "Desynth Started - 9:10 PM") { WrittenAt = At },
      Entry(ItemOutcome.Desynthed, "Item 1", "desynthed", ""),
      new RunEntry(RunEvent.End, "Desynth Complete - 9:12 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "30 desynthed") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "~33,214 gil in materials (cached prices)") { WrittenAt = At },

      // 4. Retainer Listings (Hawk): 38 listed, 206,823g, 21 vendored for 19,883g (+ 1 above = 22 vendored / 19,933g),
      //    and 6 newly listed items (4 >= 10,000g, 2 < 10,000g).
      new RunEntry(RunEvent.Start, "Retainer Listings Started - 9:13 PM") { WrittenAt = At },
      new RetainerHeader("RetainerA") { WrittenAt = At },
      Entry(ItemOutcome.Listed, "Item Under 10k", "List: Posted at 9,999, 1st in line.", ""),
      Entry(ItemOutcome.Listed, "Pastel Blue Dye", "List: Posted at 18,400, 1st in line.", ""),
      Entry(ItemOutcome.PostedFromRecon, "Glaze Coat", "List: Posted at 24,500. Priced from your bag scan, 5 minutes old.", ""),
      Entry(ItemOutcome.Listed, "Ceremonial Longcap of Aiming", "List: Posted at 72,650, 1st in line.", ""),
      Entry(ItemOutcome.Listed, "Metallic Orange Dye", "List: Posted at 12,500, 1st in line.", ""),
      Entry(ItemOutcome.VendorSold, "Junk Gear", "Vendor: Sold 1 for 500. Best exit.", ""),
      new RunEntry(RunEvent.End, "Retainer Listings Complete - 9:18 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "38 listed") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "21 vendor-sold for 19,883 gil") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "206,823 gil put on market this run") { WrittenAt = At },
    ];

    var summary = RoundSummary.Build(entries);

    Assert.True(summary.HasContent);
    Assert.True(summary.HasWorthALook);
    Assert.Equal((38, 206_823L), (summary.ListedCount, summary.ListedGil));
    Assert.Equal((103, 16, 1, 1_254_773L), (summary.RepricedCount, summary.HeldCount, summary.KeptCount, summary.CheckedGil));
    Assert.Equal((22, 19_933L), (summary.VendorCount, summary.VendorGil));
    Assert.Equal((30, 33_214L), (summary.DesynthCount, summary.DesynthMatsGil));
    Assert.Equal(2, summary.CofferCount);
    Assert.Equal((0, 0L), (summary.GcCount, summary.GcSeals));

    Assert.Equal(
      [
        "38 listed · 206,823g  |  103 repriced, 16 held, 1 kept · 1,254,773g checked",
        "22 vendored · 19,933g  |  30 desynthed · ~33,214g mats  |  2 coffers",
      ],
      summary.RollupLines);

    Assert.Equal(
      [
        new BigTicketListing("Ceremonial Longcap of Aiming", 72_650),
        new BigTicketListing("Glaze Coat", 24_500),
        new BigTicketListing("Pastel Blue Dye", 18_400),
        new BigTicketListing("Metallic Orange Dye", 12_500),
      ],
      summary.BigTickets);

    Assert.Equal(["Chalicotherium Leather @ RetainerB"], summary.KeptBelowFloor);
    Assert.Equal(
      [
        new UnusualBoardItem("Alpine Round Table", 295, "stepped past crashers"),
        new UnusualBoardItem("Cedar Plank", 950, "empty board"),
      ],
      summary.UnusualBoards);
    Assert.Null(summary.UnusualBoardNote);
    Assert.Equal(["2x Metallic Orange Dye", "2x Pastel Blue Dye"], summary.CofferPulls);
  }

  [Fact]
  public void Build_CapsBigTicketsAtFive_AcceptsLegacyCheckedGil_AndTalliesGcAndEmptyRound()
  {
    Assert.False(RoundSummary.Build([]).HasContent);
    Assert.False(RoundSummary.Build([
      new RunEntry(RunEvent.Start, "Listings Started") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Listings Complete") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "0 repriced") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "0 gil on market (checked)") { WrittenAt = At },
    ]).HasContent);

    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Listings Started - 8:00 PM") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Listings Complete - 8:02 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "12 repriced") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "45,000 gil put on market this run") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "Retainer Listings Started - 8:03 PM") { WrittenAt = At },
      Entry(ItemOutcome.Listed, "Item 1", "List: Posted at 10,000.", "A"),
      Entry(ItemOutcome.Listed, "Item 2", "List: Posted at 20,000.", "A"),
      Entry(ItemOutcome.Listed, "Item 3", "List: Posted at 30,000.", "A"),
      Entry(ItemOutcome.Listed, "Item 4", "List: Posted at 40,000.", "A"),
      Entry(ItemOutcome.Listed, "Item 5", "List: Posted at 50,000.", "A"),
      Entry(ItemOutcome.PremiumFromNq, "Item 6", "List: Posted at 60,000.", "A"),
      new RunEntry(RunEvent.End, "Retainer Listings Complete - 8:05 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "6 listed") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 empty board listed") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "210,000 gil put on market this run") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "GC Turn-in Started - 8:06 PM") { WrittenAt = At },
      Entry(ItemOutcome.TurnedIn, "Sword 1", "turned in for 1,200 seals", "Grand Company"),
      Entry(ItemOutcome.TurnedIn, "Sword 2", "+800 seals", "Grand Company"),
      new RunEntry(RunEvent.Summary, "2,000 seals earned") { WrittenAt = At },
      new RunEntry(RunEvent.End, "GC Turn-in Complete - 8:07 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "2 turned in") { WrittenAt = At },
    ];

    var summary = RoundSummary.Build(entries);

    Assert.Equal(45_000L, summary.CheckedGil);
    Assert.Equal(210_000L, summary.ListedGil);
    Assert.Equal((2, 2_000L), (summary.GcCount, summary.GcSeals));
    Assert.Equal(5, summary.BigTickets.Count);
    Assert.Equal(60_000L, summary.BigTickets[0].Price);
    Assert.Equal(20_000L, summary.BigTickets[4].Price);
    Assert.Equal("1 empty board listed", summary.UnusualBoardNote);
    Assert.Equal(
      [
        "6 listed · 210,000g  |  12 repriced · 45,000g checked",
        "2 turned in · 2,000 seals",
      ],
      summary.RollupLines);
  }

  [Fact]
  public void Build_CofferPulls_HandlesMultiItem_AndIgnoresYieldNotDetectedWhenConcreteExists()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Venture Coffers Started") { WrittenAt = At },
      Entry(ItemOutcome.Unlocked, "Venture Coffer", "opened (yield not detected in time - see the run summary)", "Venture Coffers"),
      Entry(ItemOutcome.Unlocked, "Venture Coffer", "unlocked 2x Ruby Red Dye, Jet Black Dye", "Venture Coffers"),
      Entry(ItemOutcome.Unlocked, "Jet Black Dye", "unlocked from a Venture Coffer", "Venture Coffers"),
      new RunEntry(RunEvent.End, "Venture Coffers Complete") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "3 coffers opened") { WrittenAt = At },
    ];

    var summary = RoundSummary.Build(entries);

    Assert.Equal(3, summary.CofferCount);
    Assert.Equal(["2x Ruby Red Dye", "2x Jet Black Dye"], summary.CofferPulls);
  }

  [Fact]
  public void Build_VendorFallbackWithoutSummary_AndRetainerFallbackWithoutHeader()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Listings Started") { WrittenAt = At },
      new RetainerHeader("Banker") { WrittenAt = At },
      Entry(ItemOutcome.Skipped, "Low Ring", "Skip: Left at 50. Market price (20g) is below your 75g minimum.", ""),
      Entry(ItemOutcome.VendorSold, "Rusty Blade", "Vendor: Sold 3 for 450. Best exit.", ""),
      new RunEntry(RunEvent.End, "Listings Complete") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "0 repriced") { WrittenAt = At },
    ];

    var summary = RoundSummary.Build(entries);

    Assert.Equal((1, 450L), (summary.VendorCount, summary.VendorGil));
    Assert.Equal(1, summary.KeptCount);
    Assert.False(summary.HasWorthALook);
    Assert.Equal(["Low Ring @ Banker"], summary.KeptBelowFloor);
    Assert.Equal(["1 kept", "1 vendored · 450g"], summary.RollupLines);
  }

  [Fact]
  public void Build_BigTickets_CollectsFromAllNewListingOutcomes_OnlyWhenPosted()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Listings Started") { WrittenAt = At },
      Entry(ItemOutcome.EmptyBoard, "Standing Empty", "Reprice: From 15,000 to 20,000.", "A"),
      Entry(ItemOutcome.CrazySkipped, "Standing Crazy", "Reprice: From 18,000 to 16,000.", "A"),
      new RunEntry(RunEvent.End, "Listings Complete") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "Retainer Listings Started") { WrittenAt = At },
      Entry(ItemOutcome.Listed, "Item A", "List: Posted at 11,000, 1st in line.", "A"),
      Entry(ItemOutcome.PostedFromRecon, "Item B", "List: Posted at 22,000. Priced from your bag scan, 5 minutes old.", "A"),
      Entry(ItemOutcome.EmptyBoard, "Item C", "List: Posted at 33,000, 1st in line.", "A"),
      Entry(ItemOutcome.CrazySkipped, "Item D", "List: Posted at 44,000, 1st in line.", "A"),
      Entry(ItemOutcome.PremiumFromNq, "Item E", "List: Posted at 55,000, 1st in line.", "A"),
      new RunEntry(RunEvent.End, "Retainer Listings Complete") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "5 listed") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 item stepped past crashers") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 empty board listed") { WrittenAt = At },
    ];

    var summary = RoundSummary.Build(entries);

    Assert.Equal(
      [
        new BigTicketListing("Item E", 55_000),
        new BigTicketListing("Item D", 44_000),
        new BigTicketListing("Item C", 33_000),
        new BigTicketListing("Item B", 22_000),
        new BigTicketListing("Item A", 11_000),
      ],
      summary.BigTickets);
    Assert.Equal(4, summary.UnusualBoards.Count);
    Assert.Null(summary.UnusualBoardNote);
  }

  [Fact]
  public void Build_RemovesKeptBelowFloor_WhenPulledToBagsMeltOrGc()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Listings Started") { WrittenAt = At },
      new RetainerHeader("Banker") { WrittenAt = At },
      Entry(ItemOutcome.Skipped, "Cheap Ring", "Skip: Left at 130. Market price (90g) is below your 200g minimum.", ""),
      Entry(ItemOutcome.Skipped, "Old Vial", "Skip: Left at 75. Market price (40g) is below your 200g minimum.", ""),
      Entry(ItemOutcome.Skipped, "Old Hat", "Skip: Left at 85. Market price (50g) is below your 200g minimum.", ""),
      Entry(ItemOutcome.Skipped, "Kept Gem", "Skip: Left at 95. Market price (60g) is below your 200g minimum.", ""),
      new RunEntry(RunEvent.End, "Listings Complete") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "0 repriced") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "Retainer Updates Started") { WrittenAt = At },
      new RetainerHeader("Banker") { WrittenAt = At },
      Entry(ItemOutcome.Banned, "Cheap Ring", "Pulled to inventory (was listed at 130)", ""),
      Entry(ItemOutcome.Banned, "Old Vial", "Pulled for melt (was listed at 75)", ""),
      Entry(ItemOutcome.Banned, "Old Hat", "Pulled for GC turn-in (was listed at 85)", ""),
      new RunEntry(RunEvent.End, "Retainer Updates Complete") { WrittenAt = At },
    ];

    var summary = RoundSummary.Build(entries);

    Assert.Equal(1, summary.KeptCount);
    Assert.False(summary.HasWorthALook);
    Assert.Equal(["Kept Gem @ Banker"], summary.KeptBelowFloor);
  }

  [Fact]
  public void ParseVoiceName_SplitsTrailingHqMarkerAndPreservesNormalNames()
  {
    Assert.Equal(("Cobalt Plate", true), RoundSummary.ParseVoiceName("Cobalt Plate HQ"));
    Assert.Equal(("Alpine Round Table", false), RoundSummary.ParseVoiceName("Alpine Round Table"));
    Assert.Equal(("HQ", false), RoundSummary.ParseVoiceName("HQ"));
    Assert.Equal(("", false), RoundSummary.ParseVoiceName(""));
  }

  [Fact]
  public void Build_Ruling12WorkedExample_FoldsKeptIntoRollup_StructuresLinksWithHqAndIds_AndExcludesKeptFromWorthALook()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Listings Started - 9:00 PM") { WrittenAt = At },
      new RetainerHeader("RetainerA") { WrittenAt = At },
      new LogEntry(ItemOutcome.CrazySkipped, "RetainerA", "Alpine Round Table",
        "Reprice: From 400 to 300, 1st in line. Front 2 are low balls at 50.") { WrittenAt = At, ItemId = 1001 },
      new LogEntry(ItemOutcome.CrazySkipped, "RetainerA", "Maple Lumber HQ",
        "Held: 295 stands, still 1st in line. The one in front is a low ball at 40.") { WrittenAt = At, ItemId = 1002 },
      new LogEntry(ItemOutcome.EmptyBoard, "RetainerA", "Cobalt Plate HQ",
        "Reprice: From 6,500 to 8,000, 1st in line.") { WrittenAt = At, ItemId = 1003 },
      new LogEntry(ItemOutcome.Skipped, "RetainerA", "Astral Silk HQ",
        "Skip: Left at 75. Market price (50g) is below your 75g minimum.") { WrittenAt = At, ItemId = 1004 },
      new RunEntry(RunEvent.End, "Listings Complete - 9:03 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "125 repriced, 32 held") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "5 items stepped past crashers") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "2 empty boards repriced") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1,387,313 gil on market (checked)") { WrittenAt = At },

      new RunEntry(RunEvent.Start, "Retainer Listings Started - 9:05 PM") { WrittenAt = At },
      new LogEntry(ItemOutcome.Listed, "RetainerA", "Just Under Item",
        "List: Posted at 9,999, 1st in line.") { WrittenAt = At, ItemId = 2001 },
      new LogEntry(ItemOutcome.Listed, "RetainerA", "Exact Threshold Plate",
        "List: Posted at 10,000, 1st in line.") { WrittenAt = At, ItemId = 2002, IsHq = true },
      new RunEntry(RunEvent.End, "Retainer Listings Complete - 9:06 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "2 listed") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "19,999 gil put on market this run") { WrittenAt = At },
    ];

    var summary = RoundSummary.Build(entries);

    Assert.Equal(1, summary.KeptCount);
    Assert.True(summary.HasWorthALook);
    Assert.Equal(
      ["2 listed · 19,999g  |  125 repriced, 32 held, 1 kept · 1,387,313g checked"],
      summary.RollupLines);

    Assert.Equal(
      [new BigTicketListing("Exact Threshold Plate", 10_000, ItemId: 2002, IsHq: true)],
      summary.BigTickets);

    Assert.Equal(
      [
        new UnusualBoardItem("Alpine Round Table", 300, "2 low balls", ItemId: 1001, IsHq: false),
        new UnusualBoardItem("Maple Lumber", 295, "1 low ball", ItemId: 1002, IsHq: true),
        new UnusualBoardItem("Cobalt Plate", 8_000, "empty board", ItemId: 1003, IsHq: true),
      ],
      summary.UnusualBoards);
    Assert.Null(summary.UnusualBoardNote);

    // A kept-only summary carries the kept count in the rollup without triggering Worth a look.
    var keptOnly = RoundSummary.Build([
      new RunEntry(RunEvent.Start, "Listings Started") { WrittenAt = At },
      Entry(ItemOutcome.Skipped, "Astral Silk HQ", "Skip: Left at 75. Market price (50g) is below your 75g minimum.", "RetainerA"),
      new RunEntry(RunEvent.End, "Listings Complete") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "10 repriced, 2 held") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "5,000 gil on market (checked)") { WrittenAt = At },
    ]);
    Assert.Equal(1, keptOnly.KeptCount);
    Assert.False(keptOnly.HasWorthALook);
    Assert.Equal(["10 repriced, 2 held, 1 kept · 5,000g checked"], keptOnly.RollupLines);

    // List: Posted at X under CrazySkipped + EmptyBoard parses price & low-ball count, falling back to UnusualBoardNote only when rows are absent.
    var listUnusual = RoundSummary.Build([
      new RunEntry(RunEvent.Start, "Retainer Listings Started") { WrittenAt = At },
      Entry(ItemOutcome.CrazySkipped, "Oak Chair", "List: Posted at 1,500, 1st in line. Front 3 are low balls at 100.", "RetainerA"),
      Entry(ItemOutcome.EmptyBoard, "Cedar Chair HQ", "List: Posted at 12,000, 1st in line.", "RetainerA"),
      new RunEntry(RunEvent.End, "Retainer Listings Complete") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "2 listed") { WrittenAt = At },
    ]);
    Assert.Equal(
      [
        new UnusualBoardItem("Oak Chair", 1_500, "3 low balls"),
        new UnusualBoardItem("Cedar Chair", 12_000, "empty board", IsHq: true),
      ],
      listUnusual.UnusualBoards);
    Assert.Equal([new BigTicketListing("Cedar Chair", 12_000, IsHq: true)], listUnusual.BigTickets);
    Assert.Null(listUnusual.UnusualBoardNote);
  }

  [Fact]
  public void Build_RemovesHqKeptBelowFloor_WhenPullLogOmitsHqSuffix_UnlessExactNqAlsoKept()
  {
    var hqOnlyPulledWithoutSuffix = RoundSummary.Build([
      new RunEntry(RunEvent.Start, "Listings Started - 9:00 PM") { WrittenAt = At },
      new RetainerHeader("RetainerA") { WrittenAt = At },
      Entry(ItemOutcome.Skipped, "Cobalt Plate HQ", "Skip: Left at 80. Market price (40g) is below your 75g minimum.", ""),
      new RunEntry(RunEvent.End, "Listings Complete - 9:02 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "5 repriced") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "Retainer Updates Started - 9:03 PM") { WrittenAt = At },
      new RetainerHeader("RetainerA") { WrittenAt = At },
      Entry(ItemOutcome.VendorSold, "Cobalt Plate", "Vendor: Sold 1 for 50. Pulled & vendored from Review.", ""),
      new RunEntry(RunEvent.End, "Retainer Updates Complete - 9:04 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 worked") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 vendor-sold for 50 gil") { WrittenAt = At },
    ]);

    Assert.Equal(0, hqOnlyPulledWithoutSuffix.KeptCount);
    Assert.Empty(hqOnlyPulledWithoutSuffix.KeptBelowFloor);
    Assert.Equal(["5 repriced", "1 vendored · 50g"], hqOnlyPulledWithoutSuffix.RollupLines);

    var nqAndHqBothBelowFloor = RoundSummary.Build([
      new RunEntry(RunEvent.Start, "Listings Started - 9:00 PM") { WrittenAt = At },
      new RetainerHeader("RetainerA") { WrittenAt = At },
      Entry(ItemOutcome.Skipped, "Cobalt Plate", "Skip: Left at 80. Market price (40g) is below your 75g minimum.", ""),
      Entry(ItemOutcome.Skipped, "Cobalt Plate HQ", "Skip: Left at 90. Market price (40g) is below your 75g minimum.", ""),
      new RunEntry(RunEvent.End, "Listings Complete - 9:02 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "5 repriced") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "Retainer Updates Started - 9:03 PM") { WrittenAt = At },
      new RetainerHeader("RetainerA") { WrittenAt = At },
      Entry(ItemOutcome.VendorSold, "Cobalt Plate", "Vendor: Sold 1 for 50. Pulled & vendored from Review.", ""),
      new RunEntry(RunEvent.End, "Retainer Updates Complete - 9:04 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 worked") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 vendor-sold for 50 gil") { WrittenAt = At },
    ]);

    Assert.Equal(1, nqAndHqBothBelowFloor.KeptCount);
    Assert.Equal(["Cobalt Plate HQ @ RetainerA"], nqAndHqBothBelowFloor.KeptBelowFloor);
  }

  [Fact]
  public void RunLogReviewState_Resolve_TracksPendingReviewBadgeAndBannerAcrossRoundLifecycle()
  {
    // Live round paused at Review with flagged standing items -> amber Needs Review badge + banner.
    var pausedAtReview = RunLogReviewState.Resolve(new RunLogReviewInputs(
      RoundLive: true, RoundEnded: false, TriageDone: false, AtReview: true, ReviewItemCount: 2, RunComplete: true));
    Assert.Equal(new RunLogReviewState(ShowBanner: true, PendingCount: 2, NeedsReviewBadge: true), pausedAtReview);

    // Full Round bag-only Review (0 standing/eye flags) still advertises Review readiness.
    var bagOnlyAtReview = RunLogReviewState.Resolve(new RunLogReviewInputs(
      RoundLive: true, RoundEnded: false, TriageDone: false, AtReview: true, ReviewItemCount: 0, RunComplete: true));
    Assert.Equal(new RunLogReviewState(ShowBanner: true, PendingCount: 0, NeedsReviewBadge: true), bagOnlyAtReview);

    // Restored pre-Deck Review before any session run completes still shows banner/badge.
    var restoredPreDeckZero = RunLogReviewState.Resolve(new RunLogReviewInputs(
      RoundLive: true, RoundEnded: false, TriageDone: false, AtReview: true, ReviewItemCount: 0, RunComplete: false));
    Assert.Equal(new RunLogReviewState(ShowBanner: true, PendingCount: 0, NeedsReviewBadge: true), restoredPreDeckZero);

    var restoredPreDeckWithItems = RunLogReviewState.Resolve(new RunLogReviewInputs(
      RoundLive: true, RoundEnded: false, TriageDone: false, AtReview: true, ReviewItemCount: 1, RunComplete: false));
    Assert.Equal(new RunLogReviewState(ShowBanner: true, PendingCount: 1, NeedsReviewBadge: true), restoredPreDeckWithItems);

    // Continue commits Review (TriageDone = true, AtReview = false) -> banner and badge clear even if items remain.
    var afterContinue = RunLogReviewState.Resolve(new RunLogReviewInputs(
      RoundLive: true, RoundEnded: false, TriageDone: true, AtReview: false, ReviewItemCount: 1, RunComplete: true));
    Assert.Equal(new RunLogReviewState(ShowBanner: false, PendingCount: 0, NeedsReviewBadge: false), afterContinue);

    // Round ended -> never shows Review banner/badge even if Keep Listed rows remain.
    var endedRound = RunLogReviewState.Resolve(new RunLogReviewInputs(
      RoundLive: false, RoundEnded: true, TriageDone: true, AtReview: false, ReviewItemCount: 3, RunComplete: true));
    Assert.Equal(new RunLogReviewState(ShowBanner: false, PendingCount: 0, NeedsReviewBadge: false), endedRound);

    // Standalone Pinch outside a Round with completed standing items -> shows banner/badge.
    var standalonePinch = RunLogReviewState.Resolve(new RunLogReviewInputs(
      RoundLive: false, RoundEnded: false, TriageDone: false, AtReview: false, ReviewItemCount: 3, RunComplete: true));
    Assert.Equal(new RunLogReviewState(ShowBanner: true, PendingCount: 3, NeedsReviewBadge: true), standalonePinch);

    // Standalone Pinch before run completion -> stays off.
    var standaloneRunning = RunLogReviewState.Resolve(new RunLogReviewInputs(
      RoundLive: false, RoundEnded: false, TriageDone: false, AtReview: false, ReviewItemCount: 3, RunComplete: false));
    Assert.Equal(new RunLogReviewState(ShowBanner: false, PendingCount: 0, NeedsReviewBadge: false), standaloneRunning);
  }
}
