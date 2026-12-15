namespace Scrooge;

/// <summary>
/// Non-UI coordinator for run lifecycle start, completion, cancellation, timing,
/// pace banking, and standing Review handoff.
/// </summary>
internal static class RunCoordinator
{
  /// <summary>
  /// Assigns <paramref name="run"/> as the active run, starts run timing unconditionally,
  /// and notifies the Run Log window.
  /// </summary>
  internal static void Begin(RunData run)
  {
    Plugin.CurrentRun = run;
    run.RunStopwatch.Restart();
    Plugin.RunLog?.BeginRun(run);
  }

  /// <summary>
  /// Completes <paramref name="run"/> unconditionally: hands off standing lanes for Review,
  /// marks the lifecycle complete, stops timing, banks pace when measured, and notifies the Run Log.
  /// </summary>
  internal static void Complete(RunData? run)
  {
    if (run == null)
      return;

    var isPinchRun = run.Mode == RunMode.Pinch && !run.IsStandingRun;
    if (StandingReAsk.Reports(isPinchRun, run.StandingItems.Count))
      Plugin.Accountant.SetRun(run);

    run.MarkComplete();
    run.RunStopwatch.Stop();

    var paceUpdate = PaceBank.Record(
      run.RunStopwatch.ElapsedMilliseconds,
      run.ItemsProcessed,
      run.Mode == RunMode.Gc,
      run.Mode == RunMode.Coffer,
      RunLogSession.StageForRate(run.Log)?.ToString(),
      Plugin.Configuration.AvgMsPerItem,
      Plugin.Configuration.AvgMsPerItemByStage);

    if (paceUpdate.Overall is float overallPace)
      Plugin.Configuration.AvgMsPerItem = overallPace;
    if (paceUpdate.Stage is { } stagePace)
      Plugin.Configuration.AvgMsPerItemByStage[stagePace.Key] = stagePace.Value;
    if (paceUpdate.Any)
      Plugin.Configuration.Save();

    Plugin.RunLog?.CompleteRun(run);
  }

  /// <summary>
  /// Cancels <paramref name="run"/> unconditionally, stops timing, and notifies the Run Log.
  /// </summary>
  internal static void Cancel(RunData? run)
  {
    if (run == null)
      return;

    run.MarkCancelled();
    run.RunStopwatch.Stop();
    Plugin.RunLog?.CancelRun(run);
  }
}
