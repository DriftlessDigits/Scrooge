using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ECommons;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Common.Math;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Scrooge.Board;
using Scrooge.Windows;
using System;

namespace Scrooge;

/// <summary>
/// Decorationless overlay window that draws buttons and status indicators over the game's
/// retainer and inventory UI (Reprice and Round on the retainer list, Reprice and ban
/// stripes on a retainer sell list, and routing veils over bag slots).
///
/// <para>Drawing only: actions delegate to <see cref="PinchHost"/>, except Cancel which routes
/// through <see cref="PlayerChoice.CancelPinch"/>. Any draw-loop exception aborts all active
/// runs via <see cref="PinchHost.AbortEverything"/> so the game is never left unstable.</para>
/// </summary>
internal sealed class AutoPinchOverlayWindow : Window
{
  private readonly PinchHost _host;
  private bool _pinchKeyWasDown;

  public AutoPinchOverlayWindow(PinchHost host)
    : base("Scrooge", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.AlwaysAutoResize, true)
  {
    _host = host;

    Position = new System.Numerics.Vector2(0, 0);
    IsOpen = true;
    ShowCloseButton = false;
    RespectCloseHotkey = false;
    DisableWindowSounds = true;
    SizeConstraints = new WindowSizeConstraints()
    {
      MaximumSize = new System.Numerics.Vector2(0, 0),
    };
  }

  public override void Draw()
  {
    try
    {
      var keyDown = Plugin.Configuration.EnablePinchKey && Plugin.KeyState[Plugin.Configuration.PinchKey];
      var pinchKeyPressed = keyDown && !_pinchKeyWasDown;
      _pinchKeyWasDown = keyDown;

      DrawForRetainerList(pinchKeyPressed);
      DrawForRetainerSellList(pinchKeyPressed);
      DrawInventoryOverlays();
    }
    catch (Exception ex)
    {
      Svc.Log.Error(ex, "Error while auto pinching");
      if (Plugin.Configuration.ShowErrorsInChat)
        Svc.Chat.PrintError($"Error while auto pinching: {ex.Message}");

      // Tear down all active runs and report the failure immediately so a cleared
      // queue is never misattributed by the stall watchdog.
      _host.AbortEverything("a draw error took the pass down");
    }
  }

