using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.DalamudServices;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Scrooge;

/// <summary>
/// Live <see cref="IActor"/> implementation: centralizes all mutations on the FFXIV
/// client across four layers:
/// <list type="bullet">
///   <item><b>Stages</b> (<see cref="IActor"/> methods) delegate to the live orchestrators
///     and executors (Pinch, Standing, Hawk, Coffer, Melt, Turn-in, Port).</item>
///   <item><b>Raw acts</b> (internal static methods) invoke client agents directly
///     (use item, open bag context menu, interact with world object, switch salvage filter,
///     show salvage window); unrecorded because replay never runs executors.</item>
///   <item><b>Shared window listeners</b> (<see cref="ListenerHolds"/>) reference-count
///     greeting-skip and vendor-dismiss confirm hooks by holder key.</item>
///   <item><b>Window clicks</b> live-only statics grouped into partials by domain:
///     <c>LiveActor.Retainer.cs</c>, <c>LiveActor.TurnIn.cs</c>,
///     <c>LiveActor.Salvage.cs</c>, and <c>LiveActor.Windows.cs</c>.</item>
/// </list>
///
/// <para>Every native pointer traversal is null-guarded and returns false when a target
/// is unavailable rather than risking an access violation.</para>
/// </summary>
internal sealed partial class LiveActor : IActor
{
  /// <inheritdoc/>
  public bool Busy
    => Plugin.PinchHost.PinchBusy || Plugin.PinchHost.HawkRunning
      || Plugin.PinchHost.ReconRunning
      || Plugin.StandingOrchestrator.IsRunning || Plugin.DesynthOrchestrator.IsRunning
      || Plugin.GcTurnIn.IsRunning || Plugin.CofferOrchestrator.IsRunning
      || OccupancyTransition.IsClearing;

  // ==========================================================================
  // The stages
  // ==========================================================================

  /// <inheritdoc/>
  public void StartPinch() => Plugin.PinchHost.StartPinchAllRetainers();

  /// <inheritdoc/>
  public void StartRecon(bool bypassFreshness) => Plugin.PinchHost.StartReconRun(bypassFreshness);

  /// <inheritdoc/>
  public void ClearOccupancyThen(string action, Action proceed, Action<string> onRefused)
    => OccupancyTransition.ClearThenRun(action, proceed, onRefused);

  /// <inheritdoc/>
  public void OpenCoffers(Action<IReadOnlyList<(uint ItemId, bool IsHq)>> then)
    => Plugin.CofferOrchestrator.OpenAllForRound(() => then(Plugin.CofferOrchestrator.LastRiderGains));

  /// <inheritdoc/>
  public void OpenSalvage() => Plugin.DesynthPreview.OpenSalvageWithPileSelected();

  /// <inheritdoc/>
  public bool ReachForBell() => Plugin.PinchHost.ReachForBell();

  /// <inheritdoc/>
  public void StopStage(RoundStage? stage, bool meltStaged, string reason)
  {
    if (meltStaged)
    {
      if (Plugin.CofferOrchestrator.IsRunning) Plugin.CofferOrchestrator.Abort(reason);
      if (Plugin.DesynthOrchestrator.IsRunning) Plugin.DesynthOrchestrator.Abort();
    }
    switch (stage)
    {
      case RoundStage.Pinch:
        if (Plugin.PinchHost.PinchBusy) Plugin.PinchHost.CancelPinchRun(reason);
        break;
      case RoundStage.Recon:
        if (Plugin.PinchHost.ReconRunning) Plugin.PinchHost.CancelReconRun(reason);
        break;
      case RoundStage.BellRun:
        // The bell's two legs, either of which can be the live one. The held second
        // leg itself is the conductor's to drop.
        if (Plugin.StandingOrchestrator.IsRunning) Plugin.StandingOrchestrator.Abort();
        if (Plugin.PinchHost.HawkRunning) Plugin.PinchHost.CancelHawkRun();
        break;
      case RoundStage.TurnIn:
        if (Plugin.GcTurnIn.IsRunning) Plugin.GcTurnIn.Abort();
        break;
    }
  }

