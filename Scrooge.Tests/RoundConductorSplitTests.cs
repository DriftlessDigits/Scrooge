using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Scrooge.Tests;

public class RoundConductorSplitTests
{
  private static string RoundsDir()
    => Path.Combine(OrderRuleTests.PluginSourceDir(), "Rounds");

  [Fact]
  public void RoundConductor_SplitsPersistenceIntoPartial_WhileKeepingCoordinationAndChoiceLinesInCore()
  {
    var corePath = Path.Combine(RoundsDir(), "RoundConductor.cs");
    var persistencePath = Path.Combine(RoundsDir(), "RoundConductor.Persistence.cs");

    Assert.True(File.Exists(corePath), "Expected Scrooge/Rounds/RoundConductor.cs to exist.");
    Assert.True(File.Exists(persistencePath), "Expected Scrooge/Rounds/RoundConductor.Persistence.cs to exist.");

    var core = File.ReadAllText(corePath);
    var persistence = File.ReadAllText(persistencePath);

    Assert.Contains("internal sealed partial class RoundConductor : IRoundHost", core);
    Assert.Contains("internal sealed partial class RoundConductor", persistence);

    string[] movedDeclarations =
    [
      @"private\s+bool\s+_roundRestored\b",
      @"internal\s+bool\s+RetiredStaleRound\b",
      @"private\s+DateTimeOffset\?\s+_lookDoneAt\b",
      @"internal\s+DateTimeOffset\?\s+LookDoneAt\b",
      @"private\s+int\s+_cachedDecisionsThisRun\b",
      @"internal\s+int\s+CachedDecisionsThisRun\b",
      @"private\s+bool\s+_lookDoneStamped\b",
      @"internal\s+void\s+PersistRound\s*\(",
      @"internal\s+void\s+EnsureRoundRestored\s*\(",
      @"private\s+static\s+void\s+FoldLegacyRoundConfig\s*\(",
      @"private\s+void\s+RestoreRound\s*\(",
      @"private\s+void\s+RehydrateTranscript\s*\(",
      @"private\s+static\s+void\s+RestoreEndedBook\s*\(",
      @"private\s+static\s+bool\s+LookAlreadyStamped\s*\(",
      @"private\s+void\s+RefreshResumeFacts\s*\(",
      @"private\s+void\s+StampLookDone\s*\(",
      @"private\s+void\s+ClearLookDone\s*\(",
      @"private\s+void\s+BankLastRoundTally\s*\(",
      @"private\s+static\s+long\s+BeginBankedRun\s*\(",
      @"private\s+static\s+void\s+EndBankedRun\s*\(",
    ];

    foreach (var pattern in movedDeclarations)
    {
      Assert.Matches(pattern, persistence);
      Assert.DoesNotMatch(pattern, core);
    }

    string[] coreMembers =
    [
      "internal void FireRoundStage(",
      "void IRoundHost.ResumeRound() => ResumeRound();",
      "internal void CommitHinge()",
      "internal void PauseRound()",
      "internal void ResumeRound()",
      "internal void ReplayStandAtPress()",
      "internal void ReLook()",
      "internal void StartRound(RoundMode mode = RoundMode.FullRound)",
      "internal void CancelRound()",
      "internal void DismissReport()",
      "private void TeardownRound(",
      "private void EndRound()",
      "private void ResetRoundResidue()",
    ];

    foreach (var member in coreMembers)
      Assert.Contains(member, core);

    var windowPath = Path.Combine(OrderRuleTests.PluginSourceDir(), "Windows", "AccountantWindow.cs");
    Assert.Contains("internal void EnsureRoundRestored()", File.ReadAllText(windowPath));
  }
}
