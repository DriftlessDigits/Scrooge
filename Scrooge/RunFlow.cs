using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Completion event hub - the wiring counterpart to <see cref="FlowPlan"/>.
/// Every executor calls <see cref="Report"/> once when its run finishes or aborts;
/// subscribers react via <see cref="Completed"/>.
///
/// <para><b>Why a pump rather than direct invoke.</b> Completions arrive from
/// TaskManager tasks, watchdog ticks, and ImGui Draw (Cancel buttons). Enqueuing and
/// draining in <see cref="Pump"/> once per framework tick keeps subscriber scans,
/// storage reads, and persistence outside ImGui frame iteration.</para>
///
/// <para><b>Completions carry snapshotted facts.</b> Because <see cref="Pump"/> runs a
/// tick after teardown, callers snapshot facts into <see cref="RunFacts"/> at report time
/// so subscribers never read <c>Plugin.CurrentRun</c>.</para>
///
/// <para><b>Never auto-fires stages.</b> Subscribers narrate, refresh, persist, and
/// update stage offers; advancing to the next stage still requires a player press.</para>
///
/// <para><b>Split across two files.</b> This file holds the test-linked hub; live
/// <see cref="RunData"/> fact snapshotting helpers live in <c>RunFlow.Reports.cs</c>.</para>
/// </summary>
internal static partial class RunFlow
{
  private static readonly List<RunCompletion> _queue = [];
  private static bool _draining;

  /// <summary>Raised once per completed run, on the framework tick after it was reported.</summary>
  internal static event Action<RunCompletion>? Completed;

  /// <summary>
  /// Error logger invoked when a completion subscriber throws. The plugin wires it at
  /// load; the default is a silent no-op so this hub stays test-linked.
  /// </summary>
  internal static Action<Exception, string> LogError = (_, _) => { };

  /// <summary>
  /// One run ended. Safe from anywhere: a task, a watchdog, a Draw, a dispose path.
  /// Callers never guard on "did anyone subscribe" - an unheard completion is a
  /// no-op, and that is the point of a hub.
  /// </summary>
  internal static void Report(RunCompletion completion)
  {
    lock (_queue) _queue.Add(completion);
  }

  /// <summary>Convenience for a run-less refusal that never started an executor.</summary>
  internal static void ReportDied(RunKind kind, string reason)
    => Report(RunCompletion.Died(kind, reason, RunFacts.None));

  /// <summary>
  /// Drains the queue and raises <see cref="Completed"/> for each entry. Called once
  /// per framework tick from the plugin. A subscriber that throws is logged and
  /// skipped - one bad handler must never swallow the completion for the others (the
  /// refresh and the halt are independent consequences of the same fact).
  /// Re-entrancy is refused rather than recursed: a handler that somehow reports
  /// another completion has it picked up on the following tick.
  /// </summary>
  internal static void Pump()
  {
    if (_draining) return;

    RunCompletion[] batch;
    lock (_queue)
    {
      if (_queue.Count == 0) return;
      batch = _queue.ToArray();
      _queue.Clear();
    }

    _draining = true;
    try
    {
      foreach (var completion in batch)
      {
        foreach (var handler in Completed?.GetInvocationList() ?? [])
        {
          try { ((Action<RunCompletion>)handler)(completion); }
          catch (Exception ex)
          {
            LogError(ex, $"[Flow] A run-completion subscriber threw on {completion.Kind}/{completion.Outcome}");
          }
        }
      }
    }
    finally { _draining = false; }
  }

  /// <summary>Drops anything still queued. Plugin dispose - a torn-down world has no consequences to run.</summary>
  internal static void Clear()
  {
    lock (_queue) _queue.Clear();
  }
}