  /// <inheritdoc/>
  public bool StartStandingBatch(Dictionary<PricingItem, StandingAction> batch)
    => Plugin.StandingOrchestrator.QueueStandingBatch(batch);

  /// <inheritdoc/>
  public string? StandingBatchRefusalReason() => Plugin.StandingOrchestrator.LastRefusalReason;

  /// <inheritdoc/>
  public void StartBellRun(List<ListableItem> items) => Plugin.PinchHost.NavigateAndStartHawkRun(items);

  /// <inheritdoc/>
  public void StartTurnIn(List<GcTurnInItem> items, int? plannedFits) => Plugin.GcTurnIn.StartRun(items, plannedFits);

  /// <inheritdoc/>
  public void StartMelt(List<DesynthItem> items, bool allEligibleSelected)
    => Plugin.DesynthOrchestrator.StartRun(items, allEligibleSelected);

  /// <summary>
  /// Fires the teleport. Refreshes the game's teleport list first: the list populates
  /// lazily (when the player opens the Teleport window), so before that it is an empty
  /// list, and Teleport() on an empty list fails silently. The refresh is idempotent
  /// and free, so it runs every time rather than being guessed at.
  ///
  /// <para>Fails LOUD and NAMED on every path: an unattuned destination and a refused
  /// cast are different sentences, because they need different things from the player.
  /// Returns false without moving him in both cases. The attunement read between the
  /// two acts goes through the Viewer.</para>
  /// </summary>
  public unsafe bool Travel(PortDestination destination)
  {
    var telepo = Telepo.Instance();
    if (telepo == null)
    {
      Svc.Chat.PrintError("[Scrooge] Can't port - the game's teleport system isn't answering.");
      return false;
    }

    telepo->UpdateAetheryteList();

    var attuned = Plugin.Game.TeleportList is { } list && list.Contains(destination.AetheryteId);

    if (!attuned)
    {
      Svc.Chat.PrintError(
        $"[Scrooge] Can't port - expected {destination.Name} in your teleport list, but it isn't attuned. Walk it this once.");
      return false;
    }

    if (!telepo->Teleport(destination.AetheryteId, 0))
    {
      Svc.Chat.PrintError($"[Scrooge] The teleport to {destination.Name} was refused. Walk it, or try again.");
      return false;
    }

    Svc.Chat.Print($"[Scrooge] Porting to {destination.Name} - the turn-in arms when you reach the counter.");
    return true;
  }

  // ==========================================================================
  // Pricing's panel acts
  // ==========================================================================

  /// <inheritdoc/>
  public unsafe bool WriteAsk(int price)
  {
    if (!LiveGame.TryGetReadySellPanel(out var panel)) return false;
    panel->AskingPrice->SetValue(price);
    return true;
  }

  /// <inheritdoc/>
  public unsafe bool ClosePanel(bool confirm)
  {
    if (!LiveGame.TryGetReadySellPanel(out var panel)) return false;
    ECommons.Automation.Callback.Fire(&panel->AtkUnitBase, true, confirm ? 0 : 1);
    panel->AtkUnitBase.Close(true);
    return true;
  }

