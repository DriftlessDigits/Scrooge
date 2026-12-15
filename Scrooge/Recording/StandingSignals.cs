using ECommons.DalamudServices;
using Scrooge.Board;
using System;
using System.Collections.Generic;

namespace Scrooge.Recording;

/// <summary>
/// Records player routing rulings, standing contest verdicts, and standing flag
/// status updates into persistent storage so UI surfaces stay free of direct
/// <see cref="GilStorage"/> writes.
/// </summary>
internal sealed class StandingSignals
{
  private readonly HashSet<(uint, bool, string)> _signalsRecorded = [];

  /// <summary>Books one answered contest receipt for a standing listing decision.</summary>
  internal void BookContestVerdict(
    PricingItem item,
    StandingAction action,
    StandingFlag? flag,
    DoubtBranch? listedDoubt,
    bool dismissed = false,
    bool held = false)
  {
    var natural = StandingCalls.ForResult(item.Result);
    var proposal = natural switch
    {
      StandingCall.PullToVendor => StandingAction.Vendor,
      StandingCall.PullToDesynth => StandingAction.Melt,
      StandingCall.PullToGc => StandingAction.Gc,
      _ => StandingAction.Reprice,
    };

    var verdict = held ? "held"
      : dismissed ? "dismissed"
      : action == proposal ? "upheld"
      : "overruled";

    var laneDoubt = listedDoubt ?? BoardListings.DoubtOfFlagReason(flag?.Reason ?? "");
    var doubtKey = laneDoubt switch
    {
      DoubtBranch.NoTape => "no_tape",
      DoubtBranch.DeadHeat => "dead_heat",
      DoubtBranch.UnconvictableHq => "unconvictable_hq",
      _ => "",
    };

    var ev = item.LaneEvidence;
    long? listingPrice = item.CurrentListingPrice is int lp && lp > 0 ? lp
      : flag is { OldPrice: > 0 } ? flag.OldPrice : null;
    long? cheapest = ev is { CheapestCompetitor: > 0 } e ? e.CheapestCompetitor
      : item.MbPrice is int mb && mb > 0 ? mb
      : flag is { FlaggedPrice: > 0 } ? flag.FlaggedPrice : null;
    try
    {
      GilStorage.InsertContestReceipt(item.ItemId, item.IsHq, item.RetainerName,
        flag?.Reason ?? item.Result.ToString(),
        proposal.ToString(), verdict, held ? "Hold" : dismissed ? "" : action.ToString(),
        flag?.CreatedAt ?? 0,
        listingPrice, cheapest,
        saleCount: ev?.SaleCount,
        latestSaleAt: ev is { LatestSaleUnix: > 0 } l ? l.LatestSaleUnix : null,
        doubtBranch: doubtKey);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Standing] Contest receipt not booked for {item.ItemId}: {ex.Message}");
    }
  }

  /// <summary>Records the player's exit ruling signal for a routed bag item (deduplicated per session).</summary>
  internal void RecordRoutedSignal(RoutedItem item, RoutingExit playerExit)
  {
    var routerVerdict = item.Verdict.IsReview ? "Review" : item.Verdict.Exit.ToString();
    var key = (item.ItemId, item.IsHq, $"{routerVerdict}->{playerExit}");
    if (!_signalsRecorded.Add(key)) return;
    item.OverrideRecorded = true;
    try
    {
      GilStorage.InsertRoutingOverride(item.ItemId, item.IsHq, item.Ilvl,
        routerVerdict, item.Verdict.Reason, playerExit.ToString());
      if (routerVerdict != playerExit.ToString())
        GilStorage.MarkRoutingReceiptOverridden(item.ItemId, item.IsHq);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Board] Override signal not recorded for {item.ItemId}: {ex.Message}");
    }
  }

  /// <summary>Records the player's standing action ruling signal (deduplicated per session).</summary>
  internal void RecordStandingSignal(PricingItem item, StandingCall call, StandingAction action, int ilvl)
  {
    var routerVerdict = call.ToString();
    var laneKey = (item.ItemId, item.IsHq, $"{routerVerdict}->{action}");
    if (!_signalsRecorded.Add(laneKey)) return;
    var playerVerdict = action == StandingAction.None ? "KeepListed" : action.ToString();
    try
    {
      GilStorage.InsertRoutingOverride(item.ItemId, item.IsHq,
        ilvl,
        routerVerdict, item.Result.ToString(), playerVerdict);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Board] Standing override not recorded for {item.ItemId}: {ex.Message}");
    }
  }

  /// <summary>Marks a held standing flag as actioned upon completion.</summary>
  internal void MarkFlagActioned(long flagId)
  {
    try { GilStorage.SetStandingFlagStatus(flagId, "actioned"); }
    catch (Exception ex) { Svc.Log.Warning($"[Standing] Flag {flagId} not marked actioned: {ex.Message}"); }
  }

  /// <summary>Marks a held standing flag as dismissed ("Keep Listed").</summary>
  internal void MarkFlagDismissed(long flagId)
  {
    try { GilStorage.SetStandingFlagStatus(flagId, "dismissed"); }
    catch (Exception ex) { Svc.Log.Warning(ex, $"[Standing] Keep Listed flag {flagId} not marked dismissed: {ex.Message}"); }
  }
}
