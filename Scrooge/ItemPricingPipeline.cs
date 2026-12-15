using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using Scrooge.Windows;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Orchestrates a single pricing pass over one item: reads the sell panel, snapshots
/// inputs, delegates the pure decision to <see cref="PricingPass.Decide"/>, carries out
/// the resulting <see cref="PricingVerdict"/> in <see cref="ApplyVerdict"/>, and runs
/// <see cref="PricingPassEnding"/> in a <c>finally</c> block.
///
/// <para>Panel interactions live on <see cref="RetainerPanelActions"/>, board-read
/// awaiting lives on <see cref="BoardReadLadder"/> (<see cref="Board"/>), pure phrasing
/// lives in <see cref="PricingVoice"/>, and post-pass accounting lives in
/// <see cref="PricingPassEnding"/>.</para>
/// </summary>
internal sealed class ItemPricingPipeline : IDisposable
{
  private readonly MarketBoardHandler _mbHandler;

  /// <summary>The ask-and-wait-for-the-board chain. Owns the enqueue, not the decision.</summary>
  internal BoardReadLadder Board { get; }

  // Transient single-item pricing request for the runless Post'n'Pinch hotkey path.
  private PricingItem? _hotkeyItem;
  private int _hotkeyPanelMissingTicks;

  /// <summary>The item currently being priced: the active run's item, or the transient Post'n'Pinch item.</summary>
  internal PricingItem? ActiveItem => Plugin.CurrentRun?.CurrentItem ?? _hotkeyItem;

  /// <summary>Starts a fresh transient pricing request for a runless Post'n'Pinch hotkey pass.</summary>
  internal void BeginHotkeyItem()
  {
    _hotkeyItem = new PricingItem();
    _hotkeyPanelMissingTicks = 0;
  }

  // Per-run price cache on RunData, keyed by RawName (including the HQ marker so NQ and HQ
  // never collide). Null outside an active run so Post'n'Pinch always queries the board fresh.
  private Dictionary<string, int?>? _cachedPrices => Plugin.CurrentRun?.CachedPrices;

  /// <summary>
  /// Veto seam asked once per cached post whether fresh board data exists for the variant.
  /// Returns null by default because opening RetainerSell without Compare Prices emits no
  /// market-board traffic; keeps arbitration in <see cref="CachedPostVeto"/> ready if a
  /// passive/community fresh-board provider (<see cref="PassReads.FreshBoard"/>) is supplied.
  /// </summary>
  internal Func<uint, bool, FreshBoardRead?> FreshBoardProvider { get; set; }
    = static (_, _) => null;

  internal ItemPricingPipeline(TaskManager taskManager, Func<int, int> applyJitter)
  {
    _applyJitter = applyJitter;
    _mbHandler = new MarketBoardHandler();
    _mbHandler.NewPriceReceived += OnNewPriceReceived;
    Board = BoardOn(taskManager);
  }

  private readonly Func<int, int> _applyJitter;

  /// <summary>
  /// Builds a <see cref="BoardReadLadder"/> scheduled onto the caller's
  /// <paramref name="taskManager"/> while sharing this pipeline's handler and run cache.
  /// Orchestrators running their own task manager must use this instead of
  /// <see cref="Board"/> so board reads serialize ahead of <see cref="SetNewPrice"/>
  /// on the same queue.
  /// </summary>
  internal BoardReadLadder BoardOn(TaskManager taskManager)
    => new(taskManager, _applyJitter, _mbHandler, () => ActiveItem, () => _cachedPrices);

  public void Dispose()
  {
    _mbHandler.NewPriceReceived -= OnNewPriceReceived;
    _mbHandler.Dispose();
  }

  /// <summary>Clears per-item and per-run state. Called at the start of each run.</summary>
  internal void ClearState()
  {
    _hotkeyItem = null;
    _hotkeyPanelMissingTicks = 0;

    // Prefetch community history for open lane_held items so fallback data is warm in this session.
    try { UniversalisHistory.Prefetch(GilStorage.GetOpenLaneHeldItemIds()); }
    catch (Exception ex) { Svc.Log.Debug($"[UniversalisHistory] prefetch skipped: {ex.Message}"); }
  }

