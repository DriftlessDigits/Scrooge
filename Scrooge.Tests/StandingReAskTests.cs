using System.Collections.Generic;
using System.Linq;
using Scrooge;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Pins the Re-Ask policy: a staged standing verb survives while the lane's discrete
/// <see cref="StandingCall"/> holds, and withdraws with a plain note when a fresh pinch changes it.
/// </summary>
public class StandingReAskTests
{
  private static (Dictionary<string, StandingAction> Carried, Dictionary<string, string> ReAsked)
    Represent(
      IEnumerable<(string Lane, StandingVerbFixture Staged)> staged,
      IReadOnlyDictionary<string, StandingCall> callsNow)
  {
    var (carriedRows, withdrawn) = StandingReAsk.Represent(
      staged.Select(s => new StandingReAsk.Staged<string, string>(
        s.Lane, s.Lane, new StagedVerb(s.Staged.Action, s.Staged.Against), s.Staged.IsContest)),
      callsNow);

    return (carriedRows.ToDictionary(r => r.Lane, r => r.Verb.Action),
      withdrawn.ToDictionary(w => w.Lane, w => w.Note));
  }

  internal readonly record struct StandingVerbFixture(
    StandingAction Action, StandingCall Against, bool IsContest = false);

  [Fact]
  public void SameCall_TheVerbCarries()
  {
    var verb = new StagedVerb(StandingAction.Reprice, StandingCall.Reprice);

    Assert.True(StandingReAsk.Survives(verb, StandingCall.Reprice));
    Assert.Equal("", StandingReAsk.Note(verb, StandingCall.Reprice));
  }

  [Fact]
  public void ChangedCall_TheVerbIsWithdrawn()
  {
    var verb = new StagedVerb(StandingAction.Vendor, StandingCall.PullToVendor);

    Assert.False(StandingReAsk.Survives(verb, StandingCall.Reprice));
  }

  [Fact]
  public void APriceWiggleInsideTheSameCall_Carries()
  {
    var verb = new StagedVerb(StandingAction.Reprice, StandingCall.Reprice);

    Assert.True(StandingReAsk.Survives(verb, StandingCalls.ForResult(PricingResult.CapBlocked)));
  }

  [Fact]
  public void TheNoteSaysWhatHeSaid_AndWhatMovedUnderIt()
  {
    var note = StandingReAsk.Note(
      new StagedVerb(StandingAction.Vendor, StandingCall.PullToVendor), StandingCall.Reprice);

    Assert.Contains("Pull & Vendor", note);
    Assert.Contains("Reprice", note);
    Assert.Contains("asking again", note);
  }

  [Fact]
  public void ASurvivingVerbHasNoNote()
  {
    Assert.Equal("", StandingReAsk.Note(
      new StagedVerb(StandingAction.Pull, StandingCall.PullToVendor), StandingCall.PullToVendor));
  }

  [Fact]
  public void ReadPresent_CarriesTheUnchanged_AndReAsksTheMoved()
  {
    var staged = new[]
    {
      ("steady", new StandingVerbFixture(StandingAction.Reprice, StandingCall.Reprice)),
      ("moved", new StandingVerbFixture(StandingAction.Vendor, StandingCall.PullToVendor)),
    };
    var callsNow = new Dictionary<string, StandingCall>
    {
      ["steady"] = StandingCall.Reprice,
      ["moved"] = StandingCall.Reprice,
    };

    var (carried, reAsked) = Represent(staged, callsNow);

    Assert.Equal(new[] { "steady" }, carried.Keys);
    Assert.Equal(StandingAction.Reprice, carried["steady"]);
    Assert.Equal(new[] { "moved" }, reAsked.Keys);
    Assert.NotEmpty(reAsked["moved"]);
  }

  [Fact]
  public void ALaneThatIsNoLongerListed_SimplyDropsOut()
  {
    var staged = new[]
    {
      ("gone", new StandingVerbFixture(StandingAction.Reprice, StandingCall.Reprice)),
    };

    var (carried, reAsked) = Represent(staged, new Dictionary<string, StandingCall>());

    Assert.Empty(carried);
    Assert.Empty(reAsked);
  }

  [Fact]
  public void APinchReports_EvenWithZeroStandingRows()
  {
    Assert.True(StandingReAsk.Reports(isPinchRun: true, standingCount: 0));
    Assert.True(StandingReAsk.Reports(isPinchRun: true, standingCount: 7));
  }

  [Fact]
  public void EveryOtherRunReportsOnlyWhatItRaised()
  {
    Assert.False(StandingReAsk.Reports(isPinchRun: false, standingCount: 0));
    Assert.True(StandingReAsk.Reports(isPinchRun: false, standingCount: 3));
  }

  [Fact]
  public void AZeroRowPinch_DropsTheGhostsAndKeepsTheContests()
  {
    var staged = new[]
    {
      ("ghost", new StandingVerbFixture(StandingAction.Vendor, StandingCall.PullToVendor)),
      ("mine", new StandingVerbFixture(StandingAction.Reprice, StandingCall.Reprice, IsContest: true)),
    };

    var (carried, reAsked) = Represent(staged, new Dictionary<string, StandingCall>());

    Assert.Equal(new[] { "mine" }, carried.Keys);
    Assert.Empty(reAsked);
  }

  [Fact]
  public void OneLaneWithBothAPinchRowAndAContest_CarriesTheContestOnly()
  {
    var entries = new[]
    {
      new StandingReAsk.Staged<string, string>(
        "pinch-row", "lane", new StagedVerb(StandingAction.Vendor, StandingCall.PullToVendor), false),
      new StandingReAsk.Staged<string, string>(
        "contest-row", "lane", new StagedVerb(StandingAction.Reprice, StandingCall.Reprice), true),
    };
    var callsNow = new Dictionary<string, StandingCall> { ["lane"] = StandingCall.Reprice };

    var (carried, withdrawn) = StandingReAsk.Represent(entries, callsNow);

    Assert.Single(carried);
    Assert.Equal("contest-row", carried[0].Row);
    Assert.Equal(StandingAction.Reprice, carried[0].Verb.Action);
    Assert.Empty(withdrawn);
  }

  [Fact]
  public void AWithdrawnContest_DoesNotFallBackToTheVerbUnderneathIt()
  {
    var entries = new[]
    {
      new StandingReAsk.Staged<string, string>(
        "pinch-row", "lane", new StagedVerb(StandingAction.Vendor, StandingCall.PullToVendor), false),
      new StandingReAsk.Staged<string, string>(
        "contest-row", "lane", new StagedVerb(StandingAction.Reprice, StandingCall.Reprice), true),
    };
    var callsNow = new Dictionary<string, StandingCall> { ["lane"] = StandingCall.PullToVendor };

    var (carried, withdrawn) = StandingReAsk.Represent(entries, callsNow);

    Assert.Empty(carried);
    Assert.Single(withdrawn);
    Assert.Equal("lane", withdrawn[0].Lane);
  }
}
