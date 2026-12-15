using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE CHOICE POINT (round capsule 6b): every player choice is made through one point,
/// which tells its listener - the recorder's seam - before it applies the choice. Pinned
/// here: every kind of <see cref="PlayerChoice"/> reaches the applier, the listener hears
/// each one first and in order, a listener that throws is logged and never blocks the press
/// (round capsule 7, part 3), the point fails loud on a missing applier, log or choice, and
/// the real applier's source holds an arm for every kind.
/// The order rule's choice rule (<see cref="OrderRuleTests.ChoiceRule"/>) pins the other
/// half: that no press goes around the point.
/// </summary>
public class ChoicePointTests
{
  /// <summary>
  /// One of every kind, in a fixed order. A kind added to <see cref="PlayerChoice"/>
  /// without a sample here fails <see cref="TheSampleSet_HoldsEveryKindOfChoice"/>,
  /// so a new kind cannot ship untested.
  /// </summary>
  internal static IReadOnlyList<PlayerChoice> OneOfEach() =>
  [
    new PlayerChoice.StartRound(RoundMode.RepriceListings),
    new PlayerChoice.FireStage(RoundStage.BellRun),
    new PlayerChoice.CommitHinge(),
    new PlayerChoice.PauseRound(),
    new PlayerChoice.ResumeRound(),
    new PlayerChoice.ReLook(),
    new PlayerChoice.EndRound(),
    new PlayerChoice.DismissReport(),
    new PlayerChoice.Travel(CloseTheBell: true),
    new PlayerChoice.RuleRow(BoardKeys.Bag("Inventory1", 3, 5057, false), RoutingExit.Desynth),
    new PlayerChoice.Hold(BoardKeys.Listed(5059, false, "a retainer")),
    new PlayerChoice.StageVerb(new PricingItem { ItemId = 5060 }, StandingAction.Pull, StandingCall.PullToVendor),
    new PlayerChoice.UnstageVerb(new PricingItem { ItemId = 5061 }),
    new PlayerChoice.DismissStanding(BoardKeys.Listed(5062, true, "a retainer")),
    new PlayerChoice.SetItemRule(5064, IsHq: false, Ban: true),
    new PlayerChoice.CancelPinch(),
    new PlayerChoice.RunMelt([new DesynthItem { ItemId = 5063 }], allEligibleSelected: false),
  ];

  /// <summary>Every concrete <see cref="PlayerChoice"/> kind in the build, by reflection.</summary>
  internal static List<Type> Kinds()
    => typeof(PlayerChoice).Assembly.GetTypes()
      .Where(t => t.IsSubclassOf(typeof(PlayerChoice)))
      .ToList();

