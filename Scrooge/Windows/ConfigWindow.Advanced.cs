using System;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>Settings Advanced fold: pacing, internal pricing math, capsule recording browser, and debug maintenance.</summary>
public sealed partial class ConfigWindow
{
  private readonly Recording.SavedCapsuleBrowser _capsuleBrowser = new();

  private void DrawAdvancedSection(Configuration cfg)
  {
    var wide = IsWideLayout();

    if (wide && ImGui.BeginTable("##AdvancedRow1", 2, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();
      ImGui.TableNextColumn();
      DrawPacingCard(cfg);

      ImGui.TableNextColumn();
      DrawMathAndCacheCard(cfg);

      ImGui.EndTable();
    }
    else
    {
      DrawPacingCard(cfg);
      ImGui.Spacing();
      DrawMathAndCacheCard(cfg);
    }

    ImGui.Spacing();

    #if DEBUG
    if (wide && ImGui.BeginTable("##AdvancedRow2", 2, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();
      ImGui.TableNextColumn();
      DrawRecordingCard();

      ImGui.TableNextColumn();
      DrawMaintenanceCard();

      ImGui.EndTable();
    }
    else
    {
      DrawRecordingCard();
      ImGui.Spacing();
      DrawMaintenanceCard();
    }
    #else
    DrawRecordingCard();
    #endif
  }

  private static void DrawPacingCard(Configuration cfg)
  {
    if (CountingHouseUi.BeginAutoCard("##CardPacing", 250f))
    {
      CountingHouseUi.DrawCardHeader("Pacing & Timing", subtitle: "Waits on market board reads and desynth actions.");

      var availW = ImGui.GetContentRegionAvail().X;
      var labelW = ConfigWidgets.LabelColumnWidth(
        134f,
        "Price Check Delay:",
        "Timing Jitter:",
        "Desynth pace:");
      var sliderW = ConfigWidgets.FitWidgetWidth(availW, labelW, "ms", minWidth: 64f, maxWidth: 140f);

      var currentMBDelay = Plugin.Configuration.GetMBPricesDelayMS / 1000f;
      if (ConfigWidgets.LabeledFloat("Price Check Delay:", "##sliderMBDelay", ref currentMBDelay, 0.1f, 10f, sliderW, "%.1f", suffix: "s", labelWidth: labelW))
      {
        Plugin.Configuration.GetMBPricesDelayMS = (int)(currentMBDelay * 1000);
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Seconds to pause before opening the Market Board on each item. Keeps price checks paced naturally; raise this to slow down requests.");

      var enableJitter = Plugin.Configuration.EnableJitter;
      if (ImGui.Checkbox("Timing Humanization", ref enableJitter))
      {
        Plugin.Configuration.EnableJitter = enableJitter;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Adds random variation to Market Board and retainer bell waits (minimum 1 second per wait). Desynth pacing is controlled separately below.");

      var jitterSec = Plugin.Configuration.JitterMS / 1000f;
      if (Plugin.Configuration.EnableJitter)
      {
        if (ConfigWidgets.LabeledFloat("Timing Jitter:", "##timingJitter", ref jitterSec, 0.5f, 3.5f, sliderW, "%.1f", suffix: "s", labelWidth: labelW))
        {
          Plugin.Configuration.JitterMS = (int)(jitterSec * 1000);
          Plugin.Configuration.Save();
        }
        ConfigWidgets.Hint("Maximum random offset (plus or minus) added to each board or bell wait when Timing Humanization is enabled.");
      }

      if (CountingHouseUi.BeginInsetBox("##EffectiveWaitBox", estimatedHeight: 34f))
      {
        if (enableJitter)
        {
          var minWait = Math.Max(1.0f, currentMBDelay - jitterSec);
          var maxWait = Math.Max(1.0f, currentMBDelay + jitterSec);
          ImGui.TextColored(ScroogeColors.Info, $"Effective board wait: {minWait:F1}s - {maxWait:F1}s per read");
        }
        else
        {
          ImGui.TextColored(ScroogeColors.Amber, $"Fixed board wait: {currentMBDelay:F1}s (humanization off)");
        }
      }
      CountingHouseUi.EndInsetBox();

      ImGui.Spacing();
      ImGui.Separator();
      ImGui.Spacing();

      var pauses = Plugin.Configuration.DesynthHumanPauses;
      if (ImGui.Checkbox("Pause now and then during desynth", ref pauses))
      {
        Plugin.Configuration.DesynthHumanPauses = pauses;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Pauses for 3 to 8 seconds every 8 to 15 items during desynthesis on top of the base delay below.");

      var baseMs = Plugin.Configuration.DesynthPerActionBaseMs;
      if (ConfigWidgets.LabeledSlider("Desynth pace:", "##desynthPaceMs", ref baseMs, 800, 4000, sliderW, "%d", suffix: "ms", labelWidth: labelW))
      {
        Plugin.Configuration.DesynthPerActionBaseMs = baseMs;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Base delay in milliseconds between each desynth action (randomized +/-400ms automatically).");
    }
    CountingHouseUi.EndAutoCard();
  }

  private static void DrawMathAndCacheCard(Configuration cfg)
  {
    if (CountingHouseUi.BeginAutoCard("##CardMathCache", 268f))
    {
      CountingHouseUi.DrawCardHeader("Internal Math & Cache", subtitle: "Edits clear cached prices immediately.");

      var availW = ImGui.GetContentRegionAvail().X;
      var labelW = ConfigWidgets.LabelColumnWidth(
        152f,
        "Min sales to trust:",
        "Recency half-life:",
        "Seat budget:",
        "Dreamer line:",
        "HQ premium:",
        "Stale price threshold:",
        "Ignore Uni older than:",
        "Universalis cache TTL:");
      var sliderW = ConfigWidgets.FitWidgetWidth(availW, labelW, "hours", minWidth: 64f, maxWidth: 140f);

      var minSamples = Plugin.Configuration.LaneMinHistorySamples;
      if (ConfigWidgets.LabeledSlider("Min sales to trust:", "##laneMinSamples", ref minSamples, 1, 10, sliderW, labelWidth: labelW))
      {
        Plugin.Configuration.LaneMinHistorySamples = minSamples;
        SavePricing();
      }
      ConfigWidgets.Hint("Minimum settled sales needed before local (or fallback data-center) history establishes a going rate. Items with fewer sales on both are flagged for Review instead of auto-priced.");

      var halfLife = Plugin.Configuration.LaneHalfLifeDays;
      if (ConfigWidgets.LabeledFloat("Recency half-life:", "##laneHalfLife", ref halfLife, 7f, 60f, sliderW, "%.0f", suffix: "days", labelWidth: labelW))
      {
        Plugin.Configuration.LaneHalfLifeDays = MathF.Round(halfLife);
        SavePricing();
      }
      ConfigWidgets.Hint("Number of days after which a past sale carries half the weight of a sale from today when computing an item's going rate.");

      var seatBudget = Plugin.Configuration.SeatBudget;
      if (ConfigWidgets.LabeledSlider("Seat budget:", "##seatBudget", ref seatBudget, 0, 10, sliderW, "%d", suffix: "rows", labelWidth: labelW))
      {
        Plugin.Configuration.SeatBudget = Math.Clamp(seatBudget, 0, 10);
        SavePricing();
      }
      ConfigWidgets.Hint("Maximum number of low-ball listings Scrooge will step past to list behind them. If more cheap rows sit ahead, Scrooge undercuts the front of the line instead.");

      var dreamerLine = Plugin.Configuration.UpwardRepriceMultiplier;
      if (ConfigWidgets.LabeledFloat("Dreamer line:", "##dreamerLine", ref dreamerLine, 1.5f, 10f, sliderW, "%.1fx", labelWidth: labelW))
      {
        Plugin.Configuration.UpwardRepriceMultiplier = MathF.Round(dreamerLine, 1);
        SavePricing();
      }
      ConfigWidgets.Hint("Listings priced above this multiple of the item's going rate are treated as outliers rather than real competition when judging low-ballers. Has no effect without sales history.");

      var hqPremium = Plugin.Configuration.HqPremiumPercent;
      if (ConfigWidgets.LabeledSlider("HQ premium:", "##hqPremium", ref hqPremium, 0, 100, sliderW, "%d%%", labelWidth: labelW))
      {
        Plugin.Configuration.HqPremiumPercent = Math.Clamp(hqPremium, 0, 100);
        SavePricing();
      }
      ConfigWidgets.Hint("Extra percentage added over the NQ going rate when an HQ item has no HQ sales or HQ listings to price from.");

      var staleDays = Plugin.Configuration.StalePriceDays;
      if (ConfigWidgets.LabeledSlider("Stale price threshold:", "##stalePriceDays", ref staleDays, 0, 100, sliderW, "%d", suffix: "days", labelWidth: labelW))
      {
        Plugin.Configuration.StalePriceDays = staleDays;
        SavePricing();
      }
      ConfigWidgets.Hint("Your own last sale prices an empty market board (and stays undimmed in the bag checklist) only if it is within this many days. Older items stay flagged for Review (0 disables the limit).");

      var uniOff = !Plugin.Configuration.EnableUniversalis;
      if (uniOff) ImGui.BeginDisabled();
      var trustDays = Plugin.Configuration.UniversalisTrustDays;
      if (ConfigWidgets.LabeledSlider("Ignore Uni older than:", "##universalisTrustDays", ref trustDays, 1, 30, sliderW, "%d", suffix: "days", labelWidth: labelW))
      {
        Plugin.Configuration.UniversalisTrustDays = trustDays;
        SavePricing();
      }
      if (uniOff) ImGui.EndDisabled();
      ConfigWidgets.Hint("Ignores Universalis data uploaded longer ago than this many days instead of pricing from stale numbers.");

      if (uniOff) ImGui.BeginDisabled();
      var ttlHours = Plugin.Configuration.UniversalisCacheTtlHours;
      if (ConfigWidgets.LabeledSlider("Universalis cache TTL:", "##universalisCacheTtlHours", ref ttlHours, 1, 48, sliderW, "%d", suffix: "hours", labelWidth: labelW))
      {
        Plugin.Configuration.UniversalisCacheTtlHours = ttlHours;
        SavePricing();
      }
      if (uniOff) ImGui.EndDisabled();
      ConfigWidgets.Hint("How many hours fetched Universalis prices are cached before requesting fresh data. Lowering this clears cached entries older than the new limit.");
    }
    CountingHouseUi.EndAutoCard();
  }

  private void DrawRecordingCard()
  {
    if (CountingHouseUi.BeginAutoCard("##CardRecording", 146f))
    {
      CountingHouseUi.DrawCardHeader("Recording & Replay");

      var recordRounds = Plugin.Configuration.RecordRounds;
      if (ImGui.Checkbox("Record Rounds for replay", ref recordRounds))
      {
        Plugin.Configuration.RecordRounds = recordRounds;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Saves each Round's inputs beside the database so it can be replayed out of game. Only the most recent Round is kept unless you save it below.");

      DrawSavedRounds();
    }
    CountingHouseUi.EndAutoCard();
  }

  #if DEBUG
  private static void DrawMaintenanceCard()
  {
    if (CountingHouseUi.BeginAutoCard("##CardMaintenance", 128f, ScroogeColors.DangerBorder))
    {
      CountingHouseUi.DrawCardHeader("Maintenance", "DEBUG", ScroogeColors.Spent, ScroogeColors.Spent);

      var hasPace = Plugin.Configuration.AvgMsPerItem > 0f || Plugin.Configuration.AvgMsPerItemByStage.Count > 0;
      if (!hasPace) ImGui.BeginDisabled();
      if (ImGui.SmallButton("Reset pace"))
      {
        Plugin.Configuration.AvgMsPerItem = 0f;
        Plugin.Configuration.AvgMsPerItemByStage.Clear();
        Plugin.Configuration.Save();
      }
      if (!hasPace) ImGui.EndDisabled();
      ConfigWidgets.Hint("Clears the learned item timing used for Round ETA estimates (Debug builds only).");
      ImGui.SameLine();
      ImGui.TextDisabled($"({Plugin.Configuration.AvgMsPerItem:F0}ms/item)");

      ImGui.Spacing();
      var ctrlHeld = ImGui.GetIO().KeyCtrl;
      if (!ctrlHeld) ImGui.BeginDisabled();
      if (ImGui.SmallButton("Reset DB (drops everything)"))
      {
        GilStorage.ResetDatabase();
        VentureReturns.InvalidateCache();
      }
      if (!ctrlHeld) ImGui.EndDisabled();
      ConfigWidgets.Hint("Debug only: wipes all stored sales, receipts, and transactions, then re-runs migrations from backup. Hold Ctrl and click.");

      if (!ctrlHeld)
        ImGui.TextDisabled("Hold Ctrl to enable destructive DB reset.");
    }
    CountingHouseUi.EndAutoCard();
  }
  #endif

  /// <summary>
  /// Lists the last automatic capsule with Save button and any persisted capsules under
  /// <c>saved-capsules\round-N</c> with Ctrl-gated deletion.
  /// </summary>
  private void DrawSavedRounds()
  {
    var zone = TimeZoneInfo.Local;
    var state = _capsuleBrowser.Poll(zone);

    ImGui.Spacing();
    if (!state.CanSave) ImGui.BeginDisabled();
    if (ImGui.Button("Save the last Round"))
      _capsuleBrowser.SaveLast();
    if (!state.CanSave) ImGui.EndDisabled();
    ConfigWidgets.Hint("Saves the last recorded Round along with its game data so future runs or patches cannot overwrite it.");

    ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Muted);
    ImGui.TextWrapped(state.LastStatus);
    ImGui.PopStyleColor();

    if (state.StatusMessage is not null) ImGui.TextWrapped(state.StatusMessage);

    if (state.Saved.Count == 0) return;
    ImGui.Spacing();
    ImGui.Text("Saved Rounds, in saved-capsules next to the database");
    ConfigWidgets.Hint("Hold Ctrl and click Delete to remove one.");
    var ctrlHeld = ImGui.GetIO().KeyCtrl;
    foreach (var saved in state.Saved)
    {
      ImGui.PushID(saved.Name);
      if (!ctrlHeld) ImGui.BeginDisabled();
      if (ImGui.SmallButton("Delete"))
        _capsuleBrowser.Delete(saved.Name);
      if (!ctrlHeld) ImGui.EndDisabled();
      ImGui.SameLine();
      ImGui.TextWrapped(Recording.SavedCapsules.RowWords(saved, zone));
      ImGui.PopID();
    }
  }
}
