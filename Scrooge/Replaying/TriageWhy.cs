#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scrooge.Replaying;

/// <summary>
/// Diagnostic summary of every Review row at a replay checkpoint (Bench <c>run --peek &lt;record&gt;=rows</c>):
/// section/outcome, item name and key, pre-pick/current exit, scores, and past ruling context.
/// Debug-only; Dalamud-free and linked into the tests.
/// </summary>
internal static class TriageWhy
{
  /// <summary>Where Review places the item.</summary>
  internal enum Outcome { NeedsEye, List, Desynth, Gc, Vendor, Silent }

  /// <summary>One row's snapshot for the diagnostic readout.</summary>
  internal readonly record struct Row(
    string Key,
    string Name,
    bool IsStanding,
    ReviewSection? Section,
    NeedsEyeKind NeedsEyeKind,
    RoutingExit? CurrentExit,
    RoutingVerdict? Verdict,
    IReadOnlyList<long?> Scores,
    MeltGrade MeltGrade,
    bool PlayerOverrode,
    string PastRulingNote = "");

  /// <summary>Maps a row onto its diagnostic outcome bucket.</summary>
  internal static Outcome Of(in Row row) => row.Section switch
  {
    null => Outcome.Silent,
    ReviewSection.NeedsEye => Outcome.NeedsEye,
    ReviewSection.List => Outcome.List,
    ReviewSection.Desynth => Outcome.Desynth,
    ReviewSection.Gc => Outcome.Gc,
    ReviewSection.Vendor => Outcome.Vendor,
    _ => Outcome.Silent,
  };

  /// <summary>Formats a full table summary header followed by one line per row ordered by outcome then name.</summary>
  internal static IReadOnlyList<string> Say(IEnumerable<Row> rows)
  {
    var all = rows.Select(r => (Row: r, Outcome: Of(r))).ToList();
    int Count(Outcome o) => all.Count(r => r.Outcome == o);
    var head = $"{Count(Outcome.NeedsEye)} needs eye, "
      + $"{Count(Outcome.List)} list, {Count(Outcome.Desynth)} desynth, "
      + $"{Count(Outcome.Gc)} gc, {Count(Outcome.Vendor)} vendor, "
      + $"{Count(Outcome.Silent)} silent";
    return [head, .. all
      .OrderBy(r => r.Outcome)
      .ThenBy(r => r.Row.Name, StringComparer.Ordinal)
      .ThenBy(r => r.Row.Key, StringComparer.Ordinal)
      .Select(r => Line(r.Row))];
  }

  /// <summary>Formats one row's summary line.</summary>
  internal static string Line(Row row)
  {
    var outcome = Of(row);
    if (outcome == Outcome.Silent)
      return $"{"silent",-11} {row.Name} [{row.Key}]: silent ({row.Verdict?.Exit.ToString() ?? "excluded"}).";

    var facts = new List<string>();
    if (row.IsStanding)
      facts.Add("standing");
    else if (row.Verdict is { } verdict)
      facts.Add($"pre-pick {ReviewExits.ShortName(verdict.Exit)}");

    if (row.CurrentExit is { } current)
      facts.Add($"exit {ReviewExits.ShortName(current)}");

    if (row.NeedsEyeKind != NeedsEyeKind.None)
      facts.Add($"eye {row.NeedsEyeKind}");

    facts.Add("scores " + string.Join(" ", ReviewExits.Columns.Select((e, i) => $"{ReviewExits.ColumnLabel(e)} {Score(row, i)}")));
    facts.Add($"override {(row.PlayerOverrode ? "yes" : "no")}");
    if (row.PastRulingNote.Length > 0)
      facts.Add($"past ({row.PastRulingNote})");

    return $"{OutcomeWord(outcome),-11} {row.Name} [{row.Key}]: {string.Join(", ", facts)}";
  }

  private static string Score(Row row, int i)
  {
    if (ReviewExits.Columns[i] == RoutingExit.Desynth && row.MeltGrade == MeltGrade.Skillup)
      return "Skill-up";
    if (i >= row.Scores.Count || row.Scores[i] is not { } score) return "-";
    var text = score.ToString("N0", CultureInfo.InvariantCulture);
    return ReviewExits.Columns[i] == RoutingExit.Desynth && row.MeltGrade == MeltGrade.Prior
      ? $"~{text}"
      : text;
  }

  private static string OutcomeWord(Outcome o) => o switch
  {
    Outcome.NeedsEye => "needs eye",
    Outcome.List => "list",
    Outcome.Desynth => "desynth",
    Outcome.Gc => "gc",
    Outcome.Vendor => "vendor",
    _ => "silent",
  };
}
#endif
