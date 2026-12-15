using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>
/// The ENGINES room - unified upstream profitability summary (<c>Overview</c>)
/// plus full access to the <c>Desynth Almanac</c> and <c>Venture Log</c>.
/// </summary>
internal sealed partial class GilWindow
{
  private static readonly string[] EnginesViewLabels = ["Overview", "Desynth Almanac", "Venture Log"];

  private sealed record EnginesOverviewSnapshot(
    (long GilPerVenture, int Ventures, long TotalValue)? VentureStats,
    int? EmpSealRate,
    int? WeeklyBurn,
    double? BurnPerDay,
    int Rounds30d,
    List<DesynthSourceSummary> DesynthSummary90d,
    (int RunCount, int TotalItems) DesynthRunStats90d,
    int SolidPersonalBands);

  private TabCache<EnginesOverviewSnapshot>? _enginesOverviewCache;
  private TabCache<EnginesOverviewSnapshot> EnginesOverviewCache => _enginesOverviewCache ??= new(() =>
  {
    var now = Plugin.Clock.UnixSeconds();
    var store = Plugin.DesynthYieldStore;
    var summary90 = store?.ReadSourceSummary(Durations.DaysAgo(now, 90)) ?? [];
    var allSummary = store?.ReadSourceSummary(0) ?? [];
    var solidBands = store != null ? RoutingInputService.BuildMeltPriors(allSummary).SolidBandCount : 0;

    return new EnginesOverviewSnapshot(
      VentureReturns.Stats(),
      VentureReturns.EmpiricalSealToGilRate(),
      GilStorage.MeasureWeeklyVentureBurn(),
      VentureReturns.BurnPerDay(),
      GilStorage.GetRoundCount(Durations.DaysAgo(now, 30)),
      summary90,
      GilStorage.GetDesynthRunStats(Durations.DaysAgo(now, 90)),
      solidBands);
  }, TabCache.Tab, Plugin.Clock);

  private int _enginesView; // 0=Overview, 1=Desynth Almanac, 2=Venture Log

  private void DrawEnginesTab()
  {
    CountingHouseUi.DrawPillBar("EnginesView", EnginesViewLabels, ref _enginesView);
    ImGui.Separator();
    ImGui.Spacing();

    switch (_enginesView)
    {
      case 0:
        DrawEnginesOverview();
        break;
      case 1:
        DrawDesynthTab();
        break;
      case 2:
        DrawVenturesTab();
        break;
    }
  }

