using System;
using System.Collections.Generic;
using Scrooge.Windows;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE RUN LOG'S TEXT (seam 3): the one builder behind the Ledger's Copy All, and behind the
/// capsule's <c>run-log.txt</c>, so a paste and the file can never differ. One sample
/// transcript goes through it and comes out as a text written out by hand.
///
/// <para><b>How the literals spell newlines</b>: each line ends in <c>\n</c> in the literal.
/// The builder writes <see cref="Environment.NewLine"/> (it appends lines), so the literal's
/// <c>\n</c> is swapped for that before comparing - <c>\r\n</c> on the Windows the game runs
/// on, <c>\n</c> on the Linux the tests also run on.</para>
/// </summary>
public class RunLogTextTests
{
  private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);

  /// <summary>The sample Round's rail: one stage done, one halted, one waiting with a measured ETA.</summary>
  internal static readonly IReadOnlyList<RailRow> SampleRail =
  [
    new RailRow(RoundStage.Pinch, RailState.Done, 0, null),
    new RailRow(RoundStage.Desynth, RailState.Halted, 4, null),
    new RailRow(RoundStage.TurnIn, RailState.Pending, 10, 120_000),
  ];

  /// <summary>The sample Round's halt.</summary>
  internal static readonly RoundHalt SampleHalt = new(RoundStage.Desynth, "melt halted - the salvage window closed. Open it and resume.");

  /// <summary>
  /// The sample transcript: a run's start, a retainer, a voice line with a two-line hover, a
  /// melt said plainly and one whose message only qualifies the act, a yield (the copy has
  /// never carried yields), a turn-in, an entry with no prefix of its own, a summary, the end.
  /// </summary>
  internal static IReadOnlyList<ILogItem> SampleEntries() =>
  [
    new RunEntry(RunEvent.Start, "Pinch Run Started — 9:15 PM") { WrittenAt = At },
    new RetainerHeader("Ashgrove") { WrittenAt = At },
    new LogEntry(ItemOutcome.EmptyBoard, "Ashgrove", "Cotton Yarn", "listed at 1,200 - nobody in the queue")
    {
      WrittenAt = At,
      Hover = "no sellers on the board\nlast 20 sales 900-1,400",
    },
    new LogEntry(ItemOutcome.Desynthed, "Ashgrove", "Aetherial Ring", "desynthed") { WrittenAt = At },
    new LogEntry(ItemOutcome.Desynthed, "Ashgrove", "Iron Ring", "desynthed (HQ)") { WrittenAt = At },
    new YieldEntry("Iron Ore", 2, false, 300) { WrittenAt = At },
    new LogEntry(ItemOutcome.TurnedIn, "Ashgrove", "Bronze Sword", "+120 seals") { WrittenAt = At },
    new LogEntry(ItemOutcome.Banned, "Ashgrove", "Wind Shard", "") { WrittenAt = At },
    new RunEntry(RunEvent.Summary, "2 desynthed") { WrittenAt = At },
    new RunEntry(RunEvent.End, "Pinch Run Complete — 9:40 PM") { WrittenAt = At },
  ];

  /// <summary>The sample transcript's lines after the rail, as Copy All has always written them.</summary>
  private const string SampleBody =
    "--- Pinch Run Started — 9:15 PM ---\n"
    + "[Ashgrove]\n"
    + "  Cotton Yarn — listed at 1,200 - nobody in the queue\n"
    + "      no sellers on the board\n"
    + "      last 20 sales 900-1,400\n"
    + "  Desynthed: Aetherial Ring\n"
    + "  Desynthed: Iron Ring — (HQ)\n"
    + "  Turned in: Bronze Sword — +120 seals\n"
    + "  Banned: Wind Shard\n"
    + "  2 desynthed\n"
    + "--- Pinch Run Complete — 9:40 PM ---\n";

  private static string Lines(string literal) => literal.Replace("\n", Environment.NewLine);

  [Fact]
  public void ARoundsTranscript_LeadsWithTheStageChecklist_ThenReadsAsTheWindowDoes()
  {
    var text = RunLogText.Build(SampleRail, SampleHalt, SampleEntries(), rulingsOwed: 3);

    Assert.Equal(Lines(
      "Round\n"
      + " x Listings\n"
      + " ! Desynth (4)\n"
      + " . GC Turn-in (10)\n"
      + "melt halted - the salvage window closed. Open it and resume.\n"
      + "\n"
      + SampleBody
      + "\n"
      + "3 items need a ruling\n"), text);
  }

  [Fact]
  public void NoRail_GivesNoChecklist_AndOneRulingIsSaidInTheSingular()
  {
    var text = RunLogText.Build(null, null, SampleEntries(), rulingsOwed: 1);

    Assert.Equal(Lines(SampleBody + "\n" + "1 item needs a ruling\n"), text);
  }

  [Fact]
  public void ARailWithNoHalt_HasNoHaltLine_AndNoRulingsOwed_HasNoTail()
  {
    var rows = new List<RailRow> { new(RoundStage.TurnIn, RailState.Current, 10, 120_000) };

    var text = RunLogText.Build(rows, null, [], rulingsOwed: 0);

    Assert.Equal(Lines("Round - ~2m of work left\n" + " > GC Turn-in (10)\n" + "\n"), text);
  }

  [Fact]
  public void SummaryCounts_EmptyTranscript_ReturnsZeros()
  {
    var counts = RunLogSummary.Compute([]);

    Assert.Equal(new RunLogCounts(0, 0, 0, 0, 0, 0), counts);
    Assert.False(counts.HasAny);
  }

  [Fact]
  public void SummaryCounts_TalliesAllFiveOutcomesAcrossRoundChapters_WithoutDoubleCountingLaneHeld()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Listings Started - 9:00 PM") { WrittenAt = At },
      new LogEntry(ItemOutcome.LaneHeld, "A", "Thin Item 1", "Hold.") { WrittenAt = At },
      new LogEntry(ItemOutcome.LaneHeld, "A", "Thin Item 2", "Hold.") { WrittenAt = At },
      new LogEntry(ItemOutcome.VendorSold, "A", "Cheap Sword", "Sold") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Listings Complete - 9:05 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "114 repriced, 15 held") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "2 held") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "Desynth Started - 9:06 PM") { WrittenAt = At },
      new LogEntry(ItemOutcome.Desynthed, "", "Ring 1", "desynthed") { WrittenAt = At },
      new LogEntry(ItemOutcome.Desynthed, "", "Ring 2", "desynthed") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Desynth Complete - 9:07 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "2 desynthed") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "GC Turn-In Started - 9:08 PM") { WrittenAt = At },
      new LogEntry(ItemOutcome.TurnedIn, "Grand Company", "Sword 1", "+100 seals") { WrittenAt = At },
      new RunEntry(RunEvent.End, "GC Turn-In Complete - 9:09 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "1 turned in") { WrittenAt = At },
    ];

    var counts = RunLogSummary.Compute(entries);

    Assert.Equal(new RunLogCounts(Repriced: 114, Held: 17, Listed: 0, Vendored: 1, Desynthed: 2, Gc: 1), counts);
    Assert.True(counts.HasAny);
  }

  [Fact]
  public void SummaryCounts_PinchWithZeroRepricedAndBothHeldKinds_DoesNotDoubleCountLaneHeld()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Listings Started") { WrittenAt = At },
      new LogEntry(ItemOutcome.LaneHeld, "A", "Thin 1", "Hold.") { WrittenAt = At },
      new LogEntry(ItemOutcome.LaneHeld, "A", "Thin 2", "Hold.") { WrittenAt = At },
      new LogEntry(ItemOutcome.LaneHeld, "A", "Silent 3", "Hold.") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Listings Complete") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "5 held") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "3 held - 2 thin tape, 1 board silent") { WrittenAt = At },
    ];

    var counts = RunLogSummary.Compute(entries);

    Assert.Equal(new RunLogCounts(Repriced: 0, Held: 8, Listed: 0, Vendored: 0, Desynthed: 0, Gc: 0), counts);
  }

  [Fact]
  public void SummaryCounts_ZeroRepricedZeroKeptAndThreeLaneHeld_CountsThreeHeld()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Listings Started") { WrittenAt = At },
      new LogEntry(ItemOutcome.LaneHeld, "A", "Thin 1", "Hold.") { WrittenAt = At },
      new LogEntry(ItemOutcome.LaneHeld, "A", "Thin 2", "Hold.") { WrittenAt = At },
      new LogEntry(ItemOutcome.LaneHeld, "A", "Thin 3", "Hold.") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Listings Complete") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "0 repriced") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "3 held") { WrittenAt = At },
    ];

    var counts = RunLogSummary.Compute(entries);

    Assert.Equal(new RunLogCounts(Repriced: 0, Held: 3, Listed: 0, Vendored: 0, Desynthed: 0, Gc: 0), counts);
  }

  [Fact]
  public void SummaryCounts_LiveCountersAddToCompletedChapters()
  {
    var counts = RunLogSummary.Compute(SampleEntries(), liveAdjusted: 4, liveHeld: 2, liveListed: 5);

    Assert.Equal(new RunLogCounts(Repriced: 4, Held: 2, Listed: 5, Vendored: 0, Desynthed: 2, Gc: 1), counts);
  }

  [Fact]
  public void SummaryCounts_TalliesRetainerListedHeadline_AndSetsHasAnyWhenOnlyListed()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Retainer Listings Started - 9:13 PM") { WrittenAt = At },
      new LogEntry(ItemOutcome.Listed, "Ashgrove", "Dye A", "List: Posted at 12,000.") { WrittenAt = At },
      new LogEntry(ItemOutcome.PostedFromRecon, "Ashgrove", "Dye B", "List: Posted at 900. Priced from your bag scan, 5 minutes old.") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Retainer Listings Complete - 9:18 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "38 listed") { WrittenAt = At },
    ];

    var counts = RunLogSummary.Compute(entries);

    Assert.Equal(new RunLogCounts(Repriced: 0, Held: 0, Listed: 38, Vendored: 0, Desynthed: 0, Gc: 0), counts);
    Assert.True(counts.HasAny);

    var liveOnly = RunLogSummary.Compute([], liveListed: 3);
    Assert.Equal(3, liveOnly.Listed);
    Assert.True(liveOnly.HasAny);
  }

  [Fact]
  public void ListedOutcome_FormatsAsVoiceLineWithHoverInCopyAllText()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new LogEntry(ItemOutcome.Listed, "Ashgrove", "Metallic Orange Dye", "List: Posted at 12,500, 1st in line.")
      {
        WrittenAt = At,
        Hover = "4 sellers; 4 from 12,501-14,000",
      },
    ];

    var text = RunLogText.Build(null, null, entries, rulingsOwed: 0);

    Assert.Equal(Lines(
      "  Metallic Orange Dye — List: Posted at 12,500, 1st in line.\n"
      + "      4 sellers; 4 from 12,501-14,000\n"), text);
  }

  [Fact]
  public void SummaryCounts_CancelledHawkRunWithoutSummary_FallsBackToListedRows()
  {
    IReadOnlyList<ILogItem> entries =
    [
      new RunEntry(RunEvent.Start, "Retainer Listings Started - 9:13 PM") { WrittenAt = At },
      new LogEntry(ItemOutcome.Listed, "Ashgrove", "Dye A", "List: Posted at 12,000.") { WrittenAt = At },
      new LogEntry(ItemOutcome.PostedFromRecon, "Ashgrove", "Dye B", "List: Posted at 900. Priced from your bag scan, 5 minutes old.") { WrittenAt = At },
      new LogEntry(ItemOutcome.EmptyBoard, "Ashgrove", "Dye C", "List: Posted at 5,000, 1st in line.") { WrittenAt = At },
      new LogEntry(ItemOutcome.Skipped, "Ashgrove", "Dye D", "Skip: Market price (10g) is below your 50g minimum.") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Retainer Listings Cancelled - 9:15 PM") { WrittenAt = At },
    ];

    var counts = RunLogSummary.Compute(entries);

    Assert.Equal(new RunLogCounts(Repriced: 0, Held: 0, Listed: 3, Vendored: 0, Desynthed: 0, Gc: 0), counts);
    Assert.True(counts.HasAny);
  }

  [Fact]
  public void SummaryCounts_InProgressHawkRunWithRowsAndLiveCounter_DoesNotDoubleCount()
  {
    IReadOnlyList<ILogItem> inProgress =
    [
      new RunEntry(RunEvent.Start, "Retainer Listings Started - 9:13 PM") { WrittenAt = At },
      new LogEntry(ItemOutcome.Listed, "Ashgrove", "Dye A", "List: Posted at 12,000.") { WrittenAt = At },
      new LogEntry(ItemOutcome.PostedFromRecon, "Ashgrove", "Dye B", "List: Posted at 900. Priced from your bag scan, 5 minutes old.") { WrittenAt = At },
      new LogEntry(ItemOutcome.EmptyBoard, "Ashgrove", "Dye C", "List: Posted at 5,000, 1st in line.") { WrittenAt = At },
      new LogEntry(ItemOutcome.Skipped, "Ashgrove", "Dye D", "Skip: Market price (10g) is below your 50g minimum.") { WrittenAt = At },
    ];

    Assert.Equal(3, RunLogSummary.Compute(inProgress, liveListed: 3).Listed);
    Assert.Equal(4, RunLogSummary.Compute(inProgress, liveListed: 4).Listed);

    IReadOnlyList<ILogItem> priorPlusLive =
    [
      new RunEntry(RunEvent.Start, "Retainer Listings Started - 9:00 PM") { WrittenAt = At },
      new LogEntry(ItemOutcome.Listed, "Ashgrove", "Earlier Dye", "List: Posted at 10,000.") { WrittenAt = At },
      new RunEntry(RunEvent.End, "Retainer Listings Complete - 9:05 PM") { WrittenAt = At },
      new RunEntry(RunEvent.Summary, "38 listed") { WrittenAt = At },
      new RunEntry(RunEvent.Start, "Retainer Listings Started - 9:13 PM") { WrittenAt = At },
      new LogEntry(ItemOutcome.Listed, "Ashgrove", "Dye A", "List: Posted at 12,000.") { WrittenAt = At },
      new LogEntry(ItemOutcome.PostedFromRecon, "Ashgrove", "Dye B", "List: Posted at 900. Priced from your bag scan, 5 minutes old.") { WrittenAt = At },
    ];

    Assert.Equal(40, RunLogSummary.Compute(priorPlusLive, liveListed: 2).Listed);
  }
}
