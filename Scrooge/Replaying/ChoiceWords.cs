#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// A recorded player choice rendered in words (for the Bench's hand-stepped panel): the
/// row it names by the name the Rounds window draws for that row, never its key, and each exit,
/// pile, stage and verb in the words of the window's own buttons and labels. A row the board does
/// not hold now is said as such with its key, so nothing is guessed. A kind with no words here is
/// said as its saved shape. The decision log keeps the saved shapes (it is compared byte for byte
/// with the run's); these words are for the player's eyes only. A peek's refusal of an unknown row
/// key lists the board's rows the same way, each by its key and its drawn name (<see cref="NoRow"/>).
/// Debug-only; Dalamud-free and linked into the tests.
/// </summary>
internal static class ChoiceWords
{
  /// <summary>The choice saved as <paramref name="saved"/> (<see cref="ChoiceRecorder.SavedShape"/>), in words; <paramref name="rowName"/> names a board row by its key, null when the board does not hold it.</summary>
  internal static string Say(JsonElement saved, Func<string, string?> rowName)
  {
    try
    {
      return Words(saved, rowName) ?? saved.GetRawText();
    }
    catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or JsonException)
    {
      // Said, never silent: a saved field the words cannot read shows the shape and why.
      return $"{saved.GetRawText()} (not said in words: {ex.Message})";
    }
  }

  private static string? Words(JsonElement p, Func<string, string?> rowName)
  {
    string Row() => Named(p.GetProperty("rowKey").GetString()!, rowName);
    T Field<T>(string name) => p.GetProperty(name).Deserialize<T>(CapsuleWrites.Json)!;
    return p.GetProperty("choice").GetString() switch
    {
      nameof(PlayerChoice.StartRound) => p.TryGetProperty("mode", out var mode)
        && mode.Deserialize<RoundMode>(CapsuleWrites.Json) == RoundMode.RepriceListings
          ? "Reprice Listings"
          : "Start Round",
      nameof(PlayerChoice.FireStage) => $"start {RoundPlan.StageName(Field<RoundStage>("stage"))}",
      nameof(PlayerChoice.CommitHinge) => "Continue",
      nameof(PlayerChoice.PauseRound) => "Pause here",
      nameof(PlayerChoice.ResumeRound) => "Resume",
      nameof(PlayerChoice.ReLook) => "Re-Look",
      nameof(PlayerChoice.EndRound) => "End round here",
      nameof(PlayerChoice.DismissReport) => "Done (close the report)",
      nameof(PlayerChoice.Travel) => p.GetProperty("closeTheBell").GetBoolean() ? "Close bell & port" : "Port",
      nameof(PlayerChoice.RuleRow) => $"{Row()} -> {ReviewExits.ColumnLabel(Field<RoutingExit>("exit"))}",
      "WalkVerdict" => $"{Row()} -> {LegacyPileWord(p.GetProperty("pile").GetString())}",
      nameof(PlayerChoice.Hold) => $"{Row()} -> hold",
      nameof(PlayerChoice.StageVerb) => $"{Row()} -> {StandingReAsk.Verb(Field<StandingAction>("action"))}",
      nameof(PlayerChoice.UnstageVerb) => $"{Row()} -> unstage its verb",
      nameof(PlayerChoice.DismissStanding) => $"{Row()} -> keep listed",
      nameof(PlayerChoice.SetItemRule) => $"{(p.GetProperty("ban").GetBoolean() ? "Ban" : "Always Vendor")} item {p.GetProperty("itemId").GetUInt32()}{(p.GetProperty("isHq").GetBoolean() ? " HQ" : "")}",
      nameof(PlayerChoice.CancelPinch) => "cancel the pinch",
      nameof(PlayerChoice.RunMelt) => $"Run Desynth ({p.GetProperty("items").GetArrayLength()})",
      _ => null,
    };
  }

  private static string LegacyPileWord(string? pile)
    => RecordedChoice.TryLegacyPileExit(pile) is { } exit
      ? ReviewExits.ColumnLabel(exit)
      : pile ?? "?";

  /// <summary>
  /// A peek's refusal of a row key the board does not hold (the Bench's <c>run --peek</c>,
  /// <c>select:</c>): the key, then every row the board holds by its key and the name the window
  /// draws, one per line (the platform's line break, as the Bench's report writes its own), sorted
  /// by name, so the right key reads off the refusal itself.
  /// </summary>
  internal static string NoRow(string rowKey, IEnumerable<(string Key, string Name)> held)
  {
    var head = $"no board row {rowKey} on the board the Rounds window last drew";
    var rows = held.OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();
    if (rows.Count == 0) return $"{head}; it holds none (board rows draw only during Review)";
    var said = new StringBuilder($"{head}; it holds {rows.Count} row{(rows.Count == 1 ? "" : "s")}:");
    foreach (var (key, name) in rows) said.Append(Environment.NewLine).Append("  ").Append(key).Append("  ").Append(name);
    return said.ToString();
  }

  /// <summary>A board row by its drawn name, or said as missing with its key.</summary>
  private static string Named(string rowKey, Func<string, string?> rowName)
    => rowName(rowKey) is { Length: > 0 } name ? name : $"a row the board does not hold now ({rowKey})";
}
#endif
