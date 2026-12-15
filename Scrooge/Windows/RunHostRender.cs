using System;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>
/// Shared progress and completion-summary renderer for <see cref="RunLifecycle"/> executors.
/// </summary>
internal static class RunHostRender
{
  /// <summary>The human word for a run's value unit ("gil" / "seals").</summary>
  internal static string UnitLabel(RunValueUnit unit) => unit switch
  {
    RunValueUnit.Gil => "gil",
    RunValueUnit.Seals => "seals",
    _ => "",
  };

  /// <summary>
  /// The live progress line: "{verb} {done}/{total} - {value} {unit}{eta}". ETA is
  /// omitted until the run has an honest estimate (self-calibrating; see
  /// <see cref="RunLifecycle.Eta"/>). Draws nothing if the run is not live.
  /// </summary>
  internal static void Progress(RunLifecycle run, string verb)
  {
    if (!run.IsRunning) return;

    var eta = run.Eta(Plugin.Clock.UtcDateTime());
    var etaText = eta is { } t ? $" - ~{Durations.Clock(t)} left" : "";

    var unit = UnitLabel(run.Unit);
    var valueText = unit.Length > 0 ? $" - {run.Value:N0} {unit}" : "";
    ImGui.TextColored(ScroogeColors.Earned, $"{verb} {run.Done}/{run.Total}{valueText}{etaText}");
  }

  /// <summary>
  /// Renders the two-register retainer progress line: "{verb} {done}/{total} - {n} listed,
  /// ~{asked} asked · {vendored} vendored{eta}". Each currency clause appears only when nonzero
  /// and projected ask totals are never summed with realized vendor gil.
  /// </summary>
  internal static void ProgressWithRegisters(RunLifecycle run, string verb,
    int listedCount, long gilAsked)
  {
    if (!run.IsRunning) return;

    var eta = run.Eta(Plugin.Clock.UtcDateTime());
    var etaText = eta is { } t ? $" - ~{Durations.Clock(t)} left" : "";

    var clauses = "";
    if (listedCount > 0)
      clauses += $" - {listedCount} listed, ~{gilAsked:N0} asked";
    if (run.Value > 0)
      clauses += $"{(clauses.Length > 0 ? " · " : " - ")}{run.Value:N0} vendored";

    ImGui.TextColored(ScroogeColors.Earned, $"{verb} {run.Done}/{run.Total}{clauses}{etaText}");
  }

  /// <summary>
  /// The completion summary line for chat/log: "{done} {noun}, {value} {unit} in {duration}".
  /// Names the outcome when it was not a clean completion so a cancel or a stall reads
  /// distinctly from a finish.
  /// </summary>
  internal static string SummaryLine(in RunSummary s, string noun)
  {
    var unit = UnitLabel(s.Unit);
    var valueText = unit.Length > 0 ? $", {s.Value:N0} {unit}" : "";
    var dur = Durations.Clock(s.Duration);
    var outcome = s.Outcome switch
    {
      RunState.Cancelled => "cancelled - ",
      RunState.Stalled => "stalled - ",
      _ => "",
    };
    return $"{outcome}{s.Done} {noun}{valueText} in {dur}";
  }
}
