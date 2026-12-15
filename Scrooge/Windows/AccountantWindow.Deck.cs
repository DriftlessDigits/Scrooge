using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Linq;

using Scrooge.Board;
using Scrooge.Rounds;

namespace Scrooge.Windows;

/// <summary>
/// Derives the single source-of-truth <see cref="DeckState"/> per frame across bag gear,
/// standing listings, gate items, and stage timing. Zero confidence blocking under Principle B.
/// </summary>
internal sealed partial class AccountantWindow
{
  /// <summary>Computes the current deck over freshly built standing rows.</summary>
  public DeckState ComputeDeck() => ComputeDeck(BuildStandingRows());

  private DeckState ComputeDeck(List<InboxRow> standingRows)
  {
    var (listSet, vendSet) = RoutedBellSets();

    var repriceStage = new List<InboxRow>();
    var pullStage = new List<InboxRow>();
    foreach (var r in standingRows)
    {
      if (_stagedKeepListed.Contains(LaneOf(r.Item)))
        continue;
      if (_actions.TryGetValue(r.Item, out var staged))
      {
        if (staged.Action == StandingAction.Reprice)
          repriceStage.Add(r);
        else if (staged.Action is StandingAction.Vendor or StandingAction.Pull or StandingAction.Melt or StandingAction.Gc)
          pullStage.Add(r);
        continue;
      }

      var call = CallClassOf(r.Item);
      if (call == StandingCall.Reprice)
        repriceStage.Add(r);
      else if (call == StandingCall.PullToVendor)
        pullStage.Add(r);
    }

    var meltCount = MeltPileRows().Count;
    var churnSet = ChurnBellSet();
    var gateJoiners = BellGateJoiners();
    var bell = TallyBell(listSet, vendSet, gateJoiners, repriceStage.Count, pullStage.Count);

    var mode = _conductor.Plan.Active ? _conductor.Plan.Mode : RoundMode.FullRound;
    var flaggedStandingCount = standingRows.Count;
    var reconStale = mode == RoundMode.RepriceListings
      ? 0
      : _conductor.Plan.ReLookArmed
        ? ReconFreshness.VariantCount(_cache.BellGateRows, r => (r.ItemId, r.IsHq))
        : ReconFreshness.StaleCount(
          _cache.BellGateRows, r => (r.ItemId, r.IsHq), _cache.ReconBankTimes,
          Plugin.Clock.UnixSeconds(), Plugin.Configuration.ReconFreshHours);

    var effectiveBell = mode == RoundMode.RepriceListings
      ? new BellTally(0, 0, 0, 0, repriceStage.Count, pullStage.Count)
      : bell;
    var effectiveMeltCount = mode == RoundMode.RepriceListings ? 0 : meltCount;
    var effectiveChurnSet = mode == RoundMode.RepriceListings ? [] : churnSet;
    var effectiveCofferCount = mode == RoundMode.RepriceListings ? 0 : _cache.CofferCount;
    var effectiveRider = mode == RoundMode.RepriceListings ? false : Plugin.Configuration.OpenVentureCoffers;

    var estRoundMs = StageRail.PlanMachineMs(
      s => s switch
      {
        RoundStage.BellRun => effectiveBell.Total,
        RoundStage.Desynth => effectiveMeltCount,
        RoundStage.TurnIn => effectiveChurnSet.Count,
        RoundStage.Recon => reconStale,
        _ => 0,
      },
      RoundConductor.RateFor, _cache.ListedNow, mode);

    var ventureSecs = Plugin.Game.SoonestVentureReturnSeconds(Plugin.Clock.UnixSeconds());
    var boardAge = _cache.LastFullScanAt > 0
      ? Plugin.Clock.UnixSeconds() - _cache.LastFullScanAt
      : (long?)null;
    var repinchFloor = TimeSpan.FromHours(Math.Max(1, Plugin.Configuration.RepinchFloorHours));
    var fit = FitCheck.AtPress(estRoundMs, ventureSecs, boardAge, repinchFloor);

    var reviewBand = Plugin.Configuration.RoutingReviewBandPct;
    var bagNeedsEyeCount = mode == RoundMode.RepriceListings
      ? 0
      : _cache.Items.Count(item =>
        !item.Verdict.IsExcluded
        && item.Verdict.Exit is not (RoutingExit.Ban or RoutingExit.Hold)
        && ReviewModel.ClassifyBagEye(
            item.Verdict, item.Doors, ReviewModel.PrePickBagExit(item.Verdict, item.Doors), reviewBand).Kind != NeedsEyeKind.None);
    var needsEyeCount = flaggedStandingCount + bagNeedsEyeCount;

    return new DeckState(repriceStage, pullStage, effectiveMeltCount, effectiveChurnSet, effectiveBell,
      effectiveCofferCount, effectiveRider, fit, estRoundMs, _cache.ListedNow, ventureSecs,
      reconStale, needsEyeCount, mode, flaggedStandingCount);
  }

