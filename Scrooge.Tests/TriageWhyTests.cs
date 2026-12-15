using System;
using System.Linq;
using Scrooge.Replaying;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Diagnostic summary formatting for Principle B Review rows (<see cref="TriageWhy"/>).
/// </summary>
public sealed class TriageWhyTests
{
  private const string Cabinet = "bag:Inventory2:5:48112:False";

  private static TriageWhy.Row Bag(
    ReviewSection? section = ReviewSection.Gc,
    NeedsEyeKind eye = NeedsEyeKind.None,
    RoutingExit? currentExit = RoutingExit.Gc,
    MeltGrade meltGrade = MeltGrade.Prior,
    bool overrode = false,
    string name = "Hingan Wall Cabinet ilvl 1",
    string key = Cabinet,
    string past = "")
    => new(
      Key: key,
      Name: name,
      IsStanding: false,
      Section: section,
      NeedsEyeKind: eye,
      CurrentExit: currentExit,
      Verdict: new RoutingVerdict(RoutingExit.Gc, ""),
      Scores: [null, 1893, 2269, 12],
      MeltGrade: meltGrade,
      PlayerOverrode: overrode,
      PastRulingNote: past);

  [Fact]
  public void AutoRoutedRow_FormatsPrePickAndScores()
  {
    var line = TriageWhy.Line(Bag());
    Assert.Equal(
      "gc          Hingan Wall Cabinet ilvl 1 [" + Cabinet + "]: pre-pick GC, exit GC, scores List - Desynth ~1,893 GC 2,269 Vendor 12, override no",
      line);
  }

  [Fact]
  public void NeedsEyeRow_IncludesEyeReason()
  {
    var line = TriageWhy.Line(Bag(ReviewSection.NeedsEye, NeedsEyeKind.CloseCall));
    Assert.StartsWith("needs eye   Hingan Wall Cabinet ilvl 1 [" + Cabinet + "]: pre-pick GC, exit GC, eye CloseCall,", line);
  }

  [Fact]
  public void SkillupGrade_RendersSkillUpLabel()
  {
    var line = TriageWhy.Line(Bag(ReviewSection.Desynth, currentExit: RoutingExit.Desynth, meltGrade: MeltGrade.Skillup));
    Assert.Contains("Desynth Skill-up", line);
    Assert.DoesNotContain("1,893", line);
  }

  [Fact]
  public void PastRulingNote_AppearsInDiagnostics()
  {
    var line = TriageWhy.Line(Bag(past: "You chose Desynth on Aug 12"));
    Assert.EndsWith(", past (You chose Desynth on Aug 12)", line);
  }

  [Fact]
  public void Say_CountsEachOutcomeAndSortsBySectionThenName()
  {
    var lines = TriageWhy.Say([
      Bag(section: null, currentExit: RoutingExit.Hold, name: "Zinc Ore", key: "a"),
      Bag(section: ReviewSection.Vendor, currentExit: RoutingExit.Vendor, name: "Bronze Sword", key: "b"),
      Bag(section: ReviewSection.NeedsEye, eye: NeedsEyeKind.CloseCall, name: "Yew Log", key: "c"),
      Bag(section: ReviewSection.NeedsEye, eye: NeedsEyeKind.BlockedStanding, name: "Ash Log", key: "d"),
      Bag(section: ReviewSection.List, currentExit: RoutingExit.List, name: "Amber", key: "e"),
    ]);

    Assert.Equal("2 needs eye, 1 list, 0 desynth, 0 gc, 1 vendor, 1 silent", lines[0]);
    Assert.Equal(
      ["Ash Log", "Yew Log", "Amber", "Bronze Sword", "Zinc Ore"],
      lines.Skip(1).Select(l => l[12..l.IndexOf(" [", StringComparison.Ordinal)]).ToList());
  }
}
