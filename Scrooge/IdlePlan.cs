using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// ONE ROW OF THE IDLE PLAN - a stage, its state, and the sentence it says.
/// </summary>
internal readonly record struct IdleRow(
  RoundStage Stage, RailState State, string Line);

/// <summary>
/// Present-tense summary builder for the idle Rounds screen, shared by the Gil Dashboard
/// strip and the Round window.
///
/// <para>Renders the same <see cref="AccountantPlan.RailBody"/> rows used during a live round
/// so the idle plan and live wizard rail never diverge in stage wording or ETA formatting.</para>
///
/// <para>Structural tense rule: <see cref="Plan"/> never uses
/// <see cref="AccountantPlan.DoneTally"/> (the past-tense summary family), ensuring an idle
/// screen only describes work that has not yet run.</para>
///
/// <para>Pure and Dalamud-free (linked into the test project).</para>
/// </summary>
internal static class IdlePlan
{
  /// <summary>
  /// The stage summary rows in active order, using <see cref="RoundPlan.StageName"/>.
  /// </summary>
  internal static List<IdleRow> Plan(IReadOnlyList<RailRow> rows)
  {
    var plan = new List<IdleRow>(rows.Count);
    foreach (var row in rows)
      plan.Add(new IdleRow(row.Stage, row.State,
        AccountantPlan.RailBody(row, RoundPlan.StageName(row.Stage), "")));
    return plan;
  }

  /// <summary>
  /// Formats the retirement notice shown on the idle Round screen when a stale parked
  /// round is dropped on restore. Placed on the idle screen rather than chat because
  /// retirement occurs on first draw after reload before the Round window is opened.
  /// <paramref name="ceilingHours"/> matches the active staleness threshold; returns
  /// empty when nothing was retired.
  /// </summary>
  internal static string RetiredRoundLine(bool retired, int ceilingHours)
    => !retired
      ? ""
      : $"Yesterday's Round retired - parked past {Math.Max(1, ceilingHours)}h. "
        + "Its banked decisions survive; this door starts fresh.";

  /// <summary>
  /// Formats the single-line summary of the most recent completed round, or empty when
  /// <paramref name="tally"/> is absent or lacks a valid timestamp.
  ///
  /// <para>Stage clauses reuse <see cref="AccountantPlan.DoneTally"/> (past tense) so
  /// completed counts match the live wizard rail's done wording. <paramref name="now"/>
  /// and <paramref name="zone"/> are passed explicitly for deterministic formatting and
  /// <see cref="RoundResume.Ago"/> relative age calculation.</para>
  /// </summary>
  internal static string LastRoundLine(LastRoundTally? tally, DateTimeOffset now, TimeSpan zone)
  {
    if (tally is not { EndedAtUnix: > 0 } last) return "";

    var ended = DateTimeOffset.FromUnixTimeSeconds(last.EndedAtUnix).ToOffset(zone);
    var ago = RoundResume.Ago((long)Math.Max(0, (now - ended).TotalSeconds));
    var did = string.Join(", ", Clauses(last));
    return did.Length > 0
      ? $"Last round ended {ended:H:mm} ({ago}) - {did}."
      : $"Last round ended {ended:H:mm} ({ago}).";
  }

  /// <summary>
  /// Plain-English venture token stock readout for the idle front door and dashboard strip.
  /// </summary>
  internal static string VentureStockLine(int stock, bool discounted, double sealFactor)
  {
    if (!discounted) return $"{stock:N0} venture tokens";
    return sealFactor <= 0.0
      ? $"{stock:N0} venture tokens stocked (seals at 0% - desynth favored)"
      : $"{stock:N0} venture tokens stocked (seals valued at ~{sealFactor * 100:0}%)";
  }

  /// <summary>
  /// Estimated Round readout shown beside the fit line only when <see cref="LaunchState.CanFire"/>
  /// is true and a positive machine-time estimate exists.
  /// </summary>
  internal static string EstimatedRoundLine(bool canFire, long? estRoundMs)
    => canFire && estRoundMs is long ms && ms > 0
      ? $"Estimated Round: ~{Durations.Span(ms / 1000)}"
      : "";

  /// <summary>
  /// What each stage did, in round order. A stage with no processed count is absent
  /// rather than zeroed: the round skipped it or found nothing there, and
  /// "0 desynthed" would count the absence of work as work. Review is absent by
  /// construction - its executor is a human press and it processes nothing.
  /// </summary>
  private static IEnumerable<string> Clauses(LastRoundTally tally)
    => RoundPlan.Order
      .Select(s => AccountantPlan.DoneTally(RailState.Done, s, tally.Processed(s)))
      .Where(c => c.Length > 0);
}

/// <summary>
/// Persisted completion snapshot of the most recent round for the idle tally line.
///
/// <para>Stores end timestamp and per-stage processed totals banked at completion,
/// separate from live UI state (cleared on reload or next round), prose <c>round_log</c>
/// entries, and timestamp-only <c>round_runs</c> rows. Keys <see cref="ProcessedByStage"/>
/// by stage name string rather than enum value for stable JSON serialization, and exposes
/// public get/set properties plus a parameterless constructor for configuration persistence.</para>
/// </summary>
public sealed class LastRoundTally
{
  /// <summary>
  /// When the round ended, unix seconds. 0 = unknown, and the line refuses to draw -
  /// a tally with no time on it would be history with no date, which on an idle screen
  /// is indistinguishable from a claim about tonight.
  /// </summary>
  public long EndedAtUnix { get; set; }

  /// <summary>
  /// What each stage processed, keyed by <see cref="RoundStage"/> name. Absent key =
  /// that stage did nothing this round (deferred, empty, or never reached), and the
  /// line simply omits it.
  /// </summary>
  public Dictionary<string, int> ProcessedByStage { get; set; } = new();

  /// <summary>What one stage processed - 0 for a stage the round never reported on.</summary>
  internal int Processed(RoundStage stage)
    => ProcessedByStage.TryGetValue(stage.ToString(), out var n) ? n : 0;

  /// <summary>
  /// Banks a finished round's per-stage tallies. Takes the rail's own dictionary so
  /// there is one derivation of "what this stage did" and this type never counts
  /// anything itself.
  /// </summary>
  internal static LastRoundTally From(
    IReadOnlyDictionary<RoundStage, int> stageTally, long endedAtUnix)
  {
    var banked = new LastRoundTally { EndedAtUnix = endedAtUnix };
    foreach (var (stage, processed) in stageTally)
      if (processed > 0)
        banked.ProcessedByStage[stage.ToString()] = processed;
    return banked;
  }
}
