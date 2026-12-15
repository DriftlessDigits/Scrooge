using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>Settings Rounds &amp; Retainers tab: retainer price-check selection, freshness windows, automation, and hotkeys.</summary>
public sealed partial class ConfigWindow
{
  private void DrawRoundsAndRetainersTab(Configuration cfg)
  {
    var wide = IsWideLayout();

    if (wide && ImGui.BeginTable("##RoundsGrid", 2, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();
      ImGui.TableNextColumn();
      DrawRetainersCard(cfg);

      ImGui.TableNextColumn();
      DrawFreshnessCard(cfg);
      ImGui.Spacing();
      DrawRoundBehaviorCard(cfg);
      ImGui.Spacing();
      DrawHotkeysCard(cfg);

      ImGui.EndTable();
      return;
    }

    DrawRetainersCard(cfg);
    ImGui.Spacing();
    DrawFreshnessCard(cfg);
    ImGui.Spacing();
    DrawRoundBehaviorCard(cfg);
    ImGui.Spacing();
    DrawHotkeysCard(cfg);
  }

  private static void DrawRetainersCard(Configuration cfg)
  {
    var retainerNameArray = LiveGame.TryReadRetainerListNames();
    if (retainerNameArray != null && !SameRetainerNames(retainerNameArray, Plugin.Configuration.LastKnownRetainerNames))
    {
      Plugin.Configuration.LastKnownRetainerNames = [.. retainerNameArray];
      Plugin.Configuration.Save();
    }

    var namesToDisplay = retainerNameArray ?? [.. Plugin.Configuration.LastKnownRetainerNames];
    var editable = retainerNameArray != null;
    var allDisabled = cfg.AreAllRetainersDisabled();
    var enabledCount = namesToDisplay.Count(cfg.IsRetainerEnabled);

    var badge = namesToDisplay.Length == 0 ? "EMPTY"
      : allDisabled ? $"0 / {namesToDisplay.Length} NONE"
      : cfg.EnabledRetainerNames.Count == 0 ? $"{namesToDisplay.Length} / {namesToDisplay.Length} AUTO"
      : $"{enabledCount} / {namesToDisplay.Length} FIXED";
    var badgeColor = namesToDisplay.Length == 0 ? ScroogeColors.Warning
      : allDisabled ? ScroogeColors.Spent
      : cfg.EnabledRetainerNames.Count == 0 ? ScroogeColors.Earned
      : ScroogeColors.Amber;

    var estHeight = Math.Max(140f, 84f + ((namesToDisplay.Length + 1) / 2) * 32f);
    if (CountingHouseUi.BeginAutoCard("##CardRetainers", estHeight))
    {
      CountingHouseUi.DrawCardHeader("Retainers in Price Checks", badge, badgeColor);

      ImGui.TextDisabled("Which retainers Scrooge visits when checking standing prices.");
      ConfigWidgets.Hint("Unchecked retainers are skipped during standing price checks, though Scrooge still uses them when posting bag items. Leaving all checked automatically includes any new retainers you hire.");
      ImGui.Spacing();

      if (namesToDisplay.Length > 0)
      {
        if (!editable) ImGui.BeginDisabled();

        var cols = namesToDisplay.Length > 1 ? 2 : 1;
        if (ImGui.BeginTable("##RetainerTileGrid", cols, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
        {
          for (int i = 0; i < namesToDisplay.Length; i++)
          {
            if (i % cols == 0) ImGui.TableNextRow();
            ImGui.TableNextColumn();

            string retainerName = namesToDisplay[i];
            bool enabled = Plugin.Configuration.IsRetainerEnabled(retainerName);

            CountingHouseUi.DrawStatusDot(enabled ? ScroogeColors.Earned : ScroogeColors.Stale);
            ImGui.SameLine(0, 6);
            string label = $"{retainerName}##retainer{i}";
            if (ImGui.Checkbox(label, ref enabled))
            {
              Plugin.Configuration.EnabledRetainerNames.Remove(Configuration.ALL_DISABLED_SENTINEL);

              if (enabled)
              {
                Plugin.Configuration.EnabledRetainerNames.Add(retainerName);
                if (Plugin.Configuration.EnabledRetainerNames.Count == namesToDisplay.Length)
                {
                  Plugin.Configuration.EnabledRetainerNames.Clear();
                }
              }
              else
              {
                if (Plugin.Configuration.EnabledRetainerNames.Count == 0)
                {
                  foreach (string name in namesToDisplay)
                  {
                    if (name != retainerName)
                    {
                      Plugin.Configuration.EnabledRetainerNames.Add(name);
                    }
                  }
                }
                else
                {
                  Plugin.Configuration.EnabledRetainerNames.Remove(retainerName);
                  if (Plugin.Configuration.EnabledRetainerNames.Count == 0)
                  {
                    Plugin.Configuration.EnabledRetainerNames.Add(Configuration.ALL_DISABLED_SENTINEL);
                  }
                }
              }
              Plugin.Configuration.Save();
            }
          }
          ImGui.EndTable();
        }

        if (!editable) ImGui.EndDisabled();

        if (retainerNameArray == null)
        {
          ImGui.Spacing();
          ImGui.TextColored(ScroogeColors.Muted, "(Last seen roster - open your Retainer List in-game to edit)");
        }
      }
      else
      {
        ImGui.TextColored(ScroogeColors.Warning, "Open Retainer List in-game to configure retainer selection.");
      }
    }
    CountingHouseUi.EndAutoCard();
  }

  private static void DrawFreshnessCard(Configuration cfg)
  {
    if (CountingHouseUi.BeginAutoCard("##CardFreshness", 184f))
    {
      CountingHouseUi.DrawCardHeader("Freshness Windows", subtitle: "How fresh a price has to be before a Round trusts it.");

      var availW = ImGui.GetContentRegionAvail().X;
      var labelW = ConfigWidgets.LabelColumnWidth(
        176f,
        "Skip check if newer than:",
        "Reuse scanned prices for:");
      var sliderW = ConfigWidgets.FitWidgetWidth(availW, labelW, "h", minWidth: 64f, maxWidth: 150f);

      var repinchFloor = Plugin.Configuration.RepinchFloorHours;
      if (ConfigWidgets.LabeledSlider("Skip check if newer than:", "##repinchFloorHours", ref repinchFloor, 1, 12, sliderW, "%d", suffix: "h", labelWidth: labelW))
      {
        Plugin.Configuration.RepinchFloorHours = repinchFloor;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Skips the standing price check at the start of a Round if a full check of all enabled retainers finished within this many hours. Partial or cancelled checks do not count.");

      var reconFresh = Plugin.Configuration.ReconFreshHours;
      if (ConfigWidgets.LabeledSlider("Reuse scanned prices for:", "##reconFreshHours", ref reconFresh, 1, 72, sliderW, "%d", suffix: "h", labelWidth: labelW))
      {
        Plugin.Configuration.ReconFreshHours = reconFresh;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Reuses previously scanned market prices for bag routing and listing during this many hours. Older reads are refreshed from the market board before listing.");

      ImGui.Spacing();
      if (CountingHouseUi.BeginInsetBox("##FreshnessTimeline", estimatedHeight: 82f))
      {
        ImGui.TextDisabled("FRESHNESS WINDOWS");

        ImGui.TextColored(ScroogeColors.Earned, $"Round check skip: {repinchFloor}h / 12h");
        CountingHouseUi.DrawHorizontalBar(repinchFloor / 12f, ScroogeColors.Earned, height: 6f, rounding: 3f);

        ImGui.Spacing();
        ImGui.TextColored(ScroogeColors.Info, $"Scanned price reuse: {reconFresh}h / 72h");
        CountingHouseUi.DrawHorizontalBar(reconFresh / 72f, ScroogeColors.Info, height: 6f, rounding: 3f);
      }
      CountingHouseUi.EndInsetBox();
    }
    CountingHouseUi.EndAutoCard();
  }

  private static void DrawRoundBehaviorCard(Configuration cfg)
  {
    if (CountingHouseUi.BeginAutoCard("##CardRoundBehavior", 122f))
    {
      CountingHouseUi.DrawCardHeader("Round Automation");

      var openCoffers = Plugin.Configuration.OpenVentureCoffers;
      if (ImGui.Checkbox("Open Venture Coffers before desynth", ref openCoffers))
      {
        Plugin.Configuration.OpenVentureCoffers = openCoffers;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Automatically opens Venture Coffers in your bags right before a Round's desynth step so their drops are sorted too. Skipped if you have fewer than five free bag slots or start desynth manually.");

      var vendorRider = Plugin.Configuration.PinchVendorRider;
      if (ImGui.Checkbox("Vendor below-floor items during Reprice Listings", ref vendorRider))
      {
        Plugin.Configuration.PinchVendorRider = vendorRider;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("While repricing at a retainer, also pull and vendor items already flagged to Pull & Vendor instead of waiting for the end of the Round. Uncertain items are never touched automatically.");
    }
    CountingHouseUi.EndAutoCard();
  }

  private static void DrawHotkeysCard(Configuration cfg)
  {
    if (CountingHouseUi.BeginAutoCard("##CardHotkeys", 140f))
    {
      CountingHouseUi.DrawCardHeader("Bell Hotkeys");

      if (ImGui.GetContentRegionAvail().X >= 420f)
      {
        if (ImGui.BeginTable("##HotkeyPair", 2, ImGuiTableFlags.SizingStretchSame))
        {
          ImGui.TableNextRow();
          ImGui.TableNextColumn();
          DrawPostPinchTile(cfg);

          ImGui.TableNextColumn();
          DrawPinchKeyTile(cfg);

          ImGui.EndTable();
        }
      }
      else
      {
        DrawPostPinchTile(cfg);
        ImGui.Spacing();
        DrawPinchKeyTile(cfg);
      }
    }
    CountingHouseUi.EndAutoCard();
  }

  private static bool SameRetainerNames(string[] live, List<string> stored)
  {
    if (live.Length == stored.Count)
    {
      var exact = true;
      for (var i = 0; i < live.Length; i++)
      {
        if (!string.Equals(live[i], stored[i], StringComparison.Ordinal))
        {
          exact = false;
          break;
        }
      }
      if (exact) return true;
    }

    return new HashSet<string>(live, StringComparer.Ordinal).SetEquals(stored);
  }

  private static void DrawPostPinchTile(Configuration cfg)
  {
    var enablePostPinchKey = cfg.EnablePostPinchkey;
    var postPinchKey = Plugin.Configuration.PostPinchKey;
    DrawHotkeyTile(
      boxId: "##TilePostPinch",
      label: "Post'n'Pinch",
      toggleHint: "Hold this key while opening a retainer's Set Price window (new listing or Adjust Price) to fill in the undercut price automatically.",
      comboId: "##postPinchKeyCombo",
      comboHint: "Key to hold when opening a retainer's Set Price window. Its normal game binding still triggers.",
      disabledSummary: "Hold key to auto-fill price",
      enabled: ref enablePostPinchKey,
      key: ref postPinchKey,
      onToggleChanged: v =>
      {
        Plugin.Configuration.EnablePostPinchkey = v;
        Plugin.Configuration.Save();
      },
      onKeyChanged: k =>
      {
        Plugin.Configuration.PostPinchKey = k;
        Plugin.Configuration.Save();
      });
  }

  private static void DrawPinchKeyTile(Configuration cfg)
  {
    var enablePinchKey = cfg.EnablePinchKey;
    var pinchKey = Plugin.Configuration.PinchKey;
    DrawHotkeyTile(
      boxId: "##TilePinchKey",
      label: "Pinch Hotkey",
      toggleHint: "Press this key at a retainer list to start Reprice Listings, or on a single retainer's sell list to reprice that retainer's items.",
      comboId: "##pinchKeyCombo",
      comboHint: "Key that triggers the quick reprice action at the summoning bell. Its normal game binding still triggers.",
      disabledSummary: "Quick-start bell reprice",
      enabled: ref enablePinchKey,
      key: ref pinchKey,
      onToggleChanged: v =>
      {
        Plugin.Configuration.EnablePinchKey = v;
        Plugin.Configuration.Save();
      },
      onKeyChanged: k =>
      {
        Plugin.Configuration.PinchKey = k;
        Plugin.Configuration.Save();
      });
  }

  private static void DrawHotkeyTile(
    string boxId,
    string label,
    string toggleHint,
    string comboId,
    string comboHint,
    string disabledSummary,
    ref bool enabled,
    ref Dalamud.Game.ClientState.Keys.VirtualKey key,
    Action<bool> onToggleChanged,
    Action<Dalamud.Game.ClientState.Keys.VirtualKey> onKeyChanged)
  {
    if (CountingHouseUi.BeginInsetBox(boxId, height: 0f, estimatedHeight: 68f))
    {
      var badge = enabled ? "ON" : "OFF";
      var badgeCol = enabled ? ScroogeColors.Earned : ScroogeColors.Muted;
      var rowAvail = ImGui.GetContentRegionAvail().X;
      var rowLeft = ImGui.GetCursorScreenPos().X;

      if (ImGui.Checkbox(label, ref enabled))
        onToggleChanged(enabled);
      ConfigWidgets.Hint(toggleHint);

      PlaceTileBadge(rowLeft, rowAvail, badge, badgeCol);

      if (enabled)
      {
        ImGui.SetNextItemWidth(ConfigWidgets.FitWidgetWidth(ImGui.GetContentRegionAvail().X, 0f, minWidth: 84f, maxWidth: 140f));
        if (ConfigWidgets.KeyCombo(comboId, ref key))
          onKeyChanged(key);
        ConfigWidgets.Hint(comboHint);
      }
      else
      {
        ImGui.TextDisabled(disabledSummary);
      }
    }
    CountingHouseUi.EndInsetBox();
  }

  private static void PlaceTileBadge(float rowLeft, float rowAvail, string badge, Vector4 badgeCol)
  {
    var used = ImGui.GetItemRectMax().X - rowLeft;
    var badgeW = ImGui.CalcTextSize(badge).X + 14f;
    if (used + 8f + badgeW <= rowAvail)
      ImGui.SameLine(0, 8);
    CountingHouseUi.DrawBadge(badge, badgeCol);
  }
}