  /// <summary>
  /// Clears the active run's cached price lookup table. Called when price floor
  /// settings change so cached prices bought under old guards are invalidated.
  /// </summary>
  internal void ClearCachedPrices()
  {
    Plugin.CurrentRun?.CachedPrices.Clear();
  }

  /// <summary>
  /// The cheap price guard as it stands RIGHT NOW, for one item - the operand
  /// <see cref="CachedPostGate"/> re-checks a banked price against.
  ///
  /// <para>Resolved from exactly the sources <see cref="SetNewPrice"/> resolves it
  /// from (the floor mode over the item's Lumina vendor price, and the configured
  /// minimum, read through <see cref="LivePricingSettings.Read"/>), because a re-check that consulted a second definition of "the floor"
  /// would be a second thing to get wrong. It is arithmetic - no server is asked,
  /// which is what makes re-asking it at post time free. The law itself is
  /// <see cref="PriceFloor.Effective"/>, the one place both floor rules are read.</para>
  /// </summary>
  internal static PostGuards GuardsNow(uint itemId)
    => new(LivePricingSettings.Read(itemId).Floor(ItemCatalog.VendorPrice(itemId)).Floor);

  /// <summary>
  /// Lane pricing evidence source: prefers the banked multi-month sale-history ring in
  /// <see cref="GilStorage.ReadSaleHistory"/> and falls back softly to the live packet in
  /// <see cref="MarketBoardHandler"/> when storage is empty or unreadable.
  /// </summary>
  private List<LaneSale> ReadLaneEvidence(uint itemId)
  {
    try
    {
      var ring = GilStorage.ReadSaleHistory(itemId);
      if (ring.Count > 0)
        return ring.Select(r => new LaneSale(r.UnitPrice, r.SaleTime, r.IsHq)).ToList();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, $"[Lane] Tape read failed for item {itemId} — pricing off the live packet instead");
    }

