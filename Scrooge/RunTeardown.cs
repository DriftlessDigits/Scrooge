using System;

namespace Scrooge;

/// <summary>
/// Shared fail-closed teardown sequence for run orchestrators.
///
/// <para>Order is critical: <c>wasLive</c> is captured before cancelling the lifecycle
/// so concurrent callers never emit duplicate death reports, and <c>Plugin.CurrentRun</c>
/// is captured before clearing it so <see cref="RunFacts"/> records partial progress.</para>
/// </summary>
internal static class RunTeardown
{
  /// <summary>
  /// Cancels <paramref name="run"/>, cancels the ledger's row, hands the dying run
  /// over to the flow, and reports the death - but only if the run was still live,
  /// so a second caller down a racing path stays silent.
  /// </summary>
  /// <param name="run">The lifecycle to drive to Cancelled.</param>
  /// <param name="kind">Whose death this is, for the round's rail.</param>
  /// <param name="reason">
  /// The executor's own words, verbatim - it becomes the named gap on the halt banner.
  /// </param>
  /// <param name="extraCleanup">
  /// Everything the caller holds that this class knows nothing about: its queue, its
  /// addon listeners. Runs after the handover and before the
  /// report, so the death is announced over a torn-down executor.
  /// </param>
  internal static void Die(RunLifecycle run, RunKind kind, string reason, Action extraCleanup)
  {
    var wasLive = run.IsRunning;
    run.Cancel(Plugin.Clock.UtcDateTime());
    var dying = Plugin.CurrentRun;
    if (wasLive)
      RunCoordinator.Cancel(dying);
    Plugin.CurrentRun = null;
    extraCleanup();
    if (wasLive)
      RunFlow.ReportDied(kind, reason, dying);
  }
}
