using Scrooge.Board;
using System.Collections.Generic;

namespace Scrooge.Rounds;

/// <summary>
/// Everything the Round needs to know about what there is to do right now:
/// the work sets, the bell's tally, the fit check clocks, and per-stage work flags.
/// </summary>
internal readonly record struct DeckState(
  List<InboxRow> RepriceStage,
  List<InboxRow> PullStage,
  int MeltCount,
  List<RoutedItem> ChurnSet,
  BellTally Bell,
  int CofferCount,
  bool RiderArmed,
  FitCheck Fit,
  long? EstRoundMs,
  int ListedAsks,
  long? VentureSecs,
  int ReconStale,
  int NeedsEyeCount,
  RoundMode Mode = RoundMode.FullRound,
  int FlaggedStandingCount = 0)
{
  /// <summary>How many listed asks a pinch will inspect.</summary>
  internal int PinchAsks => ListedAsks;

  /// <summary>Live item count for <paramref name="s"/> in the current <see cref="Mode"/>.</summary>
  internal int CountOf(RoundStage s)
  {
    if (Mode == RoundMode.RepriceListings)
    {
      return s switch
      {
        RoundStage.BellRun => Bell.Reprice + Bell.Pull,
        RoundStage.Triage => NeedsEyeCount > 0 ? NeedsEyeCount : FlaggedStandingCount,
        _ => 0,
      };
    }
    return s switch
    {
      RoundStage.BellRun => Bell.Total,
      RoundStage.Desynth => MeltCount,
      RoundStage.TurnIn => ChurnSet.Count,
      RoundStage.Triage => NeedsEyeCount,
      RoundStage.Recon => ReconStale,
      _ => 0,
    };
  }

  /// <summary>Whether <paramref name="s"/> currently has work in <see cref="Mode"/>.</summary>
  internal bool HasWork(RoundStage s) => RawHasWork(s);

  /// <summary>What the world says for <paramref name="s"/> in <see cref="Mode"/>.</summary>
  internal bool RawHasWork(RoundStage s)
  {
    if (Mode == RoundMode.RepriceListings)
    {
      return s switch
      {
        RoundStage.Pinch => true,
        RoundStage.Triage => NeedsEyeCount > 0 || FlaggedStandingCount > 0,
        RoundStage.BellRun => Bell.Reprice + Bell.Pull > 0,
        _ => false,
      };
    }

    return s switch
    {
      RoundStage.Pinch => !Fit.SkipPinch,
      RoundStage.BellRun => BellPlan.HasWork(Bell),
      RoundStage.Desynth => BellPlan.MeltHasWork(MeltCount, CofferCount, RiderArmed),
      RoundStage.Triage => HasWork(RoundStage.Desynth) || HasWork(RoundStage.BellRun)
        || HasWork(RoundStage.TurnIn) || NeedsEyeCount > 0 || FlaggedStandingCount > 0,
      _ => CountOf(s) > 0,
    };
  }
}