    return _mbHandler.GetLaneSales(itemId);
  }

  /// <summary>
  /// Executes one pricing pass for the active sell panel: captures inputs into a
  /// <see cref="PricingSnapshot"/>, obtains a <see cref="PricingVerdict"/> through
  /// <c>Plugin.PricingRecorder</c>, applies it via <see cref="ApplyVerdict"/>, and runs
  /// <see cref="PricingPassEnding"/> in <c>finally</c>.
  /// </summary>
  internal unsafe bool? SetNewPrice()
  {
    var currentItem = ActiveItem;
    ItemPayload? itemPayload = null;
    var listingQuantity = 1;
    // Hoisted so PricingPassEnding skips listing value booking and flag self-heal on refused cached posts.
    var cachedRefused = false;
    // Hoisted so PricingPassEnding skips flag self-heal whenever the pass threw.
    var crashed = false;
    // True when the sell panel wasn't ready on this tick so TaskManager will retry;
    // avoid clearing the captured board or _hotkeyItem before the retry runs.
    var retryingPanel = false;
    // Captured once at entry because a Recon exception aborts the live run before finally
    // executes, and re-reading Plugin.CurrentRun afterwards would return null.
    var mode = Plugin.CurrentRun?.Mode;
    var isReconRun = mode == RunMode.Recon;
    var isHawkRun = mode == RunMode.Hawk;

    try
    {
      if (currentItem?.Result == PricingResult.Skipped)
        return true;

      LiveActor.CloseItemSearchResult();

      if (!LiveGame.TryGetReadySellPanel(out var retainerSell))
      {
        if (mode is null && ++_hotkeyPanelMissingTicks >= 5)
        {
          _hotkeyItem = null;
          _mbHandler.ClearHistory();
          _hotkeyPanelMissingTicks = 0;
          Svc.Log.Debug("[PostPinch] Sell panel closed before pricing - cancelled cleanly.");
          return true;
        }
        retryingPanel = true;
        return false;
      }
      _hotkeyPanelMissingTicks = 0;

      var itemName = RetainerPanelActions.PopulateItemFromAddon(
        retainerSell, currentItem, listingFromBags: mode != RunMode.Pinch, out itemPayload, out listingQuantity);

      // Always populate 14-day history stats for triage context
      // Must run after PopulateItemFromAddon which sets ItemId
      if (currentItem != null)
        _mbHandler.PopulateHistoryStats(currentItem);

      var snapshot = Snapshot(retainerSell, currentItem, itemName, itemPayload, mode);
      var verdict = Plugin.PricingRecorder.Decide(snapshot);
      cachedRefused = verdict.CachedRefused;
      ApplyVerdict(currentItem, snapshot.CleanName, verdict);
      return true;
    }
    catch (Exception ex)
    {
      crashed = true;

      // Always fail closed on exceptions by cancelling the sell panel before TaskManager
      // advances to the next task, preventing subsequent clicks from confirming an
      // unpriced or game-suggested ask.
      Plugin.Actor.CancelPanelAfterThrow();

      Svc.Log.Error(ex, "[Pricing] SetNewPrice threw - the sell panel was cancelled");
      if (Plugin.Configuration.ShowErrorsInChat)
        Svc.Chat.PrintError($"[Scrooge] Pricing failed on this item: {ex.Message}");

      if (isReconRun)
      {
        // Recon is already marked active/ended at stage dispatch; abort and return null
        // so TaskManager drops remaining recon tasks rather than advancing with incomplete boards.
        Plugin.PinchHost.AbortReconRun($"the pricing pass threw on an item: {ex.Message}");
        return null;
      }

      // Hawk and Pinch continue past a single bad item; mark Skipped so accounting books
      // no gil and self-heal leaves flags open.
      if (currentItem != null) currentItem.Result = PricingResult.Skipped;
      return true;
    }
    finally
    {
      if (!retryingPanel)
      {
        // Pass entry-captured mode and outcomes explicitly so PricingPassEnding runs
        // identically across normal, refused, and exception paths.
        PricingPassEnding.Run(new PricingPassOperands(
          Result: currentItem?.Result ?? PricingResult.Pending,
          Item: mode is not null ? currentItem : null,
          ItemPayload: itemPayload,
          ListingQuantity: listingQuantity,
          IsReconRun: isReconRun,
          IsHawkRun: isHawkRun,
          CachedRefused: cachedRefused,
          Crashed: crashed,
          MbHandler: _mbHandler));

        _hotkeyItem = null;
        _hotkeyPanelMissingTicks = 0;
      }
    }
  }

  /// <summary>
  /// THE SNAPSHOT: everything the decision reads, taken at the door after the panel read
  /// and the history stats. The item goes in as a detached copy; the reads that only some
  /// paths make go in as lookups over the live sources (<see cref="LiveReads"/>), asked
  /// when the decision asks them.
  /// </summary>
  private unsafe PricingSnapshot Snapshot(
    AddonRetainerSell* panel, PricingItem? item, string itemName, ItemPayload? payload, RunMode? mode)
    => new()
    {
      Mode = mode,
      RawName = itemName,
      CleanName = Communicator.CleanItemName(itemName, out _),
      Panel = payload is null ? null : new PanelIdentity(payload.ItemId, payload.IsHQ),
      PanelAsk = LiveGame.ReadAskingPrice(panel),
      Item = item?.Copy(),
      HotKeyPrice = null,
      Settings = LivePricingSettings.Read(item?.ItemId ?? 0),
      BannedItemIds = Plugin.Configuration.BannedItemIds,
      BoardTotal = _mbHandler.BoardTotal,
      RoundRunId = Plugin.Accountant.RoundRunId,
      Clock = Plugin.Clock,
      Reads = LiveReads(),
    };