  /// <inheritdoc/>
  public unsafe void CancelPanelAfterThrow()
  {
    // Re-look up RetainerSell rather than trusting a prior pointer across a throw,
    // and swallow cleanup errors so a teardown failure never masks the pricing error.
    // An unreachable panel is already closed.
    try
    {
      if (!GenericHelpers.TryGetAddonByName<AddonRetainerSell>("RetainerSell", out var panel)) return;
      ECommons.Automation.Callback.Fire(&panel->AtkUnitBase, true, 1); // 1 = cancel
      panel->AtkUnitBase.Close(true);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Pricing] Couldn't cancel the sell panel after a throw: {ex.Message}");
    }
  }

  // ==========================================================================
  // The raw acts (the executors', live only)
  // ==========================================================================

  /// <summary>
  /// Uses an item by id through the inventory-context agent - the game finds the item
  /// itself. UseItem(itemId, inventoryType = Invalid, itemSlot = 0, a5 = 0): the tail
  /// args are optional (verified against ClientStructs). False = the agent is unreadable.
  /// </summary>
  internal static unsafe bool UseItem(uint itemId)
  {
    var ctx = AgentInventoryContext.Instance();
    if (ctx == null) return false;
    ctx->UseItem(itemId);
    return true;
  }

  /// <summary>
  /// Opens the context menu over one bag slot, as a right-click would. The slot is read
  /// by the caller through the Viewer. False = an inventory agent is unreadable; nothing opened.
  /// </summary>
  internal static unsafe bool OpenItemMenu(uint container, int slot)
  {
    var contextAgent = AgentInventoryContext.Instance();
    var inventoryAgent = AgentInventory.Instance();
    if (contextAgent == null || inventoryAgent == null) return false;
    contextAgent->OpenForItemSlot((InventoryType)container, slot, 0, inventoryAgent->OpenAddonId);
    return true;
  }

  /// <summary>
  /// Targets a world object and interacts with it ONCE - the click the player would
  /// make. Target first, then interact: the game's own flow, and it leaves the bell
  /// under the player's cursor so a failed interact is obvious rather than invisible.
  /// False = the target system or the object is unreadable ("the reach did not happen").
  /// </summary>
  internal static unsafe bool InteractWith(WorldObject obj)
  {
    var targets = FFXIVClientStructs.FFXIV.Client.Game.Control.TargetSystem.Instance();
    if (targets == null) return false;

    var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)obj.Address;
    if (native == null) return false;

    targets->Target = native;
    targets->InteractWithObject(native, false);
    return true;
  }

  /// <summary>
  /// Sets the desynthesis window's filter and has the agent rebuild its list. The
  /// category to switch FROM is read through the Viewer by the caller; this only writes.
  /// False, with a warning, when the agent is unreadable: nothing was switched.
  /// </summary>
  internal static unsafe bool SwitchSalvageCategory(int category)
  {
    var salvageAgent = AgentSalvage.Instance();
    if (salvageAgent == null)
    {
      Svc.Log.Warning($"[Melt] desynthesis agent unreadable - filter not switched to {MeltWalk.CategoryLabel(category)}");
      return false;
    }
    salvageAgent->SelectedCategory = (AgentSalvage.SalvageItemCategory)category;
    salvageAgent->ItemListRefresh(salvageAgent->IsSalvageResultAddonOpen);
    return true;
  }

  /// <summary>Opens the desynthesis window through its agent. False = the agent is unreadable; nothing opened.</summary>
  internal static unsafe bool ShowSalvage()
  {
    var agent = AgentSalvage.Instance();
    if (agent == null) return false;
    agent->AgentInterface.Show();
    return true;
  }

  /// <summary>Opens the player's inventory window via UIModule if not already open.</summary>
  private static unsafe void OpenInventoryWindow()
  {
    var ui = UIModule.Instance();
    if (ui == null || ui->IsInventoryOpen()) return;
    ui->OpenInventory();
  }

  // ==========================================================================
  // Shared window listeners (reference-counted by holder)
  // ==========================================================================

  /// <summary>The pinch host's one task queue - the pinch, recon, the Hawk, the roster hop and the vendor rider all ride it.</summary>
  internal const string PinchHostQueue = "pinch host";

  /// <summary>The standing leg's own task queue (the bell's reprice and pull-and-vendor batch).</summary>
  internal const string StandingQueue = "standing";

  private static readonly HeldListener Chatter = new("Talk", [AddonEvent.PostSetup, AddonEvent.PostUpdate], OnChatter);
  private static readonly HeldListener VendorDismiss = new("SelectYesno", [AddonEvent.PostSetup], OnVendorDismiss);

  /// <summary>
  /// THE GREETING SKIP: clicks past a retainer's greeting (the Talk window) while
  /// <paramref name="queue"/> holds it. Every executor that walks retainers holds it by
  /// its task queue's name, with that queue's busy answer: a holder whose queue has gone
  /// idle is dropped at the next greeting rather than clicked for (the fallback for an
  /// executor that never said stop), and the listener goes off with its last holder.
  /// Holding again is a no-op, so a repeat can never stack a second click.
  /// </summary>
  internal static void SkipChatter(string queue, Func<bool> queueBusy) => Chatter.Hold(queue, queueBusy);

  /// <summary>Drops <paramref name="queue"/>'s hold on the greeting skip; the listener goes off with the last holder. Releasing a queue that holds nothing is a no-op.</summary>
  internal static void StopSkippingChatter(string queue) => Chatter.Release(queue);

  /// <summary>
  /// THE VENDOR-DISMISS CONFIRM: answers Yes to the "unable to process item buyback
  /// requests" dialog that appears when dismissing a retainer after vendor-selling, while
  /// <paramref name="holder"/> holds it. Every path that vendors through a retainer holds it
  /// (the Hawk, the standing leg, the pinch's rider); it is a log tag, not a queue, because
  /// the confirm has no idle fallback.
  ///
  /// <para>Ignores every other dialog: a SelectYesno this does not recognise belongs to
  /// whatever else is on screen, and clicking it would be the automation pressing a button
  /// nobody asked for. <b>English-only text match</b>: a non-English client does not
  /// auto-confirm, and the dialog blocks the run (Scrooge targets EN).</para>
  /// </summary>
  internal static void ConfirmVendorDismiss(string holder) => VendorDismiss.Hold(holder, null);

  /// <summary>Drops <paramref name="holder"/>'s hold on the vendor-dismiss confirm; the listener goes off with the last holder.</summary>
  internal static void StopConfirmingVendorDismiss(string holder) => VendorDismiss.Release(holder);

  private static unsafe void OnChatter(AddonEvent type, AddonArgs args)
  {
    // The fallback for when something was improperly cleaned up: a queue that has gone
    // idle is not walking a retainer, so its hold lapses here instead of clicking.
    Chatter.ReleaseIdle();
    if (Chatter.IsHeld && ((AtkUnitBase*)args.Addon.Address)->IsVisible)
      new AddonMaster.Talk(args.Addon).Click();
  }

  private const string VendorDismissText = "unable to process item buyback requests";

  private static void OnVendorDismiss(AddonEvent type, AddonArgs args)
  {
    var addon = new AddonMaster.SelectYesno(args.Addon);
    if (!addon.Text.Contains(VendorDismissText)) return;
    Svc.Log.Debug($"[{VendorDismiss.HolderNames}] Auto-confirming vendor dismiss dialog");
    addon.Yes();
  }

  /// <summary>
  /// One window listener, held by name (<see cref="ListenerHolds"/> keeps the book): on
  /// with its first holder, off with its last, one registration whatever the count.
  /// </summary>
  private sealed class HeldListener(string addon, AddonEvent[] events, IAddonLifecycle.AddonEventDelegate handler)
  {
    private readonly ListenerHolds _holds = new();

    /// <summary>Whether anyone holds it, so the listener is on.</summary>
    internal bool IsHeld => _holds.IsHeld;

    /// <summary>The holders' names, for a log line.</summary>
    internal string HolderNames => _holds.Names;

    /// <summary>Adds (or refreshes) a hold; switches the listener on with the first one.</summary>
    internal void Hold(string holder, Func<bool>? stillWorking)
    {
      if (_holds.Hold(holder, stillWorking)) On();
    }

    /// <summary>Drops a hold; switches the listener off with the last one.</summary>
    internal void Release(string holder)
    {
      if (_holds.Release(holder)) Off();
    }

    /// <summary>Drops every hold whose work has gone idle; off if that was the last.</summary>
    internal void ReleaseIdle()
    {
      if (_holds.ReleaseIdle()) Off();
    }

    private void On()
    {
      foreach (var e in events) Svc.AddonLifecycle.RegisterListener(e, addon, handler);
    }

    private void Off()
    {
      foreach (var e in events) Svc.AddonLifecycle.UnregisterListener(e, addon, handler);
    }
  }
}
