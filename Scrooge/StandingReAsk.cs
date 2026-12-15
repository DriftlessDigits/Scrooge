using System.Collections.Generic;

namespace Scrooge;

/// <summary>Discrete standing call class a staged verb answers for re-ask detection.</summary>
internal enum StandingCall
{
  /// <summary>No automated change proposed - keep listed.</summary>
  Hold,
  /// <summary>Standing listing can reprice safely to an honest ask.</summary>
  Reprice,
  /// <summary>Listing sits below floor or is superseded by vendor counter - pull and vendor.</summary>
  PullToVendor,
  /// <summary>Measured desynth yields beat the current standing ask - pull and desynth.</summary>
  PullToDesynth,
  /// <summary>GC turn-in beats the current standing ask - pull and turn in.</summary>
  PullToGc,
}

/// <summary>Maps standing <see cref="PricingResult"/> values onto <see cref="StandingCall"/> labels.</summary>
internal static class StandingCalls
{
  /// <summary>The discrete standing call implied by <paramref name="result"/>.</summary>
  internal static StandingCall ForResult(PricingResult result) => result switch
  {
    PricingResult.CapBlocked => StandingCall.Reprice,
    PricingResult.BelowFloor => StandingCall.PullToVendor,
    PricingResult.MeltBeatsAsk => StandingCall.PullToDesynth,
    _ => StandingCall.Hold,
  };

  /// <summary>Plain-English label for <paramref name="call"/>.</summary>
  internal static string Label(StandingCall call) => StandingReAsk.Verb(call switch
  {
    StandingCall.Reprice => StandingAction.Reprice,
    StandingCall.PullToVendor => StandingAction.Vendor,
    StandingCall.PullToDesynth => StandingAction.Melt,
    StandingCall.PullToGc => StandingAction.Gc,
    _ => StandingAction.None,
  });
}

/// <summary>
/// A verb the human staged on a standing listing, paired with the discrete standing call
/// it answered so a changed board read withdraws the stale verb and asks again.
/// </summary>
internal readonly record struct StagedVerb(StandingAction Action, StandingCall AgainstCall);

/// <summary>
/// Re-ask policy for staged standing verbs: if a fresh pinch moves a lane's discrete
/// call class, withdraw any previously staged verb and attach a plain re-ask note.
/// Pure and Dalamud-free (linked into the test project).
/// </summary>
internal static class StandingReAsk
{
  /// <summary>True while the staged verb still answers the current board call.</summary>
  internal static bool Survives(in StagedVerb staged, StandingCall callNow)
    => staged.AgainstCall == callNow;

  /// <summary>Plain note explaining why a withdrawn verb is being re-asked, or empty when surviving.</summary>
  internal static string Note(in StagedVerb staged, StandingCall callNow)
  {
    if (Survives(staged, callNow)) return "";
    return $"you staged {Verb(staged.Action)}; the call moved from "
      + $"{StandingCalls.Label(staged.AgainstCall)} to {StandingCalls.Label(callNow)} - "
      + "asking again";
  }

  /// <summary>True when a run should re-present standing lanes (always for a pinch, else only when rows arrived).</summary>
  internal static bool Reports(bool isPinchRun, int standingCount)
    => isPinchRun || standingCount > 0;

  /// <summary>One lane's staged verb paired with its key/row and contest flag.</summary>
  internal readonly record struct Staged<TRow, TLane>(
    TRow Row, TLane Lane, StagedVerb Verb, bool IsContest);

  /// <summary>Carries matching staged verbs across a pinch refresh and withdraws those whose call changed.</summary>
  internal static (List<(TRow Row, TLane Lane, StagedVerb Verb)> Carried,
                   List<(TLane Lane, string Note)> Withdrawn)
    Represent<TRow, TLane>(
      IEnumerable<Staged<TRow, TLane>> staged,
      IReadOnlyDictionary<TLane, StandingCall> callsNow)
    where TLane : notnull
  {
    var owner = new Dictionary<TLane, Staged<TRow, TLane>>();
    var lanes = new List<TLane>();
    foreach (var entry in staged)
    {
      if (!owner.TryGetValue(entry.Lane, out var held))
      {
        owner[entry.Lane] = entry;
        lanes.Add(entry.Lane);
        continue;
      }
      if (entry.IsContest && !held.IsContest) owner[entry.Lane] = entry;
    }

    var carried = new List<(TRow, TLane, StagedVerb)>();
    var withdrawn = new List<(TLane, string)>();
    foreach (var lane in lanes)
    {
      var entry = owner[lane];
      StandingCall callNow;
      if (callsNow.TryGetValue(lane, out var fresh)) callNow = fresh;
      else if (entry.IsContest) callNow = entry.Verb.AgainstCall;
      else continue;

      if (Survives(entry.Verb, callNow)) carried.Add((entry.Row, lane, entry.Verb));
      else withdrawn.Add((lane, Note(entry.Verb, callNow)));
    }

    return (carried, withdrawn);
  }

  /// <summary>A staged verb in the plain button labels used by Review and ChoiceWords.</summary>
  internal static string Verb(StandingAction action) => action switch
  {
    StandingAction.Vendor => "Pull & Vendor",
    StandingAction.Pull => "Pull to Bags",
    StandingAction.Reprice => "Reprice",
    StandingAction.Melt => "Pull & Desynth",
    StandingAction.Gc => "Pull & GC",
    _ => "Keep Listed",
  };
}