#if DEBUG
  /// <summary>
  /// Builds a <see cref="PricingSnapshot"/> from a recorded pass for replay: window
  /// observations come from the record while settings, ban list, clock, and
  /// <see cref="LiveReads"/> come from the active replay-wired sources. Debug-only.
  /// </summary>
  internal PricingSnapshot ReplaySnapshot(Replaying.RecordedPass pass) => new()
  {
    Mode = pass.Mode,
    RawName = pass.RawName,
    CleanName = pass.CleanName,
    Panel = pass.Panel,
    PanelAsk = pass.PanelAsk,
    Item = pass.Item?.Copy(),
    HotKeyPrice = pass.HotKeyPrice,
    Settings = LivePricingSettings.Read(pass.Item?.ItemId ?? 0),
    BannedItemIds = Plugin.Configuration.BannedItemIds,
    BoardTotal = pass.BoardTotal,
    RoundRunId = pass.RoundRunId,
    Clock = Plugin.Clock,
    Reads = LiveReads(),
  };

  /// <summary>A recorded board record fed to this pipeline's board feed (see <see cref="MarketBoardHandler.ReplayFeed"/>). Debug-only.</summary>
  internal void ReplayBoard(Recording.CapsuleRecord record) => _mbHandler.ReplayFeed(record);

  /// <summary>
  /// Completes an incomplete recorded board from the search-list proxy before replaying
  /// <see cref="PricingPass.Decide"/>, matching live <see cref="BoardReadLadder"/>
  /// window completion. Debug-only.
  /// </summary>
  internal void ReplayBoardLadder(PricingItem item)
  {
    // The ladder's own test for "the board answered", on the item as recorded.
    if (BoardReadLadder.MbResponded(item) && !_mbHandler.CurrentBoardComplete)
      _mbHandler.TryCompleteFromProxy(item.ItemId);
  }

  /// <summary>
  /// Replays a recorded pass end-to-end (<see cref="ReplayBoardLadder"/>, decision,
  /// <see cref="ApplyVerdict"/>, and <see cref="PricingPassEnding"/>), suppressing chat
  /// prints and returning any non-gap exception instead of swallowing it. Debug-only.
  /// </summary>
  internal (PricingVerdict? Verdict, Exception? Threw) ReplayPass(Replaying.RecordedPass pass)
  {
    var item = pass.Item;
    var mode = pass.Mode;
    var itemPayload = Communicator.RawItemNameToItemPayload(pass.RawName);
    var listingQuantity = item?.Quantity ?? 1;
    var cachedRefused = false;
    var crashed = false;
    PricingVerdict? verdict = null;
    Exception? threw = null;
    try
    {
      if (item != null) ReplayBoardLadder(item);
      verdict = Plugin.PricingRecorder.Decide(ReplaySnapshot(pass));
      cachedRefused = verdict.CachedRefused;
      ApplyVerdict(item, pass.CleanName, verdict with { Effects = verdict.Effects.Where(e => e is not ChatPrint).ToList() });
    }
    catch (Replaying.ReplayGapException)
    {
      throw;
    }
    catch (Exception ex)
    {
      crashed = true;
      threw = ex;
      Plugin.Actor.CancelPanelAfterThrow();
      if (item != null) item.Result = PricingResult.Skipped;
    }
    finally
    {
      PricingPassEnding.Run(new PricingPassOperands(
        Result: item?.Result ?? PricingResult.Pending,
        Item: mode is not null ? item : null,
        ItemPayload: itemPayload,
        ListingQuantity: listingQuantity,
        IsReconRun: mode == RunMode.Recon,
        IsHawkRun: mode == RunMode.Hawk,
        CachedRefused: cachedRefused,
        Crashed: crashed,
        MbHandler: _mbHandler));
      _hotkeyItem = null;
    }
    return (verdict, threw);
  }

  /// <summary>The board feed's state in a sentence, for a replayed pass that did not match. Debug-only.</summary>
  internal string ReplayBoardState()
    => $"item {_mbHandler.BoardItemId}, {_mbHandler.CurrentBoardDepth} rows of {(_mbHandler.BoardTotal?.ToString() ?? "an unknown total")}{(_mbHandler.CurrentBoardComplete ? ", complete" : ", incomplete")}";
