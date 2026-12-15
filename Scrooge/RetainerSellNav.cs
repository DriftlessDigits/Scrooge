using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Shared navigation road from the bell roster to a retainer's sell view for both
/// hawk and recon runs.
///
/// <para>Both runs share the spine expectations, two-addon Place sensor, and roster hop
/// to the first retainer with an open sell slot. Even though recon consumes no slots and
/// lists nothing, the game refuses to open the sell panel on a 20/20 retainer (gating
/// the panel rather than posting), so recon requires one open slot to stand in; because
/// it never fills that slot, one slot serves the entire pass with no mid-run swap.</para>
///
/// <para>Callers only vary the message shown when every sell list is full so listing vs.
/// scanning failures remain clear to the player.</para>
/// </summary>
internal static class RetainerSellNav
{
  /// <summary>
  /// The sell-view run's declared expected state (spine), in report order:
  /// <list type="bullet">
  ///   <item><b>View</b> - the retainer sell view. If it is closed but the
  ///     player is at the bell roster, the advisor SELF-NAVIGATES (the Hawk
  ///     Wares hop) - rung 1, the model the whole ladder is named after.</item>
  ///   <item><b>Place</b> - a retainer bell, evidenced by EITHER the bell roster
  ///     (RetainerList) OR an engaged retainer's sell view (RetainerSellList),
  ///     since the game closes the roster once a retainer is summoned. If the
  ///     player is not even at a bell there is nothing to navigate from, so this
  ///     WalkThere gap wins over the self-navigable one and the run refuses,
  ///     naming the walk.</item>
  /// </list>
  /// Truth table: sell view open -> Fire (View met, Place met via the sell view);
  /// roster open but sell view closed -> SelfNavigate (View unmet, Place met via
  /// the roster); neither -> WalkThere refusal naming the walk.
  /// </summary>
  internal static readonly ExpectedState ListExpected = new("list",
    new SpineExpectation(Spine.Facet.View, "the retainer sell view open", Spine.Rung.SelfNavigate),
    new SpineExpectation(Spine.Facet.Place, "to be at a retainer bell", Spine.Rung.WalkThere));

  /// <summary>The addons that evidence "you are standing at a bell" - see <see cref="ReadPlace"/>.</summary>
  private static readonly string[] BellAddons = { "RetainerList", "RetainerSellList" };

  /// <summary>
  /// The Place reading on its own, so the grace window can re-ask exactly the
  /// question that failed rather than a re-derived approximation of it.
  ///
  /// <para>Place is evidenced by EITHER the bell roster (RetainerList, idle) OR a
  /// summoned retainer's sell view (RetainerSellList) - the game closes the roster
  /// once a retainer is engaged, so requiring RetainerList alone would read "not at
  /// a bell" from inside the very sell view the run fires from. What it still cannot
  /// see is the moment BETWEEN them (Talk/SelectString mid-summon), which is what
  /// the grace window is for.</para>
  /// </summary>
  internal static FacetReading ReadPlace()
    => SpineSensors.AnyAddonReady(BellAddons, "you're not at a retainer bell");

  /// <summary>The full reading <see cref="ListExpected"/> is evaluated against.</summary>
  internal static List<FacetReading> ReadListState() => new()
  {
    SpineSensors.AddonReady("RetainerSellList", "the sell view isn't open"),
    ReadPlace(),
  };

