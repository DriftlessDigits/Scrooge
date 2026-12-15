using Scrooge.Recording;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE STAGE COMPLETIONS, RECORDED (round capsule 7, part 3): a completion reported through
/// the real hub (<see cref="RunFlow"/>) and pumped, the <see cref="CompletionRecorder"/>
/// subscribed, writing a real capsule read back through <see cref="CapsuleReader"/>. The hub
/// is one static queue, so these share the hub's non-parallel collection.
/// </summary>
[Collection(RunFlowHubCollection.Name)]
public sealed class RecordingCompletionsTests : IDisposable
{
  private readonly TestCapsule _capsule = new();
  private readonly CompletionRecorder _recorder;
  private readonly List<string> _heardAfter = [];

  public RecordingCompletionsTests()
  {
    RunFlow.Clear();
    _recorder = new CompletionRecorder(_capsule.Slot);
    RunFlow.Completed += _recorder.Hear;
    RunFlow.Completed += HeardAfter;
  }

  public void Dispose()
  {
    RunFlow.Completed -= _recorder.Hear;
    RunFlow.Completed -= HeardAfter;
    RunFlow.Clear();
    _capsule.Dispose();
  }

  /// <summary>A subscriber after the recorder: what it finds on disk when it hears the completion (no capsule, none).</summary>
  private void HeardAfter(RunCompletion completion)
  {
    var onDisk = Directory.Exists(Capsule.FolderIn(_capsule.Home)) ? _capsule.Records(CompletionRecorder.Door).Count : 0;
    _heardAfter.Add($"{completion.Kind} after {onDisk} records");
  }

  [Fact]
  public void ACompletion_IsRecordedOnce_AtTheRaise_StampedWhenTheRoundHeardIt()
  {
    _capsule.Begin(42);

    RunFlow.Report(RunCompletion.Done(RunKind.Melt, new RunFacts(DesynthRunId: 77, ItemsProcessed: 12)));
    Assert.Empty(_capsule.Records(CompletionRecorder.Door)); // a report only enqueues
    _capsule.Clock.Advance(TimeSpan.FromMilliseconds(250)); // the framework tick after the report
    RunFlow.Pump();
    RunFlow.Pump();

    var record = Assert.Single(_capsule.Records(CompletionRecorder.Door));
    Assert.Equal("completed", record.Kind);
    Assert.Equal(1_250, record.Ms);
    Assert.Equal(
      "{\"kind\":\"Melt\",\"outcome\":\"Complete\",\"reason\":null,\"facts\":{\"desynthRunId\":77,\"itemsProcessed\":12}}",
      record.Payload.GetRawText());
    Assert.Equal(new[] { "Melt after 1 records" }, _heardAfter);
  }

  [Fact]
  public void AnAbort_RecordsItsReason()
  {
    _capsule.Begin(42);

    RunFlow.Report(RunCompletion.Died(RunKind.Bell, "the retainer list never opened"));
    RunFlow.Pump();

    Assert.Equal(
      "{\"kind\":\"Bell\",\"outcome\":\"Aborted\",\"reason\":\"the retainer list never opened\",\"facts\":{\"desynthRunId\":null,\"itemsProcessed\":0}}",
      Assert.Single(_capsule.Records(CompletionRecorder.Door)).Payload.GetRawText());
  }

  [Fact]
  public void WithNoCapsuleOpen_NothingIsWritten_AndTheSubscribersStillHear()
  {
    RunFlow.Report(RunCompletion.Done(RunKind.Pinch));
    RunFlow.Pump();

    Assert.Empty(Directory.GetFileSystemEntries(_capsule.Home));
    Assert.Equal(new[] { "Pinch after 0 records" }, _heardAfter);
  }

  /// <summary>
  /// THE HUB'S ORDER, READ FROM THE SOURCE (round capsule 7d): <c>Plugin.cs</c> is not linked
  /// into the tests, so its subscriptions are read as text. The completion recorder hears
  /// FIRST (a consequence can end the Round and close the capsule) and the capsule's run log
  /// LAST (what the conductor does on hearing a completion belongs in the file); both live
  /// in <c>Plugin.cs</c> and nowhere else, so no other file's order can come between them.
  /// A reorder in either direction fails here, naming the order it found.
  /// </summary>
  [Fact]
  public void ThePluginSubscribesTheCompletionRecorderFirst_AndTheRunLogLast()
  {
    var dir = OrderRuleTests.PluginSourceDir();
    var subscribe = new System.Text.RegularExpressions.Regex(@"\bRunFlow\s*\.\s*Completed\s*\+=\s*([^;]+);");
    var elsewhere = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
      .Where(f => !string.Equals(Path.GetFileName(f), "Plugin.cs", StringComparison.Ordinal)
        && File.ReadLines(f).Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && subscribe.IsMatch(line)))
      .Select(f => Path.GetRelativePath(dir, f))
      .ToList();
    Assert.True(elsewhere.Count == 0, "RunFlow.Completed is subscribed outside Plugin.cs: " + string.Join(", ", elsewhere));

    var order = File.ReadLines(Path.Combine(dir, "Plugin.cs"))
      .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
      .Select(line => subscribe.Match(line))
      .Where(m => m.Success)
      .Select(m => m.Groups[1].Value.Trim())
      .ToList();
    var found = "found, in order: " + string.Join(", ", order);
    Assert.True(order.Count >= 2, found);
    Assert.True(order[0] == "_completionRecorder.Hear", "the completion recorder must subscribe first; " + found);
    Assert.True(order[^1] == "Recorder.RecordRunLog", "the capsule's run log must subscribe last; " + found);
  }
}