  [Fact]
  public void TheSampleSet_HoldsEveryKindOfChoice()
  {
    // Every concrete PlayerChoice anywhere in the build, not only the nested ones: the
    // private constructor already closes the set, and this says so out loud.
    var kinds = Kinds();
    var nested = typeof(PlayerChoice).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
      .Where(t => t.IsSubclassOf(typeof(PlayerChoice)))
      .ToHashSet();

    Assert.NotEmpty(kinds);
    Assert.All(kinds, kind => Assert.True(kind.IsSealed && nested.Contains(kind),
      $"{kind.Name} is a PlayerChoice that is not a sealed record nested in PlayerChoice."));

    var sampled = OneOfEach().Select(c => c.GetType()).ToList();
    Assert.Equal(sampled.Count, sampled.Distinct().Count());
    var missing = kinds.Except(sampled).Select(k => k.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
    Assert.True(missing.Count == 0,
      "PlayerChoice kinds with no sample in ChoicePointTests.OneOfEach (add one, and an arm in the applier): "
      + string.Join(", ", missing));
  }

  /// <summary>
  /// The real applier (<c>Windows/AccountantWindow.Choices.cs</c>) is not test-linked - it
  /// is the window's, Dalamud and all - so this reads its source, the way the order rules
  /// do: every sealed kind found by reflection must have a <c>case PlayerChoice.&lt;Name&gt;</c>
  /// arm there (whole-line comments skipped). It proves an arm exists for every kind, not what
  /// the arm does; a kind with none would reach the applier's loud default at its first press.
  /// </summary>
  [Fact]
  public void EveryKind_HasAnArmInTheRealApplier()
  {
    var applier = Path.Combine(OrderRuleTests.PluginSourceDir(), "Windows", "AccountantWindow.Choices.cs");
    var code = string.Join("\n", File.ReadAllLines(applier)
      .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    var kinds = Kinds().Where(k => k.IsSealed).ToList();
    Assert.NotEmpty(kinds);
    var missing = kinds
      .Where(k => !Regex.IsMatch(code, $@"\bcase\s+PlayerChoice\s*\.\s*{Regex.Escape(k.Name)}\b"))
      .Select(k => k.Name)
      .OrderBy(n => n, StringComparer.Ordinal)
      .ToList();
    Assert.True(missing.Count == 0,
      "PlayerChoice kinds with no case PlayerChoice.<Name> arm in Windows/AccountantWindow.Choices.cs's ApplyChoice "
      + "(add one, running the press's body): " + string.Join(", ", missing));
  }

  [Fact]
  public void EveryKind_ReachesTheApplier_AfterTheListenerHearsIt_InOrder()
  {
    var log = new List<string>();
    var heard = new List<PlayerChoice>();
    var applied = new List<PlayerChoice>();
    var point = new ChoicePoint(choice =>
    {
      // The listener has already heard THIS choice when the apply runs.
      Assert.Same(choice, heard[^1]);
      applied.Add(choice);
      log.Add($"apply {choice.GetType().Name}");
    }, Unlogged);
    point.Made += choice =>
    {
      heard.Add(choice);
      log.Add($"heard {choice.GetType().Name}");
    };

    var choices = OneOfEach();
    foreach (var choice in choices)
      point.Make(choice);

    var expected = choices.SelectMany(c => new[] { $"heard {c.GetType().Name}", $"apply {c.GetType().Name}" });
    Assert.Equal(expected, log);
    Assert.Equal(choices.Count, applied.Count);
    for (var i = 0; i < choices.Count; i++)
    {
      Assert.Same(choices[i], heard[i]);
      Assert.Same(choices[i], applied[i]);
    }
  }

  [Fact]
  public void WithNoListener_TheChoiceIsStillApplied()
  {
    var applied = new List<PlayerChoice>();
    var point = new ChoicePoint(applied.Add, Unlogged);
    var choice = new PlayerChoice.ReLook();

    point.Make(choice);

    Assert.Same(choice, Assert.Single(applied));
  }

  [Fact]
  public void APointWithNoApplier_FailsLoud()
  {
    var ex = Assert.Throws<ArgumentNullException>(() => new ChoicePoint(null!, Unlogged));
    Assert.Equal("apply", ex.ParamName);
  }

  [Fact]
  public void APointWithNoLog_FailsLoud()
  {
    var ex = Assert.Throws<ArgumentNullException>(() => new ChoicePoint(_ => { }, null!));
    Assert.Equal("logError", ex.ParamName);
  }

  [Fact]
  public void ANullChoice_FailsLoud_AndNeitherSideHearsIt()
  {
    var heard = 0;
    var applied = 0;
    var point = new ChoicePoint(_ => applied++, Unlogged);
    point.Made += _ => heard++;

    Assert.Throws<ArgumentNullException>(() => point.Make(null!));
    Assert.Equal(0, heard);
    Assert.Equal(0, applied);
  }

  [Fact]
  public void AListenerThatThrows_IsLoggedAtTheLog_AndTheChoiceIsStillApplied()
  {
    var applied = new List<PlayerChoice>();
    var logged = new List<(Exception Error, string Message)>();
    var heardAfter = 0;
    var point = new ChoicePoint(applied.Add, (ex, message) => logged.Add((ex, message)));
    var fault = new InvalidOperationException("the recorder failed");
    point.Made += _ => throw fault;
    point.Made += _ => heardAfter++;
    var choice = new PlayerChoice.PauseRound();

    point.Make(choice);

    // A recorder fault never blocks a press (ruled): the choice applies, the listener after
    // the throwing one still hears it, and the fault is said once, at the log.
    Assert.Same(choice, Assert.Single(applied));
    Assert.Equal(1, heardAfter);
    var (error, message) = Assert.Single(logged);
    Assert.Same(fault, error);
    Assert.Equal("[Choice] A choice listener threw on PauseRound - the choice is applied anyway: the recorder failed", message);
  }

  [Fact]
  public void AnApplyThatThrows_Propagates_AfterTheListenerHeardTheChoice()
  {
    var heard = 0;
    var point = new ChoicePoint(_ => throw new InvalidOperationException("the press body failed"), Unlogged);
    point.Made += _ => heard++;

    var ex = Assert.Throws<InvalidOperationException>(() => point.Make(new PlayerChoice.ReLook()));
    Assert.Equal("the press body failed", ex.Message);
    Assert.Equal(1, heard);
  }

  /// <summary>A log that no test here reads.</summary>
  private static void Unlogged(Exception error, string message) { }
}
