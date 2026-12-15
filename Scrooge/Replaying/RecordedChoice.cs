#if DEBUG
using System;
using System.Collections.Generic;
using System.Text.Json;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// The live objects a recorded choice names by key: the recorder saves the
/// standing item a verb is staged on as its board key (<see cref="ChoiceRecorder.SavedShape"/>),
/// so applying one again asks the replayed Round's own rows for the object under that key. Live
/// it is the Rounds window's rows as they stand; a key it does not hold fails loud.
/// </summary>
internal interface IChoiceRows
{
  /// <summary>The standing item under <paramref name="rowKey"/>, as the board holds it now.</summary>
  PricingItem StandingItem(string rowKey);

  /// <summary>
  /// The row under <paramref name="rowKey"/> by the name the window draws for it and its qualifier
  /// (a listing's retainer, a bag row's item level), for rendering choices in words; null when the
  /// board does not hold it now.
  /// </summary>
  string? RowName(string rowKey);
}

/// <summary>
/// A recorded choice read back into the <see cref="PlayerChoice"/> it was:
/// the exact inverse of <see cref="ChoiceRecorder.SavedShape"/>, field for field. A kind the
/// saved shape has no arm for, or a payload missing a field, is refused naming the record.
/// Debug-only; Dalamud-free and linked into the tests.
/// </summary>
internal static class RecordedChoice
{
  /// <summary>Reads a <c>choice made</c> record; any other record is refused.</summary>
  internal static PlayerChoice Read(CapsuleRecord record, IChoiceRows rows)
  {
    if (record.Door != ChoiceRecorder.Door || record.Kind != ChoiceRecorder.Kind)
      throw new ArgumentException($"record {record.Seq} is {record.Door} {record.Kind}, not a choice", nameof(record));
    try
    {
      return Read(record.Payload, rows);
    }
    catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or JsonException)
    {
      throw new InvalidOperationException($"record {record.Seq}: the choice {record.Payload.GetRawText()} does not read back as a choice: {ex.Message}", ex);
    }
  }

  /// <summary>Reads one saved choice (the payload's shape, as <see cref="ChoiceRecorder.SavedShape"/> wrote it).</summary>
  internal static PlayerChoice Read(JsonElement p, IChoiceRows rows)
  {
    var name = p.GetProperty("choice").GetString();
    return name switch
    {
      nameof(PlayerChoice.StartRound) => new PlayerChoice.StartRound(
        p.TryGetProperty("mode", out var mode) ? mode.Deserialize<RoundMode>(CapsuleWrites.Json) : RoundMode.FullRound),
      nameof(PlayerChoice.FireStage) => new PlayerChoice.FireStage(Field<RoundStage>(p, "stage")),
      nameof(PlayerChoice.CommitHinge) => new PlayerChoice.CommitHinge(),
      nameof(PlayerChoice.PauseRound) => new PlayerChoice.PauseRound(),
      nameof(PlayerChoice.ResumeRound) => new PlayerChoice.ResumeRound(),
      nameof(PlayerChoice.ReLook) => new PlayerChoice.ReLook(),
      nameof(PlayerChoice.EndRound) => new PlayerChoice.EndRound(),
      nameof(PlayerChoice.DismissReport) => new PlayerChoice.DismissReport(),
      nameof(PlayerChoice.Travel) => new PlayerChoice.Travel(p.GetProperty("closeTheBell").GetBoolean()),
      nameof(PlayerChoice.RuleRow) => new PlayerChoice.RuleRow(Key(p), Field<RoutingExit>(p, "exit")),
      "WalkVerdict" => new PlayerChoice.RuleRow(Key(p), LegacyPileExit(p)),
      nameof(PlayerChoice.Hold) => new PlayerChoice.Hold(Key(p)),
      nameof(PlayerChoice.StageVerb) => new PlayerChoice.StageVerb(
        rows.StandingItem(Key(p)), Field<StandingAction>(p, "action"), ReadStandingCall(p)),
      nameof(PlayerChoice.UnstageVerb) => new PlayerChoice.UnstageVerb(rows.StandingItem(Key(p))),
      nameof(PlayerChoice.DismissStanding) => new PlayerChoice.DismissStanding(Key(p)),
      nameof(PlayerChoice.SetItemRule) => new PlayerChoice.SetItemRule(
        Field<uint>(p, "itemId"), p.GetProperty("isHq").GetBoolean(), p.GetProperty("ban").GetBoolean()),
      nameof(PlayerChoice.CancelPinch) => new PlayerChoice.CancelPinch(),
      nameof(PlayerChoice.RunMelt) => new PlayerChoice.RunMelt(
        Field<List<DesynthItem>>(p, "items"), p.GetProperty("allEligibleSelected").GetBoolean()),
      _ => throw new InvalidOperationException($"no choice is named '{name}'"),
    };
  }

  private static string Key(JsonElement p) => p.GetProperty("rowKey").GetString()!;

  private static T Field<T>(JsonElement p, string name) => p.GetProperty(name).Deserialize<T>(CapsuleWrites.Json)!;

  /// <summary>Maps a legacy <c>WalkVerdict</c> pile name onto its <see cref="RoutingExit"/>, or null if unknown.</summary>
  internal static RoutingExit? TryLegacyPileExit(string? pile) => pile switch
  {
    "Melt" => RoutingExit.Desynth,
    "PullAndVendor" => RoutingExit.Vendor,
    "Churn" => RoutingExit.Gc,
    "List" => RoutingExit.List,
    _ => null,
  };

  private static RoutingExit LegacyPileExit(JsonElement p)
  {
    var pile = p.GetProperty("pile").GetString();
    return TryLegacyPileExit(pile)
      ?? throw new InvalidOperationException($"unsupported legacy WalkVerdict pile '{pile}'");
  }

  private static StandingCall ReadStandingCall(JsonElement p)
  {
    if (p.TryGetProperty("call", out var call))
      return call.Deserialize<StandingCall>(CapsuleWrites.Json);
    if (p.TryGetProperty("pile", out var pile))
    {
      return pile.GetString() switch
      {
        "Reprice" => StandingCall.Reprice,
        "PullAndVendor" => StandingCall.PullToVendor,
        "Melt" => StandingCall.PullToDesynth,
        "Churn" => StandingCall.PullToGc,
        _ => StandingCall.Hold,
      };
    }
    throw new KeyNotFoundException("missing 'call' or legacy 'pile' property on StageVerb");
  }
}
#endif
