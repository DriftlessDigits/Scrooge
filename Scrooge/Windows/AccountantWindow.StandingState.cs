using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Linq;

using Scrooge.Board;
using Scrooge.Rounds;

namespace Scrooge.Windows;

/// <summary>
/// Standing-listing state, action staging, contest booking, and Round executor dispatch.
/// </summary>
internal sealed partial class AccountantWindow
{
  private List<PricingItem> _standingItems = [];
  private readonly Dictionary<long, PricingItem> _flagItems = [];
  private Dictionary<PricingItem, StagedVerb> _actions = [];
  private readonly HashSet<(uint ItemId, bool IsHq, string RetainerName)> _stagedKeepListed = [];
  private readonly Dictionary<(uint ItemId, bool IsHq, string Retainer), string> _reAsked = [];

  private static StandingCall CallClassOf(PricingItem item)
    => StandingCalls.ForResult(item.Result);

  private void Answered(PricingItem item)
    => _reAsked.Remove((item.ItemId, item.IsHq, item.RetainerName));

  private IReadOnlyList<ListedLine>? _listedNowSource;
  private HashSet<(uint ItemId, bool IsHq, string Retainer)>? _listedNowCache;

  private List<InboxRow> BuildStandingRows()
  {
    var rows = new List<InboxRow>(_standingItems.Count + _cache.HeldFlags.Count);
    var seenLanes = new HashSet<(uint ItemId, bool IsHq, string Retainer)>();

    // Prefer staged standing items if a retainer ever lists duplicate copies of the same item/HQ.
    foreach (var item in _standingItems.OrderByDescending(i => _actions.ContainsKey(i) ? 1 : 0))
    {
      if (!seenLanes.Add((item.ItemId, item.IsHq, item.RetainerName)))
        continue;
      rows.Add(new InboxRow(item, null));
    }

    var hasRetainerScan = _cache.HasRetainerScan;
    HashSet<(uint ItemId, bool IsHq, string Retainer)>? listedNow = null;
    if (hasRetainerScan)
    {
      var listed = _cache.Listed;
      if (!ReferenceEquals(listed, _listedNowSource) || _listedNowCache is null)
      {
        var set = new HashSet<(uint ItemId, bool IsHq, string Retainer)>(listed.Count);
        foreach (var row in listed)
          set.Add((row.ItemId, row.IsHq, row.Retainer));
        _listedNowSource = listed;
        _listedNowCache = set;
      }
      listedNow = _listedNowCache;
    }

    foreach (var flag in _cache.HeldFlags)
    {
      var lane = (flag.ItemId, flag.IsHq, flag.RetainerName);
      var onMarket = listedNow is not null && listedNow.Contains(lane);
      if (!StandingMemory.IsStandingBoardFlag(flag.Scope, hasRetainerScan, onMarket))
        continue;
      if (!seenLanes.Add(lane))
        continue;
      rows.Add(new InboxRow(SyntheticItem(flag), flag));
    }

    return rows;
  }

  private PricingItem SyntheticItem(StandingFlag flag)
  {
    if (_flagItems.TryGetValue(flag.Id, out var cached)) return cached;

    var item = new PricingItem
    {
      SlotIndex = flag.SlotIndex,
      ItemId = flag.ItemId,
      IsHq = flag.IsHq,
      ItemName = GilTracker.GetItemName(flag.ItemId),
      RetainerName = flag.RetainerName,
      Quantity = 0,
      CurrentListingPrice = flag.OldPrice > 0 ? flag.OldPrice : null,
      MbPrice = flag.FlaggedPrice > 0 ? flag.FlaggedPrice : null,
      VendorPrice = BoardCache.VendorPriceOf(flag.ItemId),
      Result = flag.Reason switch
      {
        "upward_held" or "outlier_warn" or "lane_held" or "crasher_seat" => PricingResult.LaneHeld,
        "cap_blocked" => PricingResult.CapBlocked,
        "below_floor" or "below_minimum" => PricingResult.BelowFloor,
        BoardListings.MeltBeatsAskReason => PricingResult.MeltBeatsAsk,
        _ => PricingResult.NoData,
      },
    };
    _flagItems[flag.Id] = item;
    return item;
  }