  /// <summary>Draws the Auto Pinch button on the retainer list (all retainers view).</summary>
  private void DrawForRetainerList(bool pinchKeyPressed)
  {
    unsafe
    {
      if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("RetainerList", out var addon) && GenericHelpers.IsAddonReady(addon))
      {
        if (pinchKeyPressed && !_host.PinchBusy)
          StartUnifiedRepriceListings();

        var node = addon->UldManager.NodeList[27]; // anchor node for button positioning

        if (node == null)
          return;

        var position = AutoPinchOverlay.GetNodePosition(node);
        var scale = AutoPinchOverlay.GetNodeScale(node);

        // Reprice button - launches unified RepriceListings via Round engine
        float buttonWidth;
        var oldSize = AutoPinchOverlay.ImGuiSetup(node);
        try
        {
          buttonWidth = CountingHouseUi.ButtonWidth("Reprice");
          DrawRepriceButton(
            StartUnifiedRepriceListings,
            "Starts Reprice Listings through the Round engine. Flagged listings land in Review.");
        }
        finally { AutoPinchOverlay.ImGuiPostSetup(oldSize); }

        // Round button - sits cleanly beside Reprice at any UI scale.
        var roundPos = new Vector2(position.X - buttonWidth - 6f * scale.X, position.Y);
        var roundOldSize = AutoPinchOverlay.ImGuiSetup(node, "###OpenRound", roundPos);
        try { DrawAccountantButton(); }
        finally { AutoPinchOverlay.ImGuiPostSetup(roundOldSize); }
      }
    }
  }

  /// <summary>Draws the Auto Pinch button on a single retainer's sell list.</summary>
  private void DrawForRetainerSellList(bool pinchKeyPressed)
  {
    unsafe
    {
      if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("RetainerSellList", out var addon) && GenericHelpers.IsAddonReady(addon))
      {
        if (pinchKeyPressed && !_host.PinchBusy && Plugin.CurrentRun == null)
        {
          Plugin.Accountant.EnsureRoundRestored();
          if (!Plugin.Accountant.RoundLive)
            _host.Pinch.PinchAllRetainerItems();
        }

        var node = addon->UldManager.NodeList[17]; // anchor node for button positioning

        if (node == null)
          return;

        var oldSize = AutoPinchOverlay.ImGuiSetup(node);
        try
        {
          DrawRepriceButton(
            _host.Pinch.PinchAllRetainerItems,
            "Reprices this retainer's sell list directly.");
        }
        finally { AutoPinchOverlay.ImGuiPostSetup(oldSize); }

        // Draw ban indicators on sell list rows
        if (Plugin.Configuration.BannedItemIds.Count > 0)
          DrawSellListBanIndicators(addon);
      }
    }
  }

  /// <summary>
  /// Draws a red overlay stripe on RetainerSellList rows for banned items.
  /// Reads item IDs from AtkValues (stride 13) and matches against BannedItemIds.
  /// </summary>
  private unsafe void DrawSellListBanIndicators(AtkUnitBase* addon)
  {
    if (addon->UldManager.NodeListCount <= 10) return;
    var listNode = (AtkComponentNode*)addon->UldManager.NodeList[10];
    if (listNode == null) return;
    var listComponent = (AtkComponentList*)listNode->Component;
    if (listComponent == null) return;
    var listLength = listComponent->ListLength;
    if (listLength == 0) return;

    // Match by icon ID - container slot order doesn't match UI display order.
    var bannedIcons = BoardCache.BannedIcons().AnyQuality;
    if (bannedIcons.Count == 0) return;

    var drawList = ImGui.GetBackgroundDrawList();
    var banColor = ImGui.GetColorU32(ScroogeColors.BanStripe);

    for (var i = 0; i < listLength; i++)
    {
      // Icon is at AtkValues stride 13, offset 10
      var atkIdx = 10 + (i * 13);
      if (atkIdx >= addon->AtkValuesCount) break;
      var iconId = addon->AtkValues[atkIdx].Int;

      if (!bannedIcons.Contains(iconId))
        continue;

      // Get the icon node within this list row (first component node = icon)
      var renderer = listComponent->GetItemRenderer(i);
      if (renderer == null) continue;
      var ownerNode = renderer->OwnerNode;
      if (ownerNode == null || !ownerNode->AtkResNode.IsVisible()) continue;

      // Node [12] (type 1008, 44x48) is the item icon component on the left
      if (renderer->UldManager.NodeListCount <= 12) continue;
      var iconNode = renderer->UldManager.NodeList[12];
      if (iconNode == null || !iconNode->IsVisible()) continue;

      var position = AutoPinchOverlay.GetNodePosition(iconNode);
      var scale = AutoPinchOverlay.GetNodeScale(iconNode);
      var size = new System.Numerics.Vector2(iconNode->Width * scale.X, iconNode->Height * scale.Y);

      drawList.AddRectFilled(
        new System.Numerics.Vector2(position.X, position.Y),
        new System.Numerics.Vector2(position.X + size.X, position.Y + size.Y),
        banColor);
    }
  }

  /// <summary>
  /// Launches <see cref="RoundMode.RepriceListings"/> through the Round choice point,
  /// or opens the Round window when a Round is already underway or paused.
  /// </summary>
  private static void StartUnifiedRepriceListings()
  {
    Plugin.Accountant.EnsureRoundRestored();
    if (Plugin.Accountant.RoundLive)
    {
      Plugin.OpenRoundDoor();
      return;
    }

    Plugin.Accountant.Choices.Make(new PlayerChoice.StartRound(RoundMode.RepriceListings));
  }

  /// <summary>
  /// Draws live bag icon veils while the Hawk Wares front door is open:
  /// green = included this Round, amber = Always Vendor, red = Banned,
  /// blank = unchecked/skipped in <see cref="RoundScope"/>.
  /// </summary>
  private unsafe void DrawInventoryOverlays()
  {
    if (Plugin.Accountant is null || !Plugin.Accountant.IsOpen || Plugin.Accountant.RoundLive)
      return;

    if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("ContextMenu", out var cm) && GenericHelpers.IsAddonReady(cm))
      return;

    var (includedIcons, vendorIcons) = Plugin.Accountant.GetInventoryVeilIconIds();

    if (vendorIcons.Count > 0)
      AutoPinchOverlay.DrawIconOverlays(vendorIcons, ScroogeColors.VeilVendor);

    if (includedIcons.Count > 0)
      AutoPinchOverlay.DrawIconOverlays(includedIcons, ScroogeColors.VeilIncluded);

    var bannedIcons = BoardCache.BannedIcons().Exact;
    if (bannedIcons.Count > 0)
      AutoPinchOverlay.DrawIconOverlays(bannedIcons, ScroogeColors.VeilBanned);
  }

  /// <summary>Draws Reprice / Cancel button. Shows Cancel when busy.</summary>
  /// <param name="specificPinchFunction">Action invoked when Reprice is pressed.</param>
  /// <param name="idleTooltip">Tooltip displayed when idle.</param>
  private void DrawRepriceButton(Action specificPinchFunction, string idleTooltip)
  {
    if (_host.PinchBusy)
    {
      if (ImGui.Button("Cancel"))
        Plugin.Accountant.Choices.Make(new PlayerChoice.CancelPinch());
      if (ImGui.IsItemHovered())
      {
        ImGui.BeginTooltip();
        ImGui.SetTooltip("Cancels the running listing check");
        ImGui.EndTooltip();
      }
    }
    else
    {
      if (ImGui.Button("Reprice"))
        specificPinchFunction();
      if (ImGui.IsItemHovered())
      {
        ImGui.BeginTooltip();
        ImGui.SetTooltip(idleTooltip);
        ImGui.EndTooltip();
      }
    }
  }

  /// <summary>
  /// Draws the Round button. Never disabled because the Rounds window is a read-only
  /// surface during active runs; clicking always opens the window directly and lets the
  /// window adapt its contents to the current Round state.
  /// </summary>
  private void DrawAccountantButton()
  {
    // Size-match "Reprice" so adjacent overlay buttons space uniformly.
    var buttonWidth = CountingHouseUi.ButtonWidth("Reprice");
    if (ImGui.Button("Round", new Vector2(buttonWidth, 0)))
      Plugin.OpenRoundDoor();
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip("Opens the Rounds window. Nothing starts until you click Start Round.");
  }
}