#endif

  /// <summary>The path-dependent reads, over the live sources the pass always read.</summary>
  private PassReads LiveReads() => new()
  {
    Tape = ReadLaneEvidence,
    Board = _mbHandler.GetBoard,
    // A miss queues the fetch (UniversalisHistory.TryGet), which is why the decision asks
    // this only when the local lane is too thin.
    Community = UniversalisHistory.TryGet,
    FallbackVelocity = (itemId, isHq) =>
      _mbHandler.GetPacketVelocityPerDay(itemId) ?? UniversalisStats.TryGet(itemId, isHq)?.Velocity,
    OwnLastSale = OwnLastSale,
    // The undercut's style comes from the snapshot's settings; only its dice are live -
    // the one Plugin.Dice the board feed rolls, so the rolls and their order are the feed's.
    Dice = Plugin.Dice,
    FreshBoard = FreshBoardProvider,
  };

  /// <summary>
  /// Returns the player's own last sale of an item, or null. Fails soft with a Warning
  /// log if storage is unavailable so the fallback skips cleanly.
  /// </summary>
  private static (int Price, long Timestamp)? OwnLastSale(uint itemId, bool isHq)
  {
    try
    {
      return GilStorage.GetLastSalePriceWithTime(itemId, isHq);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, $"[Lane] Own-sale read failed for item {itemId} — no own-sale fallback this pass");
      return null;
    }
  }

  /// <summary>
  /// THE APPLY: carries a verdict out, and decides nothing. In order: the item as the
  /// pricing half left it, the adopted receipt id, the decision receipt (grading first),
  /// every effect in the verdict's order, the item as the pass leaves it, and the panel's
  /// close. Each storage write keeps its own catch, so no one of them can cost the pass.
  /// </summary>
  private void ApplyVerdict(
    PricingItem? item, string cleanName, PricingVerdict verdict)
  {
    if (item != null)
    {
      Landing(verdict.Priced).LandOn(item);
      if (verdict.AdoptedReceiptId is long adopted)
        item.ReceiptId = adopted;
    }

    if (verdict.Receipt is { } receipt)
      WriteReceipt(Owner(item, receipt), receipt);

    foreach (var effect in verdict.Effects)
      Carry(item, cleanName, effect);

    if (item != null)
      Landing(verdict.Final).LandOn(item);

    // Inside the pass's one call the panel cannot have gone, so a missing one is a bug:
    // said loudly, and the pass's catch cancels whatever stands open.
    if (!Plugin.Actor.ClosePanel(verdict.Close == PanelClose.Confirm))
      throw new InvalidOperationException("The sell panel was gone when the pricing pass closed it.");
  }

  /// <summary>A verdict for an item always says what lands on it; one that does not is a bug, said loudly.</summary>
  private static ItemLanding Landing(ItemLanding? landing)
    => landing ?? throw new InvalidOperationException("A pricing verdict for an item named nothing to land on it.");

  /// <summary>The item a receipt or an effect lands on; one on a pass with no item is a bug, said loudly.</summary>
  private static PricingItem Owner(PricingItem? item, object landing)
    => item ?? throw new InvalidOperationException($"An item's write on a pass with no item: {landing}");

  /// <summary>Carries out one effect.</summary>
  private void Carry(PricingItem? item, string cleanName, PassEffect effect)
  {
    switch (effect)
    {
      case PluginLogLine { Level: PassLogLevel.Debug } line:
        Svc.Log.Debug(line.Text);
        break;
      case PluginLogLine { Level: PassLogLevel.Warning } line:
        Svc.Log.Warning(line.Text);
        break;
      case RunLogRow row:
        if (Plugin.CurrentRun != null)
          Plugin.RunLog?.AddEntry(row.Outcome, row.Name, row.Line, row.Hover, item?.ItemId ?? 0, item?.IsHq ?? false);
        break;
      case ChatPrint chat:
        Communicator.Print(chat.Line);
        break;
      case CounterBump { Counter: PassCounter.Adjusted }:
        if (Plugin.CurrentRun != null)
          Plugin.RunLog?.IncrementAdjusted();
        break;
      case CounterBump { Counter: PassCounter.Held }:
        if (Plugin.CurrentRun != null)
          Plugin.RunLog?.IncrementHeld();
        break;
      case FlagRaise flag:
        RaiseFlag(Owner(item, flag), flag);
        break;
      case PriceCacheEntry entry:
        // First-write-wins keyed by RawName (distinct per HQ flag); stores the uncapped
        // lane target so other retainers evaluate against the lane and apply their own raise caps.
        _cachedPrices?.TryAdd(entry.Key, entry.Price);
        break;
      case AskWrite write:
        if (!Plugin.Actor.WriteAsk(write.Ask))
          throw new InvalidOperationException("The sell panel was gone when the pricing pass wrote its ask.");
        break;
      case LookBank look:
        BankLook(Owner(item, look), cleanName, look);
        break;
      default:
        throw new InvalidOperationException($"A pricing effect the apply side cannot carry: {effect}");
    }
  }

  /// <summary>
  /// Persists the decision receipt after grading prior open receipts against current
  /// board/sale evidence (grading must run before insert so the new receipt is not matched
  /// as newest). Grading failures are caught separately so they never abort receipt writes.
  /// </summary>
  private static void WriteReceipt(PricingItem item, ReceiptWrite receipt)
  {
    try
    {
      try
      {
        GilStorage.GradeReceiptsOnRecurrence(
          receipt.ItemId, receipt.IsHq, receipt.RetainerName, receipt.GradeSettles, receipt.GradeForeignAsks);
      }
      catch (Exception gex)
      {
        Svc.Log.Debug($"[Receipt] Grading pass skipped for {receipt.ItemId}: {gex.Message}");
      }

      item.ReceiptId = GilStorage.InsertDecisionReceipt(
        receipt.ItemId, receipt.IsHq, receipt.RetainerName,
        GilTracker.GetItemCategory(receipt.ItemId),
        receipt.ArmId, receipt.Coordinates, receipt.Outcome, receipt.Evidence,
        decidedPrice: receipt.DecidedPrice,
        undercutPosture: receipt.UndercutPosture);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Receipt] Failed to write decision receipt: {ex.Message}");
    }
  }

  /// <summary>
  /// Raises one standing flag: the reason joins the item's raised set first (the pass-end
  /// self-heal keeps a flag whose rule fired, so the raise and the heal stay one
  /// mechanism), then the row is upserted. A failed upsert warns.
  /// </summary>
  private static void RaiseFlag(PricingItem item, FlagRaise flag)
  {
    item.RaisedFlagReasons.Add(flag.Reason);
    try
    {
      GilStorage.UpsertStandingFlag(flag.ItemId, flag.IsHq, flag.RetainerName, flag.SlotIndex,
        flag.Reason, flag.Detail, flag.OldPrice, flag.FlaggedPrice,
        flag.Evidence, flag.MinHistorySamples, scope: flag.Scope);
    }
    catch (Exception ex)
    {
      // The reason in the warning's own spelling: lane_held -> "lane-held", crasher_seat -> "crasher-seat".
      Svc.Log.Warning($"[Standing] Failed to persist {flag.Reason.Replace('_', '-')} flag: {ex.Message}");
    }
  }

  /// <summary>
  /// Banks recon's Look against the receipt this pass wrote (the item's receipt id as the
  /// write left it). The bank is the pass's product, so a failure is a warning rather
  /// than a debug line - but it never takes the run down: the item stays stale and the
  /// next recon walks it again.
  /// </summary>
  private static void BankLook(PricingItem item, string cleanName, LookBank look)
  {
    try
    {
      GilStorage.UpsertDecisionCache(
        look.ItemId, look.IsHq, look.Price, look.Outcome, look.Evidence,
        item.ReceiptId, look.RunId, look.BankedAt);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Recon] Failed to bank the decision for {cleanName}: {ex.Message}");
    }
  }

  private void OnNewPriceReceived(object? sender, NewPriceEventArgs e)
  {
    Svc.Log.Debug($"New price received: {e.NewPrice}");

    var item = ActiveItem;
    if (item != null)
    {
      item.MbPrice = _mbHandler.LastCheckedPrice > 0 ? _mbHandler.LastCheckedPrice : null;

      if (e.NewPrice > 0)
      {
        item.FinalPrice = e.NewPrice;
      }
      // -2 is the unified below-floor sentinel from MarketBoardHandler; -3 is a legacy below-minimum alias.
      else if (e.NewPrice is -2 or -3)
        item.Result = PricingResult.BelowFloor;
      else
        item.Result = PricingResult.NoData;
    }
  }
}