  private void DrawEnginesOverview()
  {
    var ov = EnginesOverviewCache.Get();
    var avail = ImGui.GetContentRegionAvail();
    var wide = avail.X >= 680f;
    var cardHeight = wide ? Math.Max(310f, avail.Y - 4f) : 320f;

    if (wide && ImGui.BeginTable("##EnginesOverviewGrid", 2, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();
      ImGui.TableNextColumn();
      DrawVentureEngineCard(ov, cardHeight);
      ImGui.TableNextColumn();
      DrawDesynthPipelineCard(ov, cardHeight);
      ImGui.EndTable();
      return;
    }

    if (ImGui.BeginChild("##EnginesOverviewScroll", new Vector2(0, Math.Max(200f, avail.Y)), false))
    {
      DrawVentureEngineCard(ov, cardHeight);
      ImGui.Spacing();
      DrawDesynthPipelineCard(ov, 360f);
    }
    ImGui.EndChild();
  }

  private void DrawVentureEngineCard(EnginesOverviewSnapshot ov, float height)
  {
    if (CountingHouseUi.BeginMetricCard("##VentureEngineCard", height))
    {
      ImGui.TextColored(ScroogeColors.Header, "Venture Engine (30d)");
      ImGui.Spacing();

      var stock = Plugin.Game.VentureTokens;
      var cfg = Plugin.Configuration;
      if (stock is int tokens)
      {
        var curveMid = (cfg.SealCurveFullBelow + cfg.SealCurveZeroAbove) / 2;
        var color = tokens >= cfg.SealCurveFullBelow ? ScroogeColors.Earned
          : tokens >= curveMid / 2 ? ScroogeColors.Amber
          : tokens >= curveMid / 4 ? ScroogeColors.Warning
          : ScroogeColors.Spent;
        ImGui.SetWindowFontScale(1.15f);
        ImGui.TextColored(color, $"{tokens:N0} venture tokens");
        ImGui.SetWindowFontScale(1f);
      }
      else
      {
        ImGui.TextDisabled("Venture tokens: unreadable");
      }

      ImGui.Spacing();

      if (ov.VentureStats is { Ventures: > 0 } vs)
      {
        if (ImGui.BeginTable("##VentureMetrics", 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
        {
          ImGui.TableSetupColumn("Metric", ImGuiTableColumnFlags.WidthStretch, 1f);
          ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthFixed, 145f);

          EngineMetricRow("Avg / venture", $"~{vs.GilPerVenture:N0} gil", ScroogeColors.Gold);

          if (ov.EmpSealRate is int rate)
          {
            EngineMetricRow("Measured seal rate", $"{rate} gil/seal", ScroogeColors.Earned);
            if (ImGui.IsItemHovered())
            {
              var seal = SealRunway.Effective(rate, stock, cfg.SealCurveFullBelow, cfg.SealCurveZeroAbove);
              ImGui.SetTooltip($"Turn-in scores at {rate} gil/seal"
                + (seal.Discounted ? $" - discounted to {seal.EffectiveRate:0.##} by current stock." : "."));
            }
          }
          else
          {
            EngineMetricRow("Seal rate (placeholder)", $"{cfg.SealToGilRate} gil/seal", ScroogeColors.Muted);
          }

          EngineMetricRow("Returns captured", $"{vs.Ventures:N0} (~{MoneyText.Compact(vs.TotalValue)})", null);
          EngineMetricRow("Rounds completed", $"{ov.Rounds30d:N0}", null);
          ImGui.EndTable();
        }
      }
      else
      {
        ImGui.TextDisabled("No venture returns captured yet - collect at a bell to begin tracking.");
      }

      ImGui.Spacing();
      if (ov.BurnPerDay is double drift)
        ImGui.TextWrapped(CountingHouse.FormatTokenDrift(drift, ov.WeeklyBurn));

      ImGui.Spacing();
      if (ImGui.Button("Open Venture Log##BtnOpenVentureLog"))
        _enginesView = 2;
    }
    CountingHouseUi.EndMetricCard();
  }

  private void DrawDesynthPipelineCard(EnginesOverviewSnapshot ov, float height)
  {
    if (CountingHouseUi.BeginMetricCard("##DesynthPipelineCard", height))
    {
      ImGui.TextColored(ScroogeColors.Header, "Desynth Pipeline (90d)");
      ImGui.Spacing();

      var attempts = ov.DesynthSummary90d.Sum(s => s.Attempts);
      var totalYield = ov.DesynthSummary90d.Sum(s => s.YieldValue);
      var avgMelt = attempts > 0 ? totalYield / attempts : 0;

      if (attempts > 0)
      {
        ImGui.SetWindowFontScale(1.15f);
        ImGui.TextColored(ScroogeColors.Gold, $"~{avgMelt:N0} gil / desynth");
        ImGui.SetWindowFontScale(1f);
        ImGui.SameLine(0, 12);
        ImGui.TextDisabled($"({attempts:N0} desynths across {ov.DesynthRunStats90d.RunCount:N0} runs · ~{MoneyText.Compact(totalYield)})");
      }
      else
      {
        ImGui.TextDisabled("No desynths recorded in the last 90 days.");
      }

      ImGui.Spacing();
      const int totalGearBands = 16;
      var solid = Math.Min(totalGearBands, ov.SolidPersonalBands);
      ImGui.Text($"Personal ilvl bands: {solid} / {totalGearBands} (5+ desynths)");
      CountingHouseUi.DrawHorizontalBar((float)solid / totalGearBands, ScroogeColors.Earned, height: 6f, rounding: 3f);
      ImGui.TextDisabled("Unmeasured gear ilvl bands use built-in 16-band equipment baselines.");

      ImGui.Spacing();
      var topSources = ov.DesynthSummary90d
        .Where(s => s.Attempts > 0 && s.YieldValue > 0)
        .OrderByDescending(s => s.YieldValue / s.Attempts)
        .Take(5)
        .ToList();

      if (topSources.Count > 0)
      {
        ImGui.TextDisabled("Top Yielding Sources (90d)");
        if (ImGui.BeginTable("##DesynthTopSources", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
        {
          ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthStretch, 170);
          ImGui.TableSetupColumn("Desynths", ImGuiTableColumnFlags.WidthFixed, 60);
          ImGui.TableSetupColumn("Yield/desynth", ImGuiTableColumnFlags.WidthFixed, 96);

          foreach (var row in topSources)
          {
            var per = row.YieldValue / row.Attempts;
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.Text(Format.Hq(GilTracker.GetItemName(row.SourceItemId), row.SourceIsHq));
            ImGui.TableNextColumn(); CountingHouseUi.RightAligned($"{row.Attempts}", disabled: true);
            ImGui.TableNextColumn();
            CountingHouseUi.RightAligned(DesynthWitness.Mark(per, row.OwnValue, row.CommunityValue, row.VendorValue), color: ScroogeColors.Gold);
            if (ImGui.IsItemHovered())
              ImGui.SetTooltip(DesynthWitness.Hover(row.OwnValue, row.CommunityValue, row.VendorValue));
          }
          ImGui.EndTable();
        }
      }

      ImGui.Spacing();
      if (ImGui.Button("Open Desynth Almanac##BtnOpenDesynthAlmanac"))
        _enginesView = 1;
    }
    CountingHouseUi.EndMetricCard();
  }

  private static void EngineMetricRow(string label, string value, Vector4? valueColor)
  {
    ImGui.TableNextRow();
    ImGui.TableNextColumn();
    ImGui.TextDisabled(label);
    ImGui.TableNextColumn();
    CountingHouseUi.RightAligned(value, color: valueColor);
  }
}
