using Scrooge.Replaying;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The stepped replay's comparison (round capsule 8c): the Round's text against the replay's,
/// line by line. The longest common run of lines is the agreement; every other line is named by
/// the side that holds it and its line number there, in reading order.
/// </summary>
public sealed class LineDiffTests
{
  [Fact]
  public void EqualTexts_HaveNoDifferences()
  {
    var text = LineDiff.Lines("[Pinch]\r\n  Darksteel Ore at 120\r\n");
    Assert.Empty(LineDiff.Differences(text, text));
  }

  [Fact]
  public void ALineOnlyOneSideHolds_IsNamedBySideAndItsOwnLineNumber_InReadingOrder()
  {
    var recorded = LineDiff.Lines("[Pinch]\nDarksteel Ore at 120\n[Desynth]\nDesynthed: Mitts\nPinch Complete");
    var replayed = LineDiff.Lines("[Pinch]\nDarksteel Ore at 120\n[Desynth]\nPinch Complete\n2 vendor-sold");

    Assert.Equal(
    [
      "- 4: Desynthed: Mitts",
      "+ 5: 2 vendor-sold",
    ], LineDiff.Differences(recorded, replayed));
  }

  [Fact]
  public void AChangedLine_IsTheRoundsLineThenTheReplays()
  {
    var recorded = LineDiff.Lines("a\nheld at 120\nc");
    var replayed = LineDiff.Lines("a\nheld at 119\nc");

    Assert.Equal(["- 2: held at 120", "+ 2: held at 119"], LineDiff.Differences(recorded, replayed));
  }

  [Fact]
  public void Lines_ReadsEitherLineEnd_AndDropsOnlyTheFinalEmptyLine()
  {
    Assert.Equal(["a", "", "b"], LineDiff.Lines("a\r\n\nb\n"));
    Assert.Equal(["a"], LineDiff.Lines("a"));
    Assert.Empty(LineDiff.Lines(""));
  }
}
