using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Pins the plain button verbs shared by Review detail buttons, Re-ask notes, and ChoiceWords.
/// </summary>
public class StagedVerbLabelTests
{
  [Fact]
  public void Reprice_IsSpelledOut_NotAbbreviated()
    => Assert.Equal("Reprice", StandingReAsk.Verb(StandingAction.Reprice));

  [Theory]
  [InlineData(StandingAction.Vendor, "Pull & Vendor")]
  [InlineData(StandingAction.Pull, "Pull to Bags")]
  [InlineData(StandingAction.Reprice, "Reprice")]
  [InlineData(StandingAction.Melt, "Pull & Desynth")]
  [InlineData(StandingAction.Gc, "Pull & GC")]
  [InlineData(StandingAction.None, "Keep Listed")]
  public void EveryStagedVerbHasItsPlainButtonWord(StandingAction action, string expected)
    => Assert.Equal(expected, StandingReAsk.Verb(action));

  [Fact]
  public void NoVerbUsesLegacyMeltOrTruncation()
  {
    foreach (var action in new[]
    {
      StandingAction.Vendor, StandingAction.Pull, StandingAction.Reprice,
      StandingAction.Melt, StandingAction.Gc, StandingAction.None,
    })
    {
      var verb = StandingReAsk.Verb(action);
      Assert.DoesNotContain("Reprc", verb);
      Assert.DoesNotContain("Melt", verb);
    }
  }
}
