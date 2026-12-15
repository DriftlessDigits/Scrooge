using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Scrooge.Tests;

public class StandingSignalsGuardTests
{
  private static readonly Regex GilStorageRead = new(@"\bGilStorage\s*\.", RegexOptions.Compiled);

  [Fact]
  public void AccountantWindowFiles_ContainNoDirectGilStorageCalls()
  {
    var windowsDir = Path.Combine(OrderRuleTests.PluginSourceDir(), "Windows");
    var files = Directory.EnumerateFiles(windowsDir, "AccountantWindow*.cs", SearchOption.TopDirectoryOnly)
      .OrderBy(p => p, StringComparer.Ordinal)
      .ToList();

    Assert.NotEmpty(files);

    var hits = new System.Collections.Generic.List<string>();
    foreach (var path in files)
    {
      var lines = File.ReadAllLines(path);
      var name = Path.GetFileName(path);
      for (var i = 0; i < lines.Length; i++)
      {
        var line = lines[i];
        if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
        if (GilStorageRead.IsMatch(line))
          hits.Add($"Scrooge/Windows/{name}:{i + 1}: {line.Trim()}");
      }
    }

    Assert.True(hits.Count == 0,
      "AccountantWindow partials must delegate all persistence writes to StandingSignals instead of calling GilStorage directly:\n  "
      + string.Join("\n  ", hits));
  }

  [Fact]
  public void StandingSignalsRecorder_OwnsDedupeAndStorageWrites_AndIsWiredInAccountantWindow()
  {
    var sourceDir = OrderRuleTests.PluginSourceDir();
    var signalsPath = Path.Combine(sourceDir, "Recording", "StandingSignals.cs");
    Assert.True(File.Exists(signalsPath), "Expected Scrooge/Recording/StandingSignals.cs to exist.");

    var signals = File.ReadAllText(signalsPath);
    Assert.Contains("namespace Scrooge.Recording;", signals);
    Assert.Contains("_signalsRecorded", signals);
    Assert.Contains("BookContestVerdict(", signals);
    Assert.Contains("RecordRoutedSignal(", signals);
    Assert.Contains("RecordStandingSignal(", signals);
    Assert.Contains("MarkFlagActioned(", signals);
    Assert.Contains("MarkFlagDismissed(", signals);
    Assert.Contains("GilStorage.InsertContestReceipt(", signals);
    Assert.Contains("GilStorage.InsertRoutingOverride(", signals);
    Assert.Contains("GilStorage.MarkRoutingReceiptOverridden(", signals);
    Assert.Contains("GilStorage.SetStandingFlagStatus(", signals);
    Assert.Contains("Svc.Log.Warning(", signals);

    var windowPath = Path.Combine(sourceDir, "Windows", "AccountantWindow.cs");
    var window = File.ReadAllText(windowPath);
    Assert.Contains("private readonly Recording.StandingSignals _signals = new();", window);
    Assert.Contains("_cache = new BoardCache(_signals.RecordRoutedSignal);", window);

    var standingStatePath = Path.Combine(sourceDir, "Windows", "AccountantWindow.StandingState.cs");
    var standingState = File.ReadAllText(standingStatePath);
    Assert.DoesNotContain("_signalsRecorded", standingState);
  }
}
