using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Boundary for all game-driving actions: starting stage runs, travel, bell interaction,
/// coffer/salvage/turn-in orchestration, run cancellation, and pricing panel writes.
///
/// <para><b>Stage-level contract.</b> Callers request stage-level actions; live executors
/// perform the UI interactions and report completion through <c>RunFlow</c>, while replay
/// implementations report recorded completions directly.</para>
///
/// <para><b>Live-only primitives.</b> Low-level interactions (using items, context menus,
/// teleport casts, world-object interaction, salvage filtering, and dialog confirmations)
/// live on <c>LiveActor</c> rather than this interface and are enforced by order tests.</para>
///
/// <para>Live execution runs through <c>Plugin.Actor</c> (<c>LiveActor</c> wrapped by
/// <c>Recording.RecordingActor</c> when recording is active). Pure test code receives an
/// <see cref="IActor"/> parameter; Dalamud-free and linked into <c>Scrooge.Tests</c>.</para>
/// </summary>
internal interface IActor
{
  /// <summary>Is any of the Actor's work in flight - a run, or the occupancy clear before one? The flow's busy gate.</summary>
  bool Busy { get; }

  // ---- The Round's stages ----

  /// <summary>The pinch, at every retainer. Its end reports <c>RunKind.Pinch</c>.</summary>
  void StartPinch();

  /// <summary>Recon over the listable bags; <paramref name="bypassFreshness"/> is an armed Re-Look. Its end reports <c>RunKind.Recon</c>.</summary>
  void StartRecon(bool bypassFreshness);

  /// <summary>
  /// Closes the windows the advisor knows how to close (a retainer session), then runs
  /// <paramref name="proceed"/>; or says why it could not, through <paramref name="onRefused"/>.
  /// <paramref name="action"/> names what the clear is for, in the log.
  /// </summary>
  void ClearOccupancyThen(string action, Action proceed, Action<string> onRefused);

  /// <summary>Opens every Venture Coffer in the bags, then hands <paramref name="then"/> what the openings added (item, HQ), however the rider ended.</summary>
  void OpenCoffers(Action<IReadOnlyList<(uint ItemId, bool IsHq)>> then);

  /// <summary>Opens the salvage window with the melt pile selected. A failure reports <c>RunKind.Melt</c> died.</summary>
  void OpenSalvage();

  /// <summary>Clicks the nearest reachable summoning bell once, paced. False = nothing was queued (the wheel is taken, or no bell in reach).</summary>
  bool ReachForBell();

  /// <summary>Stops the stage's live run(s) - each only if it is running - and the melt stage's coffer rider and melt when <paramref name="meltStaged"/>.</summary>
  void StopStage(RoundStage? stage, bool meltStaged, string reason);

  // ---- The windows' stages ----

  /// <summary>The bell's standing leg: the staged verbs at their retainers. False = nothing was handed off.</summary>
  bool StartStandingBatch(Dictionary<PricingItem, StandingAction> batch);

  /// <summary>Plain-English reason why the most recent standing batch was refused, or null.</summary>
  string? StandingBatchRefusalReason() => null;

  /// <summary>The bell's listing leg: the Hawk run, from the roster or a sell view. Its end reports <c>RunKind.Bell</c>.</summary>
  void StartBellRun(List<ListableItem> items);

  /// <summary>The GC turn-in over <paramref name="items"/>; <paramref name="plannedFits"/> is the seal wallet's admitted cap. Its end reports <c>RunKind.TurnIn</c>.</summary>
  void StartTurnIn(List<GcTurnInItem> items, int? plannedFits);

  /// <summary>The melt run over <paramref name="items"/> - the player's Run Desynth press. Its end reports <c>RunKind.Melt</c>.</summary>
  void StartMelt(List<DesynthItem> items, bool allEligibleSelected);

  /// <summary>Teleports to <paramref name="destination"/>. False = it did not cast, and chat has said why.</summary>
  bool Travel(PortDestination destination);

  // ---- Pricing's panel acts ----

  /// <summary>
  /// Types <paramref name="price"/> into the ready sell panel's asking-price box - the
  /// only price write in the plugin. False = no ready panel, nothing written.
  /// </summary>
  bool WriteAsk(int price);

  /// <summary>
  /// THE ONE WAY OUT OF THE PANEL: confirm lists whatever stands in the asking-price box
  /// (on a kept price, the old one), cancel writes nothing at all. False = no ready
  /// panel, nothing closed.
  /// </summary>
  bool ClosePanel(bool confirm);

  /// <summary>
  /// Cancels the sell panel after a pricing pass threw, finding it afresh. Silent on its
  /// own failure: it runs while the caller is already handling one exception.
  /// </summary>
  void CancelPanelAfterThrow();
}
