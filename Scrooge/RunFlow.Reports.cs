namespace Scrooge;

/// <summary>
/// Live run-reporting half of <see cref="RunFlow"/>, kept separate from <c>RunFlow.cs</c>
/// because <see cref="RunData"/> is not test-linked. Callers without a live run pass
/// <c>run: null</c> (producing <see cref="RunFacts.None"/>).
/// </summary>
internal static partial class RunFlow
{
  /// <summary>
  /// Reports completion and snapshots facts from the caller's own <paramref name="run"/>.
  /// Requiring <paramref name="run"/> explicitly ensures facts belong to the ending stage
  /// rather than reading <c>Plugin.CurrentRun</c> after teardown; refusals before a run
  /// starts pass <c>run: null</c> so nothing credits an unrelated active run's progress.
  /// </summary>
  internal static void ReportDone(RunKind kind, RunData? run)
    => Report(RunCompletion.Done(kind, FactsOf(run)));

  /// <summary>Convenience for the common shapes. See <see cref="ReportDone"/> on <paramref name="run"/>.</summary>
  internal static void ReportDied(RunKind kind, string reason, RunData? run)
    => Report(RunCompletion.Died(kind, reason, FactsOf(run)));

  /// <summary>
  /// The snapshot itself: the two facts the round's subscribers need after the run is
  /// gone. Taken by value, so a teardown on the very next line cannot move them.
  /// </summary>
  private static RunFacts FactsOf(RunData? run)
    => run is null ? RunFacts.None : new RunFacts(run.DesynthRunId, run.ItemsProcessed);
}
