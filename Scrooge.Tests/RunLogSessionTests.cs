using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Scrooge.Windows;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Unit tests for <see cref="RunLogRun"/>, <see cref="RunLogRenderedSection"/>,
/// and <see cref="RunLogSession"/>: lifecycle modes, counter totals, Round carry/hold
/// boundaries, EnableLedger = false suppression, cached derivations, transcript filtering,
/// and pace stage mapping.
/// </summary>
public class RunLogSessionTests
{
  private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 21, 15, 0, TimeSpan.Zero);

  private static FakeClock NewClock() => new(BaseTime);

  private static string ExpectedClockTime(IClock clock)
    => clock.UtcNow.LocalDateTime.ToString("h:mm tt", CultureInfo.InvariantCulture);

  [Fact]
  public void LabelsTitlesAndStageForRate_MapAllModesAndStandingRuns()
  {
    var clock = NewClock();

    var pinch = new RunLogRun(clock) { Mode = RunMode.Pinch };
    var standing = new RunLogRun(clock) { Mode = RunMode.Pinch, IsStandingRun = true };
    var hawk = new RunLogRun(clock) { Mode = RunMode.Hawk };
    var recon = new RunLogRun(clock) { Mode = RunMode.Recon };
    var desynth = new RunLogRun(clock) { Mode = RunMode.Desynth };
    var gc = new RunLogRun(clock) { Mode = RunMode.Gc };
    var coffer = new RunLogRun(clock) { Mode = RunMode.Coffer };

    Assert.Equal("Listings", RunLogSession.LabelOf(pinch));
    Assert.Equal("Retainer Updates", RunLogSession.LabelOf(standing));
    Assert.Equal("Retainer Listings", RunLogSession.LabelOf(hawk));
    Assert.Equal("Bag Scan", RunLogSession.LabelOf(recon));
    Assert.Equal("Desynth", RunLogSession.LabelOf(desynth));
    Assert.Equal("GC Turn-in", RunLogSession.LabelOf(gc));
    Assert.Equal("Venture Coffers", RunLogSession.LabelOf(coffer));

    Assert.Equal("Scrooge - Run Log (Listings)", RunLogSession.TitleOf(pinch));
    Assert.Equal("Scrooge - Run Log (Retainers)", RunLogSession.TitleOf(standing));
    Assert.Equal("Scrooge - Run Log (Retainers)", RunLogSession.TitleOf(hawk));
    Assert.Equal("Scrooge - Run Log (Bag Scan)", RunLogSession.TitleOf(recon));
    Assert.Equal("Scrooge - Run Log (Desynth)", RunLogSession.TitleOf(desynth));
    Assert.Equal("Scrooge - Run Log (GC Turn-in)", RunLogSession.TitleOf(gc));
    Assert.Equal("Scrooge - Run Log (Coffers)", RunLogSession.TitleOf(coffer));

    Assert.Equal(RoundStage.Pinch, RunLogSession.StageForRate(pinch));
    Assert.Equal(RoundStage.BellRun, RunLogSession.StageForRate(standing));
    Assert.Equal(RoundStage.BellRun, RunLogSession.StageForRate(hawk));
    Assert.Equal(RoundStage.Recon, RunLogSession.StageForRate(recon));
    Assert.Equal(RoundStage.Desynth, RunLogSession.StageForRate(desynth));
    Assert.Equal(RoundStage.TurnIn, RunLogSession.StageForRate(gc));
    Assert.Null(RunLogSession.StageForRate(coffer));
  }

  [Fact]
  public void RunLogRun_MutationsBumpVersionAndTrackCountersAndCounts()
  {
    var clock = NewClock();
    var run = new RunLogRun(clock) { Mode = RunMode.Pinch };
    Assert.Equal(0, run.Version);

    run.CurrentRetainer = "RetainerA";
    var v1 = run.Version;
    Assert.True(v1 > 0);

    run.AddLogEntry(ItemOutcome.Skipped, "Cheap Ring", "Skip: Left at 80.", hover: "floor 100", itemId: 42, isHq: true);
    run.AddLogEntry(ItemOutcome.NoData, "Rare Dye", "Skip: Nothing posted.");
    run.AddLogEntry(ItemOutcome.EmptyBoard, "Cedar Plank", "Reprice: From 800 to 950, 1st in line.");
    // Same retainer again emits only one RetainerHeader.
    Assert.Equal(4, run.Entries.Count);
    Assert.IsType<RetainerHeader>(run.Entries[0]);

    run.CurrentRetainer = "RetainerB";
    run.AddLogEntry(ItemOutcome.Skipped, "Old Hat", "Skip: Left at 75.");
    Assert.Equal(6, run.Entries.Count);

    run.AddRunEntry(RunEvent.Summary, "ignored when disabled", enableLedger: false);
    var versionBeforeDisabled = run.Version;
    Assert.Equal(6, run.Entries.Count);
    run.AddRunEntry(RunEvent.Summary, "1 empty board repriced");
    Assert.Equal(7, run.Entries.Count);
    Assert.Equal(versionBeforeDisabled + 1, run.Version);

    run.AddYieldEntry("Clear Demimateria", 2, false, 450);
    Assert.Equal(450L, run.MaterialsValueGil);

    run.IncrementAdjusted();
    run.IncrementHeld();
    run.AddListingValue(125_000L);
    run.AddVendorSale(300L);
    run.AddVendorSale(200L);

    Assert.Equal(1, run.ItemsAdjusted);
    Assert.Equal(1, run.ItemsHeld);
    Assert.Equal(125_000L, run.TotalListingGil);
    Assert.Equal(2, run.VendorSoldCount);
    Assert.Equal(500L, run.VendorSoldGil);
    Assert.Equal(2, run.SkippedCount);
    Assert.Equal(1, run.NoDataCount);
    Assert.Equal(1, run.CountOutcome(ItemOutcome.EmptyBoard));

    var versionBeforeComplete = run.Version;
    run.MarkComplete();
    Assert.True(run.IsComplete);
    Assert.True(run.Version > versionBeforeComplete);
  }

  [Fact]
  public void CompleteRun_WritesModeSpecificHeadlinesAndSummaries()
  {
    var clock = NewClock();
    var session = new RunLogSession(clock);

    // Pinch run with adjusted, held, skipped, no-data, lane outcomes, and vendor sales.
    var pinch = session.StartRun(RunMode.Pinch);
    session.SetCurrentRetainer("RetainerA");
    session.AddEntry(ItemOutcome.Listed, "Dye A", "Reprice: From 500 to 450.");
    session.IncrementAdjusted();
    session.AddEntry(ItemOutcome.LaneHeld, "Cloth B", RunLogVoice.Skip(400, RunLogVoice.Reasons.TooFewSales));
    session.IncrementHeld();
    session.AddEntry(ItemOutcome.LaneHeld, "Ore C", RunLogVoice.Skip(null, RunLogVoice.Reasons.BoardSilent));
    session.IncrementHeld();
    session.AddEntry(ItemOutcome.Skipped, "Hat D", "Skip: Left at 80.");
    session.AddEntry(ItemOutcome.NoData, "Gem E", "Skip: Nothing posted.");
    session.AddEntry(ItemOutcome.CrazySkipped, "Table F", "Reprice: From 300 to 290.");
    session.AddEntry(ItemOutcome.EmptyBoard, "Plank G", "Reprice: From 800 to 900.");
    session.AddEntry(ItemOutcome.PremiumFromNq, "Coat H", "Reprice: From 900 to 1,200.");
    session.AddEntry(ItemOutcome.Warned, "Vial I", "Warn: Ask is low.");
    session.AddEntry(ItemOutcome.RepriceCapped, "Glove J", "Reprice: From 100 to 200.");
    session.AddEntry(ItemOutcome.PostedFromRecon, "Boot K", "List: Posted at 1,500.");
    session.AddVendorSale(750L);
    session.AddListingValue(1_254_773L);
    clock.Advance(TimeSpan.FromMinutes(3));
    session.CompleteRun(pinch, itemsProcessed: 11);

    var summaries = pinch.Entries.OfType<RunEntry>().Where(e => e.EventType == RunEvent.Summary).Select(e => e.Message).ToList();
    Assert.Contains($"Listings Started - {ExpectedClockTime(NewClock())}", pinch.Entries.OfType<RunEntry>().First(e => e.EventType == RunEvent.Start).Message);
    Assert.Contains($"Listings Complete - {ExpectedClockTime(clock)}", pinch.Entries.OfType<RunEntry>().First(e => e.EventType == RunEvent.End).Message);
    Assert.Contains("1 repriced, 2 held", summaries);
    Assert.Contains("1 skipped", summaries);
    Assert.Contains("1 no data", summaries);
    Assert.Contains("1 item stepped past crashers", summaries);
    Assert.Contains("1 empty board repriced", summaries);
    Assert.Contains("2 held - 1 thin tape, 1 board silent", summaries);
    Assert.Contains("1 HQ priced off its NQ history", summaries);
    Assert.Contains("1 warning waiting on you", summaries);
    Assert.Contains("1 climb capped to one step", summaries);
    Assert.Contains("1 posted from banked bag scan", summaries);
    Assert.Contains("1 vendor-sold for 750 gil", summaries);
    Assert.Contains("1,254,773 gil on market (checked)", summaries);

    // Hawk run.
    var hawk = session.StartRun(RunMode.Hawk);
    session.SetCurrentRetainer("RetainerA");
    session.AddEntry(ItemOutcome.EmptyBoard, "Dye X", "List: Posted at 5,000.");
    session.IncrementAdjusted();
    session.AddListingValue(5_000L);
    session.CompleteRun(hawk, itemsProcessed: 1);
    var hawkSummaries = hawk.Entries.OfType<RunEntry>().Where(e => e.EventType == RunEvent.Summary).Select(e => e.Message).ToList();
    Assert.Equal(["1 listed", "1 empty board listed", "5,000 gil put on market this run"], hawkSummaries);

    // Recon run.
    var recon = session.StartRun(RunMode.Recon);
    session.SetCurrentRetainer("RetainerA");
    session.AddEntry(ItemOutcome.Reconned, "Yarn Y", "Bag Scan: Would ask 1,200.");
    session.CompleteRun(recon, itemsProcessed: 1);
    var reconSummaries = recon.Entries.OfType<RunEntry>().Where(e => e.EventType == RunEvent.Summary).Select(e => e.Message).ToList();
    Assert.Equal(["1 decision banked"], reconSummaries);

    // Desynth run with yield.
    var desynth = session.StartRun(RunMode.Desynth);
    session.SetCurrentRetainer("Desynth");
    session.AddEntry(ItemOutcome.Desynthed, "Iron Ring", "desynthed");
    session.AddYield("Iron Ore", 2, false, 300);
    session.CompleteRun(desynth, itemsProcessed: 1);
    var desynthSummaries = desynth.Entries.OfType<RunEntry>().Where(e => e.EventType == RunEvent.Summary).Select(e => e.Message).ToList();
    Assert.Equal(["1 desynthed", "~300 gil in materials (cached prices)"], desynthSummaries);

    // GC run.
    var gc = session.StartRun(RunMode.Gc);
    session.SetCurrentRetainer("Grand Company");
    session.AddEntry(ItemOutcome.TurnedIn, "Bronze Sword", "turned in for 400 seals");
    session.CompleteRun(gc, itemsProcessed: 1);
    Assert.Equal(["1 turned in"], gc.Entries.OfType<RunEntry>().Where(e => e.EventType == RunEvent.Summary).Select(e => e.Message).ToList());

    // Coffer run.
    var coffer = session.StartRun(RunMode.Coffer);
    session.SetCurrentRetainer("Venture Coffers");
    session.AddEntry(ItemOutcome.Unlocked, "Jet Black Dye", "unlocked from a Venture Coffer");
    session.CompleteRun(coffer, itemsProcessed: 1);
    Assert.Equal(["1 coffer opened"], coffer.Entries.OfType<RunEntry>().Where(e => e.EventType == RunEvent.Summary).Select(e => e.Message).ToList());

    // Standing run with vendor sale.
    var standing = session.StartRun(RunMode.Pinch, isStandingRun: true);
    session.SetCurrentRetainer("RetainerA");
    session.AddVendorSale(1_200L);
    session.CompleteRun(standing, itemsProcessed: 1);
    Assert.Equal(["1 worked", "1 vendor-sold for 1,200 gil"],
      standing.Entries.OfType<RunEntry>().Where(e => e.EventType == RunEvent.Summary).Select(e => e.Message).ToList());
  }

  [Fact]
  public void RoundHoldCarryRehydrateReleaseShowEndedBookAndNotes_PreserveBookAcrossBoundaries()
  {
    var clock = NewClock();
    var banked = new List<(long RunId, string Stage, IReadOnlyList<RoundLogLine> Lines)>();
    var session = new RunLogSession(clock, (runId, lines) => banked.Add((runId, lines[0].Stage, lines)));

    session.HoldForRound(runId: 42);
    Assert.True(session.IsHolding);

    var pinch = session.StartRun(RunMode.Pinch);
    session.SetCurrentRetainer("RetainerA");
    session.AddEntry(ItemOutcome.Listed, "Dye A", "Reprice: From 500 to 400.");
    session.IncrementAdjusted();
    session.CompleteRun(pinch, itemsProcessed: 1);

    // Chapter banked once under Pinch, and not duplicated when visible entries are read.
    Assert.Single(banked);
    Assert.Equal((42L, "Pinch"), (banked[0].RunId, banked[0].Stage));
    var expectedPinchCount = pinch.Entries.Count;
    Assert.Equal(expectedPinchCount, session.GetVisibleEntries().Count);

    // Adding a round note adopts and banks under the requested stage.
    session.AddRoundNote(RoundStage.Recon, "All retainers full - skipped Bag Scan.");
    Assert.Equal(2, banked.Count);
    Assert.Equal((42L, "Recon"), (banked[1].RunId, banked[1].Stage));
    Assert.Equal(expectedPinchCount + 1, session.GetVisibleEntries().Count);

    // Mid-round cancel banks what ran up to the halt.
    var melt = session.StartRun(RunMode.Desynth);
    session.SetCurrentRetainer("Desynth");
    session.AddEntry(ItemOutcome.Desynthed, "Ring 1", "desynthed");
    session.CancelRun(melt);
    Assert.Equal(3, banked.Count);
    Assert.Equal((42L, "Desynth"), (banked[2].RunId, banked[2].Stage));

    // Rehydrate on a fresh session restores lines without re-banking, and keeps holding.
    var bankedLines = banked.SelectMany(b => b.Lines).ToList();
    var rehydratedBankCalls = 0;
    var restored = new RunLogSession(clock, (_, _) => rehydratedBankCalls++);
    restored.RehydrateForRound(42, bankedLines);

    Assert.True(restored.IsHolding);
    Assert.Equal(0, rehydratedBankCalls);
    Assert.Equal(bankedLines.Count, restored.GetVisibleEntries().Count);

    // Continuing after rehydrate banks new chapters under the same run id.
    var gc = restored.StartRun(RunMode.Gc);
    restored.SetCurrentRetainer("Grand Company");
    restored.AddEntry(ItemOutcome.TurnedIn, "Sword", "turned in for 500 seals");
    restored.CompleteRun(gc, itemsProcessed: 1);
    Assert.Equal(1, rehydratedBankCalls);

    // Releasing hold keeps the standing book visible and stops further banking.
    var countAtRelease = restored.GetVisibleEntries().Count;
    restored.ReleaseRoundHold();
    Assert.False(restored.IsHolding);
    Assert.Equal(countAtRelease, restored.GetVisibleEntries().Count);

    // ShowEndedBook loads an ended round into an empty session, but refuses to clobber a non-empty one.
    var endedBankCalls = 0;
    var postReload = new RunLogSession(clock, (_, _) => endedBankCalls++);
    postReload.ShowEndedBook(bankedLines);
    Assert.False(postReload.IsHolding);
    Assert.Equal(0, endedBankCalls);
    Assert.Equal(bankedLines.Count, postReload.GetVisibleEntries().Count);

    // Clobber guard: calling ShowEndedBook again leaves existing book intact.
    postReload.ShowEndedBook([new RoundLogLine(1, 100, "Pinch", RoundLogKind.Run, "Summary", "", "should not clobber")]);
    Assert.Equal(bankedLines.Count, postReload.GetVisibleEntries().Count);

    // Next standalone run supersedes the standing ended book.
    var standalone = postReload.StartRun(RunMode.Hawk);
    postReload.AddEntry(ItemOutcome.Listed, "Fresh Dye", "List: Posted at 9,000.");
    postReload.CompleteRun(standalone, itemsProcessed: 1);
    Assert.Equal(standalone.Entries.Count, postReload.GetVisibleEntries().Count);
  }

  [Fact]
  public void EnableLedgerFalse_SuppressesAllTranscriptWritesBookMutationsAndBanking()
  {
    var clock = NewClock();
    var bankCalls = 0;
    var session = new RunLogSession(clock, (_, _) => bankCalls++);

    session.HoldForRound(runId: 99);
    var run = new RunLogRun(clock) { Mode = RunMode.Desynth };

    session.StartRun(run, enableLedger: false);
    session.SetCurrentRetainer("IgnoredRetainer");
    session.AddEntry(ItemOutcome.Desynthed, "Iron Ring", "desynthed", enableLedger: false);
    session.AddEntry(ItemOutcome.Listed, "Silk", new VoiceLine("List: Posted at 1,000.", "2 sellers"), enableLedger: false);
    session.AddYield("Iron Ore", 2, false, 300, enableLedger: false);
    session.IncrementAdjusted(enableLedger: false);
    session.IncrementHeld(enableLedger: false);
    session.AddListingValue(5_000L, enableLedger: false);
    session.AddVendorSale(400L, enableLedger: false);
    session.AddRoundNote(RoundStage.BellRun, "fleet full", enableLedger: false);
    session.CompleteRun(run, itemsProcessed: 3, enableLedger: false);
    session.CancelRun(run, enableLedger: false);

    Assert.Empty(run.Entries);
    Assert.Equal("", run.CurrentRetainer);
    Assert.Equal(0, run.ItemsAdjusted);
    Assert.Equal(0, run.ItemsHeld);
    Assert.Equal(0L, run.TotalListingGil);
    Assert.Equal(0, run.VendorSoldCount);
    Assert.Equal(0L, run.VendorSoldGil);
    Assert.Equal(0L, run.MaterialsValueGil);
    Assert.Empty(session.GetVisibleEntries());
    Assert.Equal(0, session.LogEntryCount);
    Assert.Equal(0, bankCalls);

    // Also verify existing carried book is NOT cleared or mutated when EnableLedger is false.
    session.AddRoundNote(RoundStage.Pinch, "prior chapter line", enableLedger: true);
    var priorBankCalls = bankCalls;
    var disabledFollowup = session.StartRun(RunMode.Hawk, enableLedger: false);
    session.AddEntry(ItemOutcome.Listed, "Ignored", "List: Posted at 1,000.", enableLedger: false);
    session.CompleteRun(disabledFollowup, itemsProcessed: 1, enableLedger: false);

    Assert.Empty(disabledFollowup.Entries);
    Assert.Single(session.GetVisibleEntries());
    Assert.Equal(priorBankCalls, bankCalls);
  }

  [Fact]
  public void CachedDerivations_ReturnSameInstancesOnUnchangedFrames_AndInvalidateOnMutationsAndFilterChanges()
  {
    var clock = NewClock();
    var session = new RunLogSession(clock);

    var run = session.StartRun(RunMode.Pinch);
    session.SetCurrentRetainer("RetainerA");
    session.AddEntry(ItemOutcome.Listed, "Metallic Orange Dye", "Reprice: From 12,000 to 11,500.");
    session.IncrementAdjusted();

    var entries1 = session.GetVisibleEntries();
    var entries2 = session.GetVisibleEntries();
    Assert.Same(entries1, entries2);
    Assert.Equal(1, session.LogEntryCount);

    var sections1 = session.GetVisibleSections("", 0);
    var sections2 = session.GetVisibleSections("   ", 0);
    Assert.Same(sections1, sections2);
    Assert.Single(sections1);
    Assert.DoesNotContain(sections1[0].Entries, e => e is RunEntry { EventType: RunEvent.Start });
    Assert.Equal(1, sections1[0].HeaderCount);
    Assert.Equal("Listings (1)###stage_0", sections1[0].HeaderLabel);

    var counts1 = session.GetSummaryCounts();
    var counts2 = session.GetSummaryCounts();
    Assert.Equal(counts1, counts2);
    Assert.Equal(1, counts1.Repriced);

    var summary1 = session.GetRoundSummary();
    var summary2 = session.GetRoundSummary();
    Assert.Same(summary1, summary2);

    // Filter change invalidates section cache and trims query so equal trimmed queries hit cache.
    var filtered1 = session.GetVisibleSections("dye", 1);
    var filtered2 = session.GetVisibleSections("  dye ", 1);
    Assert.NotSame(sections1, filtered1);
    Assert.Same(filtered1, filtered2);
    Assert.Single(filtered1);
    Assert.Equal(1, filtered1[0].HeaderCount);

    // Mutating RunLogRun directly (as orchestrators do through RunData) invalidates all caches.
    run.AddLogEntry(ItemOutcome.Skipped, "Old Hat", "Skip: Left at 80.");
    var entries3 = session.GetVisibleEntries();
    var sections3 = session.GetVisibleSections("", 0);
    var summary3 = session.GetRoundSummary();
    Assert.NotSame(entries1, entries3);
    Assert.NotSame(sections1, sections3);
    Assert.NotSame(summary1, summary3);
    Assert.Equal(2, session.LogEntryCount);

    // Clear resets visible state and invalidates caches.
    session.CompleteRun(run, itemsProcessed: 2);
    session.Clear();
    Assert.Empty(session.GetVisibleEntries());
    Assert.Empty(session.GetVisibleSections("", 0));
    Assert.Equal(new RunLogCounts(0, 0, 0, 0, 0, 0), session.GetSummaryCounts());
  }

  [Fact]
  public void FilterTranscript_FiltersItemsPreservesHeadersAndHandlesYieldAndRunEntries()
  {
    var items = new List<ILogItem>
    {
      new RetainerHeader("RetainerA") { WrittenAt = BaseTime },
      new LogEntry(ItemOutcome.Listed, "RetainerA", "Metallic Orange Dye", "List: Posted at 12,000.") { WrittenAt = BaseTime },
      new LogEntry(ItemOutcome.Skipped, "RetainerA", "Old Hat", "Skip: Left at 80.") { WrittenAt = BaseTime },
      new RetainerHeader("RetainerB") { WrittenAt = BaseTime },
      new LogEntry(ItemOutcome.NoData, "RetainerB", "Rare Ore", "Skip: Nothing posted.") { WrittenAt = BaseTime },
      new YieldEntry("Iron Ore", 2, false, 300) { WrittenAt = BaseTime },
      new RunEntry(RunEvent.End, "Listings Complete - 9:15 PM") { WrittenAt = BaseTime },
    };

    // Unfiltered returns exact same list instance.
    Assert.Same(items, RunLogSession.FilterTranscript(items, "", 0));

    // Outcome filter 1 (Changes) keeps RetainerA header + Listed entry, omits RetainerB + Yield + RunEntry.
    var changes = RunLogSession.FilterTranscript(items, "", 1);
    Assert.Equal(2, changes.Count);
    Assert.IsType<RetainerHeader>(changes[0]);
    Assert.Equal("Metallic Orange Dye", Assert.IsType<LogEntry>(changes[1]).ItemName);

    // Search query under All matches YieldEntry with its preceding RetainerHeader.
    var ore = RunLogSession.FilterTranscript(items, "ore", 0);
    Assert.Equal(3, ore.Count);
    Assert.Equal("RetainerB", Assert.IsType<RetainerHeader>(ore[0]).RetainerName);
    Assert.Equal("Rare Ore", Assert.IsType<LogEntry>(ore[1]).ItemName);
    Assert.Equal("Iron Ore", Assert.IsType<YieldEntry>(ore[2]).YieldName);
  }

  [Fact]
  public void BuildCopyText_DelegatesToRunLogTextBuild()
  {
    var clock = NewClock();
    var session = new RunLogSession(clock);
    var run = session.StartRun(RunMode.Desynth);
    session.SetCurrentRetainer("Desynth");
    session.AddEntry(ItemOutcome.Desynthed, "Iron Ring", "desynthed");
    session.CompleteRun(run, itemsProcessed: 1);

    var rail = new List<RailRow> { new(RoundStage.Desynth, RailState.Done, 1, null) };
    var expected = RunLogText.Build(rail, null, session.GetVisibleEntries(), rulingsOwed: 2);
    var actual = session.BuildCopyText(rail, null, rulingsOwed: 2);

    Assert.Equal(expected, actual);
  }

  [Fact]
  public void IdempotentCompletionAndUnreleasedHoldReset_BehaveCleanly()
  {
    var clock = NewClock();
    var bankCalls = 0;
    var session = new RunLogSession(clock, (_, _) => bankCalls++);

    session.HoldForRound(10);
    var run1 = session.StartRun(RunMode.Pinch);
    session.SetCurrentRetainer("RetainerA");
    session.AddEntry(ItemOutcome.Listed, "Dye A", "Reprice: From 500 to 400.");
    session.CompleteRun(run1, itemsProcessed: 1);
    session.CompleteRun(run1, itemsProcessed: 1);
    session.CancelRun(run1);

    // Chapter banked exactly once despite repeat calls.
    Assert.Equal(1, bankCalls);

    // New HoldForRound resets any unreleased book cleanly.
    session.HoldForRound(11);
    Assert.True(session.IsHolding);
    Assert.Empty(session.GetVisibleEntries());
  }

  [Fact]
  public void LiveCounterInvalidationAndFilteredSummaryOnlySection_UpdateCachesProperly()
  {
    var clock = NewClock();
    var session = new RunLogSession(clock);

    // Live Hawk run: ItemsAdjusted updates live Listed count in GetSummaryCounts.
    var hawk = session.StartRun(RunMode.Hawk);
    var beforeCounts = session.GetSummaryCounts();
    Assert.Equal(0, beforeCounts.Listed);

    session.IncrementAdjusted();
    var afterInc = session.GetSummaryCounts();
    Assert.Equal(1, afterInc.Listed);

    session.CompleteRun(hawk, itemsProcessed: 1);
    var completedCounts = session.GetSummaryCounts();
    Assert.Equal(1, completedCounts.Listed);

    // Filtered section with only RunEntry summaries falls back to YieldEntry/RunEntry count in HeaderCount.
    var summarySections = session.GetVisibleSections("listed", 0);
    Assert.Single(summarySections);
    Assert.Equal(1, summarySections[0].HeaderCount);

    var allEndAndSummary = session.GetVisibleSections("e", 0);
    Assert.Single(allEndAndSummary);
    Assert.Equal(3, allEndAndSummary[0].HeaderCount);
  }

  [Fact]
  public void CompleteRun_WhenEnableLedgerFlipsFalseMidRun_DoesNotAdoptOrRetainStaleLastRun()
  {
    var clock = NewClock();
    var bankCalls = 0;
    var session = new RunLogSession(clock, (_, _) => bankCalls++);

    session.HoldForRound(runId: 55);
    var midToggled = session.StartRun(RunMode.Pinch, enableLedger: true);
    session.SetCurrentRetainer("RetainerA");
    session.AddEntry(ItemOutcome.Listed, "Dye A", "Reprice: From 500 to 400.", enableLedger: true);

    // Toggle ledger off before completion: chapter must neither bank nor linger as _lastRun for future adoption.
    session.CompleteRun(midToggled, itemsProcessed: 1, enableLedger: false);
    Assert.Equal(0, bankCalls);
    Assert.Null(session.CurrentRun);
    Assert.Empty(session.GetVisibleEntries());

    // Starting a new run later must NOT retroactively adopt the disabled run.
    var followup = session.StartRun(RunMode.Hawk, enableLedger: true);
    session.CompleteRun(followup, itemsProcessed: 0, enableLedger: true);
    Assert.Equal(1, bankCalls);
    Assert.DoesNotContain(session.GetVisibleEntries(), e => e is LogEntry { ItemName: "Dye A" });
  }

  [Fact]
  public void CancelRun_WithZeroBodyEntries_DoesNotAdoptBankOrRenderGhostZeroSection()
  {
    var clock = NewClock();
    var bankCalls = 0;
    var session = new RunLogSession(clock, (_, _) => bankCalls++);

    session.HoldForRound(runId: 77);
    var first = session.StartRun(RunMode.Gc);
    session.SetCurrentRetainer("Grand Company");
    session.AddEntry(ItemOutcome.TurnedIn, "Mistwake Earring", "turned in for 2,000 seals");
    session.CancelRun(first);
    Assert.Equal(1, bankCalls);

    // Immediate zero-entry cancel must neither bank nor linger as a 0-entry section.
    var bounced = session.StartRun(RunMode.Gc);
    session.CancelRun(bounced);
    Assert.Equal(1, bankCalls);

    var resumed = session.StartRun(RunMode.Gc);
    session.SetCurrentRetainer("Grand Company");
    session.AddEntry(ItemOutcome.TurnedIn, "Martial Crook", "turned in for 690 seals");
    session.CompleteRun(resumed, itemsProcessed: 1);
    Assert.Equal(2, bankCalls);

    var sections = session.GetVisibleSections("", 0);
    Assert.Equal(2, sections.Count);
    Assert.All(sections, s => Assert.True(s.HeaderCount > 0));
  }

  [Fact]
  public void GetVisibleSections_SkipsRehydratedStartOnlyGhostChapters()
  {
    var clock = NewClock();
    var session = new RunLogSession(clock);
    session.RehydrateForRound(88, [
      new RoundLogLine(1, 100, "TurnIn", RoundLogKind.Run, "Start", "", "GC Turn-in Started - 6:48 PM"),
      new RoundLogLine(2, 101, "TurnIn", RoundLogKind.Entry, "TurnedIn", "Item A", "turned in for 2,000 seals"),
      new RoundLogLine(3, 102, "TurnIn", RoundLogKind.Run, "Start", "", "GC Turn-in Started - 6:48 PM"),
      new RoundLogLine(4, 200, "TurnIn", RoundLogKind.Run, "Start", "", "GC Turn-in Started - 6:53 PM"),
      new RoundLogLine(5, 201, "TurnIn", RoundLogKind.Entry, "TurnedIn", "Item B", "turned in for 690 seals"),
    ]);

    var sections = session.GetVisibleSections("", 0);
    Assert.Equal(2, sections.Count);
    Assert.Equal(1, sections[0].HeaderCount);
    Assert.Equal(1, sections[1].HeaderCount);
  }

  [Fact]
  public void RunLogStatus_ShowsPausedForActiveRoundWalletHaltAndKeepsRealCancelHonest()
  {
    var paused = RunLogStatus.Resolve(new RunLogStatusInputs(
      RoundLive: true,
      RoundHalted: true,
      IsWalletHalt: true,
      HasRun: true,
      RunComplete: true,
      RunState: RunState.Cancelled,
      RunRunning: false,
      NeedsReviewBadge: false,
      HasVisibleEntries: true));
    Assert.Equal((RunLogStatusKind.Paused, "Paused"), paused);

    var realCancel = RunLogStatus.Resolve(new RunLogStatusInputs(
      RoundLive: true,
      RoundHalted: true,
      IsWalletHalt: false,
      HasRun: true,
      RunComplete: true,
      RunState: RunState.Cancelled,
      RunRunning: false,
      NeedsReviewBadge: false,
      HasVisibleEntries: true));
    Assert.Equal((RunLogStatusKind.Cancelled, "Cancelled"), realCancel);

    var stalled = RunLogStatus.Resolve(new RunLogStatusInputs(
      RoundLive: true,
      RoundHalted: true,
      IsWalletHalt: false,
      HasRun: true,
      RunComplete: true,
      RunState: RunState.Stalled,
      RunRunning: false,
      NeedsReviewBadge: false,
      HasVisibleEntries: true));
    Assert.Equal((RunLogStatusKind.Stalled, "Stalled"), stalled);
  }
}