  /// <summary>Non-gear listable gate items not owned by router jurisdiction.</summary>
  public List<ListableItem> BellGateJoiners()
    => _conductor.Hinge.AdmitGate(BellPlan.Join(
      _cache.BellGateRows.Select(r =>
        (r, new BellVariant(r.ItemId, r.IsHq), r.RouteTag.Verdict is RouteTagMap.Verdict.GateDesynth or RouteTagMap.Verdict.GateGc)),
      _cache.RouterJurisdiction));

  /// <summary>All bag gear items routed to List or Vendor with zero confidence blocking.</summary>
  public (List<RoutedItem> ListSet, List<RoutedItem> VendSet) RoutedBellSets()
  {
    var listSet = _cache.Items.Where(i => !i.Verdict.IsExcluded && i.Pile == RoutingExit.List).ToList();
    var vendSet = _cache.Items.Where(i => !i.Verdict.IsExcluded && i.Pile == RoutingExit.Vendor).ToList();
    return (_conductor.Hinge.AdmitRouted(listSet), _conductor.Hinge.AdmitRouted(vendSet));
  }

  /// <summary>All bag gear items routed to Desynth with zero confidence blocking.</summary>
  public List<RoutedItem> MeltPileRows()
    => _conductor.Hinge.AdmitMelt(_cache.Items.Where(i => !i.Verdict.IsExcluded && i.Pile == RoutingExit.Desynth).ToList());

  /// <summary>All bag gear items routed to GC Turn-in with zero confidence blocking.</summary>
  public List<RoutedItem> ChurnBellSet()
    => _conductor.Hinge.AdmitChurn(_cache.Items.Where(i => !i.Verdict.IsExcluded && i.Pile == RoutingExit.Gc).ToList());

  private static BellTally TallyBell(List<RoutedItem> listSet, List<RoutedItem> vendSet,
    List<ListableItem> gateJoiners, int repriceRows, int pullRows)
    => new(
      RoutedList: listSet.Count,
      RoutedVendor: vendSet.Count,
      GateList: gateJoiners.Count(r => !r.IsAlwaysVendor),
      GateVendor: gateJoiners.Count(r => r.IsAlwaysVendor),
      Reprice: repriceRows,
      Pull: pullRows);

  /// <summary>Variant keys for the Desynth preview queue.</summary>
  public HashSet<(uint ItemId, bool IsHq)> MeltPileVariants()
    => MeltPileRows().Select(i => (i.ItemId, i.IsHq)).ToHashSet();

  /// <summary>Maps each queued desynth variant to the honest reason for the Desynth preview breakdown header.</summary>
  internal Dictionary<(uint ItemId, bool IsHq), DesynthReason> MeltPileReasons()
  {
    var map = new Dictionary<(uint, bool), DesynthReason>();
    foreach (var r in MeltPileRows())
    {
      var reason = r.Verdict.Exit != RoutingExit.Desynth
        ? DesynthReason.YourCall
        : (r.Verdict.Scores?.MeltGrade ?? MeltGrade.None) == MeltGrade.Skillup
          ? DesynthReason.Skillup
          : DesynthReason.Yield;
      var key = (r.ItemId, r.IsHq);
      if (!map.TryGetValue(key, out var existing) || reason < existing)
        map[key] = reason;
    }
    return map;
  }

  private WaitingTally WaitingWork(DeckState deck)
    => new(
      Unruled: deck.FlaggedStandingCount,
      Staged: _actions.Count);

  private bool _dashboardPrimed;

  private void PrimeForDashboard()
  {
    if (_dashboardPrimed) return;
    _dashboardPrimed = true;
    try { RefreshAll(); }
    catch (Exception ex) { Svc.Log.Error(ex, "[Board] First dashboard refresh failed"); }
  }

  private DeckState DashboardDeck()
  {
    EnsureRoundRestored();
    PrimeForDashboard();

    var deck = ComputeDeck(BuildStandingRows());
    _conductor.PublishDeck(deck);
    return deck;
  }
}
