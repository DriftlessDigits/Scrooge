using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Unified board-read task chain for every price-deciding path (pinch, bell, standing
/// reprice, and runless Post'n'Pinch via <see cref="ActiveItem"/>): delays, opens
/// Compare Prices, and polls await windows until the full board arrives.
///
/// <para>Waiting for the full board gives lane pricing accurate depth context (competitor
/// counts, crasher walls, and spread) instead of cutting off at page 1. Responsive items
/// complete on window 0; slow boards escalate through 3s/5s/10s retry windows and check the
/// client search proxy.</para>
///
/// <para>All callers share <see cref="EnqueueBoardRead(Labels)"/> and
/// <see cref="InsertBoardRead"/>, varying only their <see cref="Labels"/> for task logging.</para>
/// </summary>
internal sealed class BoardReadLadder
{
  private readonly TaskManager _taskManager;
  private readonly Func<int, int> _applyJitter;
  private readonly MarketBoardHandler _mbHandler;
  private readonly Func<PricingItem?> _activeItemAccessor;
  private readonly Func<Dictionary<string, int?>?> _cachedPricesAccessor;

  /// <summary>The item currently under pricing (active run item, or transient Post'n'Pinch item).</summary>
  private PricingItem? ActiveItem => _activeItemAccessor();

  /// <summary>
  /// The per-run price cache, resolved through the pipeline that owns it (null outside
  /// a run so runless <c>Post'n'Pinch</c> always reads the board fresh). Reached through
  /// a delegate rather than copied because which dictionary is live changes with the run,
  /// and two readers of "the cache" disagreeing about which one is live is the bug the
  /// accessor exists to prevent.
  /// </summary>
  private Dictionary<string, int?>? CachedPrices => _cachedPricesAccessor();

  internal BoardReadLadder(
    TaskManager taskManager, Func<int, int> applyJitter, MarketBoardHandler mbHandler,
    Func<PricingItem?> activeItemAccessor, Func<Dictionary<string, int?>?> cachedPricesAccessor)
  {
    _taskManager = taskManager;
    _applyJitter = applyJitter;
    _mbHandler = mbHandler;
    _activeItemAccessor = activeItemAccessor;
    _cachedPricesAccessor = cachedPricesAccessor;
  }

  /// <summary>Last retry window index (0 = initial + 3 retries = windows 0..3).</summary>
  internal const int MbLastWindow = 3;

  /// <summary>
  /// Task names for the delay, compare, and await steps of one caller. Exact naming is
  /// preserved for stuck-queue diagnostics in logs.
  /// </summary>
  internal readonly record struct Labels(string Delay, string Compare, string AwaitPrefix)
  {
    /// <summary>The orchestrators' naming: run tag + item name.</summary>
    internal static Labels ForRun(string runTag, string itemName)
      => new($"{runTag}DelayMB_{itemName}", $"{runTag}ComparePrice_{itemName}", $"{runTag}AwaitMB_{itemName}");

    /// <summary>The pinch's naming: the item's slot index in the sell list.</summary>
    internal static Labels ForIndex(int index)
      => new($"DelayMB{index}", $"ClickComparePrice{index}", $"AwaitMB{index}");

    internal string Await(int window) => $"{AwaitPrefix}_{window}";
  }

  /// <summary>Appends the whole chain to the back of the queue, named by run tag.</summary>
  internal void EnqueueBoardRead(string runTag, string itemName)
    => EnqueueBoardRead(Labels.ForRun(runTag, itemName));

  /// <summary>Appends the whole chain to the back of the queue.</summary>
  internal void EnqueueBoardRead(Labels labels)
  {
    _taskManager.Enqueue(DelayMarketBoard, labels.Delay);
    _taskManager.Enqueue(ClickComparePrice, labels.Compare);
    for (int w = 0; w <= MbLastWindow; w++)
    {
      var window = w;
      _taskManager.Enqueue(() => AwaitMarketBoardWindow(window), labels.Await(window));
    }
  }

  /// <summary>
  /// The same chain, pushed to the FRONT of the queue. Insert prepends, so the steps go
  /// in reverse and come out in the order <see cref="EnqueueBoardRead(Labels)"/> lays
  /// them: DelayMB -> ClickComparePrice -> AwaitMB 0..3.
  /// </summary>
  internal void InsertBoardRead(Labels labels)
  {
    for (int w = MbLastWindow; w >= 0; w--)
    {
      var window = w;
      _taskManager.Insert(() => AwaitMarketBoardWindow(window), labels.Await(window));
    }
    _taskManager.Insert(ClickComparePrice, labels.Compare);
    _taskManager.Insert(DelayMarketBoard, labels.Delay);
  }

  /// <summary>
  /// Conditionally adds a delay before opening the MB. If we already have a
  /// cached price for this item, skip the delay (and the MB query entirely).
  /// </summary>
  internal unsafe bool? DelayMarketBoard()
  {
    if (ActiveItem?.Result == PricingResult.Skipped)
      return true;

    if (LiveGame.TryGetReadySellPanel(out var addon))
    {
      var itemName = LiveGame.SellPanelItemName(addon);
      if (CachedPrices is not { } cache || !cache.TryGetValue(itemName, out int? value) || value <= 0)
      {
        // Log the clean item name while looking up the cache by the raw addon string.
        Svc.Log.Debug($"{Communicator.CleanItemName(itemName, out _)} has no cached price (or that price was <= 0), delaying next mb open");
        _taskManager.InsertDelayNext(_applyJitter(Plugin.Configuration.GetMBPricesDelayMS));
      }

      return true;
    }

    return false;
  }

  /// <summary>
  /// Opens the "Compare Prices" MB window - unless we have a cached price,
  /// in which case we skip the MB entirely and use the cache.
  /// </summary>
  internal unsafe bool? ClickComparePrice()
  {
    if (ActiveItem?.Result == PricingResult.Skipped)
      return true;

    if (LiveGame.TryGetReadySellPanel(out var addon))
    {
      var itemName = LiveGame.SellPanelItemName(addon);
      // Stamp ItemId early from the sell panel name so proxy verification works on the
      // first await window (idempotent across retries).
      var currentItem = ActiveItem;
      if (currentItem != null && currentItem.ItemId == 0)
        currentItem.ItemId = Communicator.RawItemNameToItemPayload(itemName)?.ItemId ?? 0;
      if (CachedPrices is { } cache && cache.TryGetValue(itemName, out int? value) && value > 0)
      {
        Svc.Log.Debug($"{itemName}: using cached price");
        // Cache hit skips the MB query entirely - MBHandler never fires and the
        // lane block skips (the item was lane-decided when first priced this run).
        if (currentItem != null)
        {
          currentItem.FinalPrice = value;
          currentItem.FromPriceCache = true;
        }
        return true;
      }
      else
      {
        if (currentItem?.ItemId > 0)
          _mbHandler.ExpectItem(currentItem.ItemId);
        Svc.Log.Debug($"Clicking compare prices");
        LiveActor.OpenComparePrices(addon);
        return true;
      }
    }

    return false;
  }

  /// <summary>Per-window wait budget in ms. Window 0 is the initial keep-open; retries escalate 3s/5s/10s.</summary>
  private static int MbWindowMs(int window) => window switch
  {
    0 => Configuration.MarketBoardKeepOpenMS,
    1 => 3000,
    2 => 5000,
    _ => 10000,
  };

  /// <summary>Whether the board answered this item's pass: a first-pass price, or any result. The pricing check's replay of the arm step asks it too.</summary>
  internal static bool MbResponded(PricingItem item)
    => item.FinalPrice is > 0 || item.Result != PricingResult.Pending;

  /// <summary>
  /// Polls one MB await window. Returns true to advance (response arrived, or
  /// this window's budget elapsed), false to keep waiting this window. On the
  /// first tick of a retry window it re-fires the price request; on the final
  /// window's exhaustion it sets MbTimedOut. Never returns null - a null would
  /// abort the whole task queue.
  /// </summary>
  internal bool? AwaitMarketBoardWindow(int window)
  {
    var item = ActiveItem;
    if (item == null || item.Result == PricingResult.Skipped)
      return true;
    // Wait until both a first-pass response arrives and the captured board matches the
    // proxy total; an unknown total treats as complete so missing proxy data never stalls.
    if (MbResponded(item) && _mbHandler.CurrentBoardComplete)
    {
      // Leave nothing armed behind. A deadline that outlives the read is a live
      // wire for whichever door reuses this item next (the reprice does).
      item.ResetBoardWait();
      return true;
    }

    var now = Plugin.Clock.UtcDateTime();
    if (item.MbAwaitDeadline == DateTime.MinValue)
    {
      // Arm this window based on what is still missing:
      //  - No response at all: re-fire Compare Prices (best effort; no-ops if addon is not ready).
      //  - Responded but incomplete: read missing rows from the client search proxy
      //    without sending additional server requests.
      if (window > 0 && !MbResponded(item))
        ClickComparePrice();
      else if (MbResponded(item) && !_mbHandler.CurrentBoardComplete)
        _mbHandler.TryCompleteFromProxy(item.ItemId);
      item.MbDepthAtArm = _mbHandler.CurrentBoardDepth;
      // Clamp under the task manager's TimeLimitMS so a jittered window never
      // trips AbortOnTimeout.
      var ms = Math.Min(_applyJitter(MbWindowMs(window)), 9500);
      item.MbAwaitDeadline = now.AddMilliseconds(ms);
      return false;
    }

    if (now < item.MbAwaitDeadline)
      return false;

    // A board with zero total listings omits the offerings packet while still sending
    // history. After the retry window confirms history arrived with zero listings, close
    // the wait as an empty board instead of timing out.
    if (!MbResponded(item) && window >= 1 && item.ItemId != 0 && _mbHandler.TryConfirmEmptyBoard(item.ItemId))
    {
      item.ResetBoardWait();
      return true;
    }

    // Window elapsed. A window that made PROGRESS (pages landed since it was
    // armed) re-arms itself instead of advancing - a 45-row board needs four
    // page requests, and burning a fixed window per page would exhaust the
    // budget mid-board. Only a silent window spends its slot.
    if (_mbHandler.CurrentBoardDepth > item.MbDepthAtArm && !_mbHandler.CurrentBoardComplete)
    {
      item.MbAwaitDeadline = DateTime.MinValue;
      return false;
    }

    // Disarm for the next window.
    item.MbAwaitDeadline = DateTime.MinValue;
    item.MbAttempts = window + 1;
    if (window >= MbLastWindow)
    {
      // Exhaustion splits two honest fates: never answered = the hold path
      // (MbTimedOut, as ever); answered-but-incomplete = decide on what we
      // have, censored exactly as every pre-proxy decision was - and say so.
      if (!MbResponded(item))
        item.MbTimedOut = true;
      else if (!_mbHandler.CurrentBoardComplete)
        Svc.Log.Debug($"[Board] x-of-y: deciding censored - windows exhausted before the full board arrived");
    }
    return true;
  }
}
