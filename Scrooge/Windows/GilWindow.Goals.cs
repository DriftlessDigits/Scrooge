using System;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>
/// The PULSE room's Goals &amp; Milestones view: targets for per-retainer banks,
/// walking gil, and total net worth, plus the achieved milestone ledger.
/// </summary>
internal sealed partial class GilWindow
{
  private void DrawPulseGoalsAndMilestones()
  {
    var config = Plugin.Configuration;

    ImGui.TextColored(ScroogeColors.Header, "Goals");
    ImGui.SameLine(0, 8);
    ImGui.TextDisabled("(0 retires a target)");
    ImGui.Spacing();

    var perRetainer = config.GoalPerRetainer;
    var playerGil = config.GoalPlayerGil;
    var totalGil = config.GoalTotalGil;

    if (ImGui.GetContentRegionAvail().X >= 580f && ImGui.BeginTable("##GoalInputs", 3, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();

      ImGui.TableNextColumn();
      ImGui.TextDisabled("Bank / retainer (?)");
      if (ImGui.IsItemHovered())
        ImGui.SetTooltip("Every retainer holds at least this much.\nNeeds a bell visit before retainer marks can count.");
      if (DrawGoalInput("##GoalRetainer", ref perRetainer, -1))
        config.GoalPerRetainer = perRetainer;
      if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();

      ImGui.TableNextColumn();
      ImGui.TextDisabled("Walking gil");
      if (DrawGoalInput("##GoalPlayer", ref playerGil, -1))
        config.GoalPlayerGil = playerGil;
      if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();

      ImGui.TableNextColumn();
      ImGui.TextDisabled("Total worth");
      if (DrawGoalInput("##GoalTotal", ref totalGil, -1))
        config.GoalTotalGil = totalGil;
      if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();

      ImGui.EndTable();
    }
    else
    {
      if (DrawGoalInput("Bank per retainer", ref perRetainer, 180))
        config.GoalPerRetainer = perRetainer;
      if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();

      if (DrawGoalInput("Walking gil", ref playerGil, 180))
        config.GoalPlayerGil = playerGil;
      if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();

      if (DrawGoalInput("Total worth", ref totalGil, 180))
        config.GoalTotalGil = totalGil;
      if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();
    }

    ImGui.Spacing();
    ImGui.Separator();
    ImGui.Spacing();

    ImGui.TextColored(ScroogeColors.Header, "Milestones");
    if (config.GoalHistory.Count == 0)
    {
      ImGui.TextDisabled("No milestones crossed yet.");
      return;
    }

    var historyHeight = Math.Max(140f, ImGui.GetContentRegionAvail().Y);
    if (ImGui.BeginTable("GoalHistory", 4,
        ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY,
        new Vector2(-1, historyHeight)))
    {
      ImGui.TableSetupColumn("Date", ImGuiTableColumnFlags.WidthFixed, 90);
      ImGui.TableSetupColumn("Goal", ImGuiTableColumnFlags.WidthFixed, 120);
      ImGui.TableSetupColumn("Target", ImGuiTableColumnFlags.WidthFixed, 120);
      ImGui.TableSetupColumn("Detail", ImGuiTableColumnFlags.WidthStretch, 180);
      ImGui.TableSetupScrollFreeze(0, 1);
      ImGui.TableHeadersRow();

      var culture = CultureInfo.CurrentCulture;
      for (int i = config.GoalHistory.Count - 1; i >= 0; i--)
      {
        var rec = config.GoalHistory[i];
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.Text(DateTimeOffset.FromUnixTimeSeconds(rec.AchievedAt).LocalDateTime.ToString("d", culture));
        ImGui.TableNextColumn();
        ImGui.Text(rec.Kind switch
        {
          "retainer" => "Retainer bank",
          "player" => "Walking gil",
          "total" => "Total worth",
          _ => rec.Kind,
        });
        ImGui.TableNextColumn();
        CountingHouseUi.RightAligned($"{rec.Target:N0}", color: ScroogeColors.Gold);
        ImGui.TableNextColumn();
        ImGui.Text(rec.Detail);
      }

      ImGui.EndTable();
    }
  }

  /// <summary>Digits-only gil input; returns true when the parsed value changed.</summary>
  private static bool DrawGoalInput(string label, ref long value, float width)
  {
    var text = value > 0 ? value.ToString() : string.Empty;
    ImGui.SetNextItemWidth(width);
    if (!ImGui.InputText(label, ref text, 15, ImGuiInputTextFlags.CharsDecimal))
      return false;

    if (string.IsNullOrWhiteSpace(text))
    {
      var changed = value != 0;
      value = 0;
      return changed;
    }

    if (long.TryParse(text, out var parsed) && parsed >= 0 && parsed != value)
    {
      value = parsed;
      return true;
    }

    return false;
  }
}