  /// <summary>
  /// From the bell roster (RetainerList), navigate to the first retainer with open
  /// sell slots and open their "Sell items in your inventory" view, then invoke
  /// <paramref name="onArrived"/> with the total open slots across all retainers.
  /// Answers <see cref="SellViewRoad.Enqueued"/> when the hop is queued; either refusal
  /// comes WITH a chat error - every refusal is loud - and names which wall it hit, so
  /// a caller can tell a full fleet (an outcome for the bell, a death for recon) from a
  /// roster it could not read.
  ///
  /// <para><paramref name="allFullMessage"/> is the caller's own words for the
  /// 20/20 wall, printed verbatim. It is the one sentence the two runs cannot
  /// share: the hawk is telling the player his shelves are full, recon is telling
  /// him the game will not let it read a board without a shelf to stand on.</para>
  /// </summary>
  internal static unsafe SellViewRoad EnqueueToSellView(
    TaskManager taskManager,
    string allFullMessage,
    Action<int> onArrived)
  {
    if (!LiveGame.TryGetReadyWindow("RetainerList", out var addon))
    {
      Svc.Chat.PrintError("[Scrooge] Retainer list isn't open (or still loading) - summon your retainers and retry.");
      return SellViewRoad.NoRoster;
    }

    var retainers = LiveGame.RetainerListEntries(addon);

    // Count total available slots across all retainers, find first with space
    int targetIndex = -1;
    int totalAvailableSlots = 0;
    for (int i = 0; i < retainers.Length; i++)
    {
      var count = LiveGame.GetRetainerListingCount(addon, i);
      totalAvailableSlots += (20 - count);
      if (targetIndex < 0 && count < 20)
        targetIndex = i;
    }
    // Record fleet capacity while the roster is open for the launch-strip advisory.
    FleetCapacity.Observe(totalAvailableSlots, Plugin.Clock.UnixSeconds());

    // A roster that read no retainers at all is not a full fleet - nothing was seen - and
    // says so rather than claiming every sell list is 20/20.
    if (retainers.Length == 0)
    {
      Svc.Chat.PrintError("[Scrooge] The retainer list shows no retainers - summon your retainers and retry.");
      return SellViewRoad.NoRoster;
    }

    if (targetIndex < 0)
    {
      Svc.Chat.PrintError(allFullMessage);
      return SellViewRoad.AllFull;
    }

    // Auto-dismiss retainer greeting dialog
    LiveActor.SkipChatter(LiveActor.PinchHostQueue, () => taskManager.IsBusy);

    // Navigate: click retainer -> sell view -> hand off to the caller
    taskManager.Enqueue(() => GameNavigation.ClickRetainer(targetIndex), "SellViewClickRetainer");
    taskManager.DelayNext(Pacing.Click());
    taskManager.Enqueue(LiveActor.ClickSellItems, "SellViewClickSellItems");
    taskManager.DelayNext(Pacing.Panel());
    taskManager.Enqueue(() => {
      LiveActor.StopSkippingChatter(LiveActor.PinchHostQueue);
      onArrived(totalAvailableSlots);
      return true;
    }, "SellViewArrived");
    return SellViewRoad.Enqueued;
  }

  /// <summary>
  /// Shared sell-view teardown chain: close the sell list, close the retainer, stop
  /// Talk listeners, then enqueue the caller's terminal task last.
  ///
  /// <para><b>Why the terminal task is enqueued last and guarded by <c>_run.Complete</c>.</b>
  /// A failure landing while close-up tasks are still queued does not unqueue the terminal
  /// step; gating the terminal body on <c>_run.Complete(now)</c> ensures a halted run never
  /// emits a second completion event.</para>
  /// </summary>
  /// <param name="onTerminal">
  /// The run's end-of-run task, returning true when finished (including early-out when
  /// already halted).
  /// </param>
  internal static void EnqueueSellViewCloseUp(
    TaskManager taskManager,
    Func<bool> onTerminal)
  {
    taskManager.Enqueue(LiveActor.CloseRetainerSellList, "SellViewCloseSellList");
    taskManager.DelayNext(Pacing.Click());
    taskManager.Enqueue(LiveActor.CloseRetainer, "SellViewCloseRetainer");
    taskManager.Enqueue(() => { LiveActor.StopSkippingChatter(LiveActor.PinchHostQueue); return true; });
    taskManager.Enqueue(() => onTerminal(), "SellViewRunEnd");
  }

  /// <summary>The hawk's words for the 20/20 wall: it came to list and there is no shelf.</summary>
  internal const string HawkAllFull = "[Scrooge] All retainers have full sell lists (20/20).";

  /// <summary>
  /// Recon's words for the same wall: unlike listing runs, recon posts nothing and only
  /// requires one free slot because the game refuses to open the sell panel at 20/20.
  /// </summary>
  internal const string ReconAllFull =
    "[Scrooge] Bag Scan needs one open sell slot - every sell list is 20/20. "
    + "It posts nothing; the game just won't open the sell panel on a full retainer.";
}