  private void PruneFlagItems()
  {
    if (_flagItems.Count == 0) return;
    var open = _cache.HeldFlags.Select(f => f.Id).ToHashSet();
    foreach (var id in _flagItems.Keys.Where(id => !open.Contains(id)).ToList())
    {
      _stagedKeepListed.Remove(LaneOf(_flagItems[id]));
      _actions.Remove(_flagItems[id]);
      _flagItems.Remove(id);
    }
  }

  /// <summary>Stages the bell's standing-listing leg and executes all staged standing actions.</summary>
  public StandingLegResult StageStandingLeg(IReadOnlyList<InboxRow> repriceStage, IReadOnlyList<InboxRow> pullStage)
  {
    foreach (var r in repriceStage)
    {
      if (_actions.ContainsKey(r.Item)) continue;
      _actions[r.Item] = new StagedVerb(StandingAction.Reprice, CallClassOf(r.Item));
      Answered(r.Item);
      RecordStandingSignal(r.Item, CallClassOf(r.Item), StandingAction.Reprice);
    }
    foreach (var r in pullStage)
    {
      if (_actions.ContainsKey(r.Item)) continue;
      _actions[r.Item] = new StagedVerb(StandingAction.Vendor, CallClassOf(r.Item));
      Answered(r.Item);
      RecordStandingSignal(r.Item, CallClassOf(r.Item), StandingAction.Vendor);
    }
    return ExecuteStandingBatch();
  }

  private void BookContestVerdict(PricingItem item, StandingAction action, bool dismissed = false, bool held = false)
  {
    var lane = LaneOf(item);
    var flag = _cache.HeldFlags.FirstOrDefault(
      f => (f.ItemId, f.IsHq, f.RetainerName) == lane);
    var listedDoubt = _cache.ListedDoubtFor(item.ItemId, item.IsHq, item.RetainerName);
    _signals.BookContestVerdict(item, action, flag, listedDoubt, dismissed, held);
  }

  /// <summary>Records the player's exit ruling signal for telemetry/dated history (never mutates future routing).</summary>
  public void RecordRoutedSignal(RoutedItem item, RoutingExit playerExit)
    => _signals.RecordRoutedSignal(item, playerExit);

  private void RecordStandingSignal(PricingItem item, StandingCall call, StandingAction action)
    => _signals.RecordStandingSignal(item, call, action, _cache.ListedFactsFor(item.ItemId, item.IsHq)?.Ilvl ?? 0);

  /// <summary>Fires the unified Retainers bell run across queued bag items and gate joiners.</summary>
  public void FireBellRun(List<RoutedItem> listSet, List<RoutedItem> vendSet, List<ListableItem> gateJoiners)
  {
    var combined = new List<RoutedItem>(listSet.Count + vendSet.Count);
    combined.AddRange(listSet);
    combined.AddRange(vendSet);
    RunHawkForRouted(combined, gateJoiners);
  }

  private void RunHawkForRouted(List<RoutedItem> rows, List<ListableItem>? gateJoiners = null)
  {
    var hawkItems = new List<ListableItem>();
    foreach (var item in rows.Where(i => i.Pile is RoutingExit.List or RoutingExit.Vendor))
    {
      hawkItems.Add(new ListableItem
      {
        ItemId = item.ItemId,
        Name = item.Name,
        Quantity = item.Quantity,
        IsHq = item.IsHq,
        Selected = item.Pile == RoutingExit.List,
        IsAlwaysVendor = Plugin.Configuration.AlwaysVendorItemIds.Contains(
          ItemVariant.Encode(item.ItemId, item.IsHq)),
        RoutedVendor = item.Pile == RoutingExit.Vendor,
        Container = (uint)item.Container,
        SlotIndex = item.SlotIndex,
        LastSalePrice = item.LastSalePrice,
      });
    }
    foreach (var g in gateJoiners ?? [])
    {
      g.Selected = !g.IsAlwaysVendor;
      hawkItems.Add(g);
    }
    if (hawkItems.Count == 0)
    {
      Svc.Chat.PrintError("[Scrooge] Nothing to list or vendor at the retainer bell.");
      return;
    }
    Plugin.Actor.StartBellRun(hawkItems);
  }

  /// <summary>Hands queued GC turn-in rows to the GC turn-in orchestrator.</summary>
  public bool ExecuteChurn(List<RoutedItem> rows)
  {
    var churnItems = rows
      .Select(i => new GcTurnInItem(i.ItemId, i.IsHq, i.Name, GcSeals.For(i.ItemId) ?? 0))
      .Where(i => i.SealReward > 0)
      .OrderByDescending(i => i.SealReward)
      .ToList();
    var skipped = rows.Count - churnItems.Count;
    if (skipped > 0)
      Svc.Chat.Print($"[Scrooge] Turn-in: skipped {skipped} {(skipped == 1 ? "item" : "items")} with no resolvable seal value - {(skipped == 1 ? "it stays" : "they stay")} in your bags.");
    if (churnItems.Count == 0) return false;
    foreach (var item in rows)
      RecordRoutedSignal(item, RoutingExit.Gc);
    Plugin.Actor.StartTurnIn(churnItems, plannedFits: null);
    return true;
  }

  private StandingLegResult ExecuteStandingBatch()
  {
    var batch = _actions.ToDictionary(a => a.Key, a => a.Value.Action);
    if (batch.Count == 0) return StandingLegResult.NothingToRun;
    if (!Plugin.Actor.StartStandingBatch(batch))
      return StandingLegResult.Refused(Plugin.Actor.StandingBatchRefusalReason() ?? "the standing batch could not start");
    foreach (var (item, action) in batch)
      BookContestVerdict(item, action);
    foreach (var item in batch.Keys)
      _actions.Remove(item);
    return StandingLegResult.Started;
  }

  /// <summary>Standing Pull &amp; Vendor (plus explicit pull-staged) rows that ride the pinch.</summary>
  internal List<(PricingItem Item, bool PlayerResolved)> PullVendorRiderCandidates()
  {
    var rows = new List<(PricingItem, bool)>();
    foreach (var row in BuildStandingRows())
    {
      if (_stagedKeepListed.Contains(LaneOf(row.Item))) continue;
      var ruled = _actions.TryGetValue(row.Item, out var staged)
        && staged.Action is StandingAction.Vendor or StandingAction.Pull or StandingAction.Melt or StandingAction.Gc;
      if (!ruled && CallClassOf(row.Item) != StandingCall.PullToVendor) continue;
      row.Item.QueuedAction = ruled ? staged.Action : StandingAction.None;
      rows.Add((row.Item, ruled));
    }
    return rows;
  }

  /// <summary>Stores this run's standing-listing items and carries/re-asks staged verbs by lane identity.</summary>
  internal void SetRun(RunData run)
  {
    _stagedKeepListed.Clear();
    var callsNow = new Dictionary<(uint, bool, string), StandingCall>();
    foreach (var item in run.StandingItems)
      callsNow[LaneOf(item)] = CallClassOf(item);

    var stagedByLane = _actions
      .OrderBy(kv => (int)kv.Key.Result).ThenBy(kv => kv.Key.SlotIndex)
      .GroupBy(kv => LaneOf(kv.Key))
      .ToDictionary(g => g.Key, g => g.First().Value);

    var entries = new List<StandingReAsk.Staged<PricingItem, (uint, bool, string)>>();
    foreach (var item in run.StandingItems)
      if (stagedByLane.TryGetValue(LaneOf(item), out var verb))
        entries.Add(new(item, LaneOf(item), verb, IsContest: false));

    var (carriedRows, withdrawn) = StandingReAsk.Represent(entries, callsNow);

    _standingItems = run.StandingItems;

    var carried = new Dictionary<PricingItem, StagedVerb>();
    foreach (var (row, lane, verb) in carriedRows)
    {
      carried[row] = verb;
      _reAsked.Remove(lane);
    }

    foreach (var (lane, note) in withdrawn)
      _reAsked[lane] = note;

    _actions = carried;
  }

  private static (uint ItemId, bool IsHq, string RetainerName) LaneOf(PricingItem item)
    => (item.ItemId, item.IsHq, item.RetainerName);

  /// <summary>Retires a standing row upon completion and closes any matching held flags.</summary>
  internal void RemoveItem(PricingItem item)
  {
    _standingItems.Remove(item);
    _actions.Remove(item);
    _stagedKeepListed.Remove(LaneOf(item));
    foreach (var flag in _cache.HeldFlags.Where(f => f.ItemId == item.ItemId && f.IsHq == item.IsHq && f.RetainerName == item.RetainerName))
      _signals.MarkFlagActioned(flag.Id);
    RefreshHeldFlags();
  }
}
