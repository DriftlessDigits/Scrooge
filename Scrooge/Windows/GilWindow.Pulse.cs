using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImPlot;
using ECommons.DalamudServices;

namespace Scrooge.Windows;

/// <summary>
/// The PULSE room - Counting House command view (<c>Overview</c>, <c>Daily Ledger</c>,
/// <c>Goals &amp; Milestones</c>) governed by one shared time-range selector (<c>7d / 30d / 90d / All</c>).
/// </summary>
internal sealed partial class GilWindow
{
  private static readonly string[] PulseViewLabels = ["Overview", "Daily Ledger", "Goals & Milestones"];
  private static readonly string[] PulseChartLabels = ["Net Worth Curve", "Daily Cashflow"];
  private static readonly Vector4[] CategoryPalette =
  [
    ScroogeColors.Gold,
    ScroogeColors.Earned,
    ScroogeColors.Info,
    ScroogeColors.Amber,
    ScroogeColors.Lavender,
  ];
  private static readonly Vector4[] ParetoColors =
  [
    ScroogeColors.Gold,
    ScroogeColors.Lavender,
    ScroogeColors.Info,
    ScroogeColors.Muted,
  ];

  private sealed record PulseSnapshot(
    List<(string Direction, string Source, long Total, int Count)> EarnedVsSpent,
    List<DailyCashflowRow> DailyCashflow,
    List<(string Label, int Count, long TotalGil)> MacroCategories,
    List<ParetoTier> Pareto,
    List<(string ItemName, int SaleCount, long TotalGil)> TopItems,
    DayOfWeekSummary DayOfWeek,
    List<(string Date, long TotalGil, long Delta)> DailyBalances,
    int DesynthItems);

  private int _pulseView; // 0=Overview, 1=Daily Ledger, 2=Goals & Milestones
  private int _pulseTimeFilter = 1; // 0=7d, 1=30d, 2=90d, 3=All
  private int _prevPulseTimeFilter = -1;
  private int _pulseChartMode; // 0=Net Worth Curve (default), 1=Daily Cashflow

  // Gil History series arrays (rebuilt on cache refresh or range change)
  private IReadOnlyList<(long Timestamp, long PlayerGil, long? RetainerGil)>? _rawHistoryRows;
  private double[]? _historyX;
  private long[]? _totalRaw;
  private long[]? _playerRaw;
  private long[]? _retainerRaw;
  private double[]? _totalY;
  private double[]? _playerY;
  private double[]? _retainerY;
  private string _totalFormat = "%.0f";
  private string _playerFormat = "%.0f";
  private string _retainerFormat = "%.0f";
  private double[]? _historyTickPositions;
  private string[]? _historyTickLabels;
  private DateTime _historyLastRefresh = DateTime.MinValue;
  private int _historyCarried;
  private bool _historyTabWasOpen;
  private bool _historyShowBreakdown;

  // Daily Cashflow bar series
  private DailyCashflowSeries? _cashflow;

  private TabCache<PulseSnapshot> CreatePulseCache() => new(() =>
  {
    var since = SinceFor(_pulseTimeFilter, Plugin.Clock.UnixSeconds());
    return new PulseSnapshot(
      GilStorage.GetEarnedVsSpent(since),
      GilStorage.GetDailyCashflow(since),
      GilStorage.GetMacroCategoryTotals(since),
      CountingHouse.BuildPareto(GilStorage.GetRetainerSaleAmounts(since)),
      GilStorage.GetTopEarningItems(since, 6),
      GilStorage.GetDayOfWeekEarnings(since),
      GilStorage.GetDailyChanges(),
      GilStorage.GetDesynthRunStats(since).TotalItems);
  }, TabCache.Tab, Plugin.Clock);

  private TabCache<PulseSnapshot>? _pulseCacheField;
  private TabCache<PulseSnapshot> PulseCache => _pulseCacheField ??= CreatePulseCache();

  private void DrawPulseTab()
  {
    var now = Plugin.Clock.UnixSeconds();
    CountingHouseUi.DrawPillBar("PulseView", PulseViewLabels, ref _pulseView);

    if (_pulseView != 2)
    {
      ImGui.SameLine(0, 24);
      ImGui.TextDisabled("Range:");
      ImGui.SameLine(0, 8);
      CountingHouseUi.DrawPillBar("PulseTime", RangeLabels, ref _pulseTimeFilter);
    }

    var since = SinceFor(_pulseTimeFilter, now);
    var rangeChanged = _pulseTimeFilter != _prevPulseTimeFilter;
    if (rangeChanged)
    {
      _prevPulseTimeFilter = _pulseTimeFilter;
      PulseCache.Invalidate();
    }

    var historyDue = !_historyTabWasOpen
      || _rawHistoryRows == null
      || Plugin.Clock.UtcNow.LocalDateTime - _historyLastRefresh > TimeSpan.FromSeconds(30);

    var pulse = PulseCache.Get();
    if (historyDue)
    {
      RefreshGilHistory(since);
      RebuildCashflowArrays(pulse.DailyCashflow, _pulseTimeFilter, Plugin.Clock.UtcNow.LocalDateTime.Date);
    }
    else if (rangeChanged)
    {
      RebuildGilHistorySeries(since);
      RebuildCashflowArrays(pulse.DailyCashflow, _pulseTimeFilter, Plugin.Clock.UtcNow.LocalDateTime.Date);
    }

    ImGui.Separator();
    ImGui.Spacing();

    switch (_pulseView)
    {
      case 0:
        DrawPulseOverview(pulse, since, now);
        break;
      case 1:
        DrawPulseDailyLedger(pulse, since);
        break;
      case 2:
        DrawPulseGoalsAndMilestones();
        break;
    }
  }

  private void DrawPulseOverview(PulseSnapshot pulse, long? since, long now)
  {
    var avail = ImGui.GetContentRegionAvail();
    if (ImGui.BeginChild("##PulseOverviewScroll", new Vector2(0, Math.Max(200f, avail.Y)), false))
    {
      DrawPulseKpiRow(pulse, now);
      ImGui.Spacing();
      DrawPulseHeroChart(pulse);
      ImGui.Spacing();
      DrawPulseInsightsRow(pulse, since);
    }
    ImGui.EndChild();
  }

  private void DrawPulseKpiRow(PulseSnapshot pulse, long now)
  {
    var split = GilSources.SplitRows(pulse.EarnedVsSpent);
    var totalEarned = split.Earned.Sum(e => e.Total);
    var totalSpent = split.Spent.Sum(s => s.Total);
    var net = totalEarned - totalSpent;

    var mbTotal = split.Earned.Where(e => e.Source == GilSources.RetainerSale).Sum(e => e.Total);
    var vendTotal = split.Earned.Where(e => e.Source == GilSources.VendorSale).Sum(e => e.Total);

    var windowDays = RangeDays(_pulseTimeFilter);
    if (windowDays == 0)
    {
      var earliest = _earliestTransaction.Get();
      windowDays = earliest.HasValue
        ? Math.Max(1, Durations.WholeDays(now - earliest.Value) + 1)
        : Math.Max(1, pulse.DailyCashflow.Count);
    }
    var dailyAvg = net / Math.Max(1, windowDays);

    var shelfSnap = _onMarket.Get();
    var shelfRows = OnMarketView.Build(shelfSnap.Listings, shelfSnap.Receipts, now);
    var (slotCount, askGil) = OnMarketView.Summarize(shelfRows);
    var stale14Count = shelfRows.Count(r => CountingHouse.ClassifyShelfAge(r.FirstSeen, now) == ShelfAgeFilter.Stale14Plus);
    var retainerCount = _cachedSnapshot?.RetainerGil.Count ?? 0;

    var ventureStats = VentureReturns.Stats();
    var empRate = VentureReturns.EmpiricalSealToGilRate();
    var cfg = Plugin.Configuration;
    var rangeLabel = RangeLabels[_pulseTimeFilter];

    var wide = ImGui.GetContentRegionAvail().X >= 680f;
    if (ImGui.BeginTable("##PulseKpis", wide ? 4 : 2, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();

      // 1. Net Earned
      ImGui.TableNextColumn();
      if (CountingHouseUi.BeginMetricCard("##KpiNet", 72f))
      {
        ImGui.TextDisabled($"NET EARNED ({rangeLabel})");
        ImGui.TextColored(ScroogeColors.ForDelta(net), Format.SignedGil(net));
        ImGui.TextDisabled($"MB {MoneyText.Compact(mbTotal)} · Vend {MoneyText.Compact(vendTotal)} · -{MoneyText.Compact(totalSpent)}");
      }
      CountingHouseUi.EndMetricCard();

      // 2. Daily Velocity
      ImGui.TableNextColumn();
      if (CountingHouseUi.BeginMetricCard("##KpiVel", 72f))
      {
        ImGui.TextDisabled("DAILY VELOCITY");
        ImGui.TextColored(ScroogeColors.Gold, $"{MoneyText.SignedCompact(dailyAvg)}/day");

        var paceDays = _cachedSnapshot != null
          ? CountingHouse.ComputeGoalPaceDays(_cachedSnapshot.TotalGil, cfg.GoalTotalGil, net, windowDays)
          : null;
        if (paceDays is int days)
          ImGui.TextDisabled($"{MoneyText.Compact(cfg.GoalTotalGil)} goal in ~{days}d");
        else
          ImGui.TextDisabled($"{pulse.DailyCashflow.Count} active day{(pulse.DailyCashflow.Count == 1 ? "" : "s")}");
      }
      CountingHouseUi.EndMetricCard();

      // 3. On Market (clickable to jump to Retainers & Listings)
      ImGui.TableNextColumn();
      if (CountingHouseUi.BeginMetricCard("##KpiOnMarket", 72f))
      {
        ImGui.TextDisabled("ON MARKET");
        ImGui.TextColored(ScroogeColors.Info, MoneyText.Compact(askGil));
        var slotCapText = retainerCount > 0 ? $"{slotCount}/{retainerCount * 20} slots" : $"{slotCount} listed";
        ImGui.TextDisabled($"{slotCapText} · {stale14Count} at 14d+");
      }
      CountingHouseUi.EndMetricCard();
      if (ImGui.IsItemClicked()) _selectFleet = true;
      if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{askGil:N0} gil across {slotCount} active listings. Click to inspect Retainers & Listings.");

      // 4. Ventures & Desynth (clickable to jump to Ventures & Desynth)
      ImGui.TableNextColumn();
      var vCount = ventureStats?.Ventures ?? 0;
      var ventureDesynthSubtitle = CountingHouse.FormatVentureDesynthSubtitle(vCount, pulse.DesynthItems, rangeLabel);
      if (CountingHouseUi.BeginMetricCard("##KpiVenturesDesynth", 72f))
      {
        ImGui.TextDisabled($"VENTURES & DESYNTH ({rangeLabel})");
        if (empRate is int rate)
          ImGui.TextColored(ScroogeColors.Earned, $"{rate} gil / seal (measured)");
        else
          ImGui.TextColored(ScroogeColors.Muted, $"{cfg.SealToGilRate} gil / seal (fallback)");

        ImGui.TextDisabled(ventureDesynthSubtitle);
      }
      CountingHouseUi.EndMetricCard();
      if (ImGui.IsItemClicked()) _selectVenturesDesynth = true;
      if (ImGui.IsItemHovered())
      {
        var tip = ventureStats is { Ventures: > 0 } vs
          ? $"{ventureDesynthSubtitle} (~{vs.GilPerVenture:N0} gil/venture). Click to inspect Ventures & Desynth."
          : "Click to inspect Ventures & Desynth.";
        ImGui.SetTooltip(tip);
      }

      ImGui.EndTable();
    }
  }

  private void DrawPulseHeroChart(PulseSnapshot pulse)
  {
    ImGui.TextColored(ScroogeColors.Header,
      _pulseChartMode == 0 ? "Net Worth Curve" : "Daily Cashflow");
    ImGui.SameLine(0, 12);
    ImGui.TextDisabled(_pulseChartMode == 0
      ? $"Total Gil over time ({RangeLabels[_pulseTimeFilter]})"
      : $"Earned cashflow by day ({RangeLabels[_pulseTimeFilter]})");

    ImGui.SameLine(0, 24);
    CountingHouseUi.DrawPillBar("PulseChartMode", PulseChartLabels, ref _pulseChartMode);

    if (_pulseChartMode == 0)
      DrawNetWorthHeroPlot();
    else
      DrawDailyCashflowHeroPlot();
  }

  private void DrawNetWorthHeroPlot()
  {
    if (_historyX == null || _totalY == null || _totalRaw == null || _historyX.Length < 2)
    {
      ImGui.TextDisabled($"Not enough snapshots yet to draw a curve (have {_historyX?.Length ?? 0}, need 2+).");
      return;
    }

    var plotHeight = _historyShowBreakdown ? 170f : 215f;
    DrawScaledCurvePlot("##PulseNetWorth", "Total Gil", _historyX, _totalY, _totalRaw, _totalFormat,
      plotHeight, ScroogeColors.Gold, ScroogeColors.GoldFill, includeSplitTooltip: true);

    ImGui.Checkbox("Player + retainer split", ref _historyShowBreakdown);
    ImGui.SameLine(0, 16);

    var windowNet = _totalRaw[^1] - _totalRaw[0];
    ImGui.TextColored(ScroogeColors.ForDelta(windowNet), MoneyText.SignedCompact(windowNet));
    ImGui.SameLine(0, 6);
    var refreshLabel = _historyLastRefresh.ToString("t", CultureInfo.CurrentCulture);
    var carried = _historyCarried > 0 ? $" ({_historyCarried} carried)" : "";
    ImGui.TextDisabled($"over {_historyX.Length:N0} snapshots{carried} · Updated {refreshLabel}");

    if (_historyShowBreakdown && _playerY != null && _retainerY != null && _playerRaw != null && _retainerRaw != null)
    {
      ImGui.Spacing();
      if (ImGui.GetContentRegionAvail().X >= 680f
          && ImGui.BeginTable("##SplitPlots", 2, ImGuiTableFlags.SizingStretchSame))
      {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextDisabled("Player Gil");
        DrawScaledCurvePlot("##PulsePlayer", "Player Gil", _historyX, _playerY, _playerRaw, _playerFormat,
          130f, ScroogeColors.Info, null, includeSplitTooltip: false);

        ImGui.TableNextColumn();
        ImGui.TextDisabled("Retainer Gil");
        DrawScaledCurvePlot("##PulseRetainer", "Retainer Gil", _historyX, _retainerY, _retainerRaw, _retainerFormat,
          130f, ScroogeColors.Earned, null, includeSplitTooltip: false);

        ImGui.EndTable();
      }
      else
      {
        ImGui.TextDisabled("Player Gil");
        DrawScaledCurvePlot("##PulsePlayer", "Player Gil", _historyX, _playerY, _playerRaw, _playerFormat,
          130f, ScroogeColors.Info, null, includeSplitTooltip: false);
        ImGui.TextDisabled("Retainer Gil");
        DrawScaledCurvePlot("##PulseRetainer", "Retainer Gil", _historyX, _retainerY, _retainerRaw, _retainerFormat,
          130f, ScroogeColors.Earned, null, includeSplitTooltip: false);
      }
    }
  }

  private void DrawScaledCurvePlot(
    string id,
    string seriesLabel,
    double[] xs,
    double[] ys,
    long[] raw,
    string yFormat,
    float height,
    Vector4 lineColor,
    Vector4? fillColor,
    bool includeSplitTooltip)
  {
    var (yFloor, yCeil) = GilHistorySeries.ComputeCurveYLimits(ys);

    if (!ImPlot.BeginPlot(id, new Vector2(-1, height), ImPlotFlags.NoMouseText | ImPlotFlags.NoLegend))
      return;

    ImPlot.SetupAxis(ImAxis.X1, "");
    ImPlot.SetupAxis(ImAxis.Y1, "", ImPlotAxisFlags.NoGridLines);
    ImPlot.SetupAxisFormat(ImAxis.Y1, yFormat);
    ImPlot.SetupAxisLimits(ImAxis.X1, xs[0], xs[^1], ImPlotCond.Always);
    ImPlot.SetupAxisLimits(ImAxis.Y1, yFloor, yCeil, ImPlotCond.Always);
    if (_historyTickPositions != null && _historyTickLabels != null && _historyTickPositions.Length > 0)
      ImPlot.SetupAxisTicks(ImAxis.X1, ref _historyTickPositions[0], _historyTickPositions.Length, _historyTickLabels);

    if (fillColor is Vector4 fill)
    {
      ImPlot.PushStyleColor(ImPlotCol.Fill, fill);
      ImPlot.PlotShaded($"{seriesLabel}##Fill", ref xs[0], ref ys[0], xs.Length, yFloor);
      ImPlot.PopStyleColor();
    }

    ImPlot.PushStyleColor(ImPlotCol.Line, lineColor);
    ImPlot.PlotLine(seriesLabel, ref xs[0], ref ys[0], xs.Length);
    ImPlot.PopStyleColor();

    if (ImPlot.IsPlotHovered())
    {
      var mouse = ImPlot.GetPlotMousePos();
      var nearest = GilHistorySeries.FindNearestIndex(xs, mouse.X);
      if (nearest >= 0)
      {
        var ts = (long)xs[nearest];
        var dt = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime;
        ImGui.BeginTooltip();
        ImGui.Text(dt.ToString("g", CultureInfo.CurrentCulture));
        ImGui.Separator();
        ImGui.TextColored(lineColor, $"{seriesLabel}: {raw[nearest]:N0} gil");
        if (includeSplitTooltip && _playerRaw != null && _retainerRaw != null && nearest < _playerRaw.Length)
        {
          ImGui.TextDisabled($"Player: {_playerRaw[nearest]:N0} · Retainers: {_retainerRaw[nearest]:N0}");
          var delta = raw[nearest] - raw[0];
          ImGui.TextColored(ScroogeColors.ForDelta(delta), $"Since range start: {Format.SignedGil(delta)}");
        }
        ImGui.EndTooltip();
      }
    }

    ImPlot.EndPlot();
  }

  private void DrawDailyCashflowHeroPlot()
  {
    if (_cashflow is not { X.Length: > 0 } cf)
    {
      ImGui.TextDisabled("No earned transaction cashflow recorded in this range.");
      return;
    }

    if (ImPlot.BeginPlot("##PulseDailyCashflow", new Vector2(-1, 215f), ImPlotFlags.NoMouseText | ImPlotFlags.NoLegend))
    {
      ImPlot.SetupAxis(ImAxis.X1, "");
      ImPlot.SetupAxis(ImAxis.Y1, "", ImPlotAxisFlags.NoGridLines);
      ImPlot.SetupAxisFormat(ImAxis.Y1, cf.Format);
      ImPlot.SetupAxisLimits(ImAxis.X1, -0.6, cf.X.Length - 0.4, ImPlotCond.Always);
      ImPlot.SetupAxisLimits(ImAxis.Y1, 0.0, Math.Max(0.5, cf.MaxY * 1.12), ImPlotCond.Always);
      if (cf.TickPositions.Length > 0 && cf.TickLabels.Length > 0)
        ImPlot.SetupAxisTicks(ImAxis.X1, ref cf.TickPositions[0], cf.TickPositions.Length, cf.TickLabels);

      ImPlot.PushStyleColor(ImPlotCol.Fill, ScroogeColors.Info);
      ImPlot.PlotBars("##CfOther", ref cf.X[0], ref cf.TotalY[0], cf.X.Length, 0.68);
      ImPlot.PopStyleColor();

      ImPlot.PushStyleColor(ImPlotCol.Fill, ScroogeColors.Amber);
      ImPlot.PlotBars("##CfVendor", ref cf.X[0], ref cf.MbVendorY[0], cf.X.Length, 0.68);
      ImPlot.PopStyleColor();

      ImPlot.PushStyleColor(ImPlotCol.Fill, ScroogeColors.Earned);
      ImPlot.PlotBars("##CfMarketBoard", ref cf.X[0], ref cf.MbY[0], cf.X.Length, 0.68);
      ImPlot.PopStyleColor();

      if (ImPlot.IsPlotHovered())
      {
        var mouse = ImPlot.GetPlotMousePos();
        var idx = (int)Math.Round(mouse.X);
        if (idx >= 0 && idx < cf.Rows.Count)
        {
          var r = cf.Rows[idx];
          ImGui.BeginTooltip();
          if (DateTime.TryParseExact(r.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            ImGui.Text(dt.ToString("d", CultureInfo.CurrentCulture));
          else
            ImGui.Text(r.Date);
          ImGui.Separator();
          ImGui.TextColored(ScroogeColors.Earned, $"Market Board: +{r.MarketBoardGil:N0} ({r.SaleCount} sales)");
          if (r.VendorGil > 0) ImGui.TextColored(ScroogeColors.Amber, $"Vendor: +{r.VendorGil:N0}");
          if (r.OtherEarnedGil > 0) ImGui.TextColored(ScroogeColors.Info, $"Other earned: +{r.OtherEarnedGil:N0}");
          if (r.SpentGil > 0) ImGui.TextColored(ScroogeColors.Spent, $"Spent: -{r.SpentGil:N0}");
          ImGui.TextColored(ScroogeColors.ForDelta(r.NetGil), $"Net: {Format.SignedGil(r.NetGil)}");
          ImGui.EndTooltip();
        }
      }

      ImPlot.EndPlot();
    }

    DrawLegendSwatch(ScroogeColors.Earned, "Market Board");
    ImGui.SameLine(0, 14);
    DrawLegendSwatch(ScroogeColors.Amber, "Vendor");
    ImGui.SameLine(0, 14);
    DrawLegendSwatch(ScroogeColors.Info, "Other Earned");
    ImGui.SameLine(0, 16);
    ImGui.TextDisabled($"({cf.Rows.Count} day{(cf.Rows.Count == 1 ? "" : "s")})");
  }

  private void DrawPulseInsightsRow(PulseSnapshot pulse, long? since)
  {
    var wide = ImGui.GetContentRegionAvail().X >= 700f;
    if (wide && ImGui.BeginTable("##PulseInsights", 2, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();
      ImGui.TableNextColumn();
      DrawWhereGilCameFromCard(pulse, since);
      ImGui.TableNextColumn();
      DrawTopEarnersAndRhythmCard(pulse);
      ImGui.EndTable();
      return;
    }

    DrawWhereGilCameFromCard(pulse, since);
    ImGui.Spacing();
    DrawTopEarnersAndRhythmCard(pulse);
  }

  private void DrawWhereGilCameFromCard(PulseSnapshot pulse, long? since)
  {
    var rangeLabel = RangeLabels[_pulseTimeFilter];
    if (CountingHouseUi.BeginMetricCard("##PulseInsightLeft", 282f))
    {
      ImGui.TextColored(ScroogeColors.Header, $"Where The Gil Came From ({rangeLabel})");
      ImGui.Spacing();

      var cats = pulse.MacroCategories;
      var totalCatGil = cats.Sum(c => c.TotalGil);
      if (totalCatGil <= 0)
      {
        ImGui.TextDisabled("No sales or vendor income recorded in this range.");
        DrawDataRangeDisclaimer(since, _earliestTransaction.Get());
      }
      else
      {
        var displayCount = Math.Min(5, cats.Count);
        for (int i = 0; i < displayCount; i++)
        {
          var (label, count, gil) = cats[i];
          var frac = (float)((double)gil / totalCatGil);
          ImGui.BeginGroup();
          ImGui.Text(label);
          ImGui.SameLine(Math.Max(110f, ImGui.GetContentRegionAvail().X - 96f));
          CountingHouseUi.RightAligned($"{MoneyText.Compact(gil)} ({frac * 100:0}%)");
          CountingHouseUi.DrawHorizontalBar(frac, CategoryPalette[i % CategoryPalette.Length], height: 5f, rounding: 2f);
          ImGui.EndGroup();
          if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{label}: {gil:N0} gil across {count:N0} transactions");
        }
      }

      ImGui.Spacing();
      ImGui.Separator();
      ImGui.Spacing();

      ImGui.TextColored(ScroogeColors.Header, "Sale Ticket Mix (Pareto)");
      var pareto = pulse.Pareto;
      if (pareto.Sum(p => p.Count) == 0)
      {
        ImGui.TextDisabled("No market board sales in this range.");
      }
      else
      {
        ReadOnlySpan<(float Fraction, Vector4 Color)> segments =
        [
          (pareto[0].ShareFraction, ParetoColors[0]),
          (pareto[1].ShareFraction, ParetoColors[1]),
          (pareto[2].ShareFraction, ParetoColors[2]),
          (pareto[3].ShareFraction, ParetoColors[3]),
        ];
        CountingHouseUi.DrawStackedBar(segments, height: 10f, rounding: 3f);

        if (ImGui.BeginTable("##ParetoLegend", 2, ImGuiTableFlags.SizingStretchSame))
        {
          for (int row = 0; row < 2; row++)
          {
            ImGui.TableNextRow();
            for (int col = 0; col < 2; col++)
            {
              var idx = row * 2 + col;
              var t = pareto[idx];
              ImGui.TableNextColumn();
              ImGui.BeginGroup();
              DrawLegendSwatch(ParetoColors[idx], $"{t.Label}: {t.Count} ({t.ShareFraction * 100:0.#}%)");
              ImGui.EndGroup();
              if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{t.Label} tickets: {t.TotalGil:N0} gil across {t.Count:N0} sales ({t.ShareFraction * 100:0.0}% of MB revenue)");
            }
          }
          ImGui.EndTable();
        }
      }
    }
    CountingHouseUi.EndMetricCard();
  }

  private void DrawTopEarnersAndRhythmCard(PulseSnapshot pulse)
  {
    var rangeLabel = RangeLabels[_pulseTimeFilter];
    if (CountingHouseUi.BeginMetricCard("##PulseInsightRight", 282f))
    {
      ImGui.TextColored(ScroogeColors.Header, $"Top Earners ({rangeLabel})");
      if (pulse.TopItems.Count == 0)
      {
        ImGui.TextDisabled("No item sales recorded in this range.");
      }
      else if (ImGui.BeginTable("##TopEarners", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
      {
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 180);
        ImGui.TableSetupColumn("Sales", ImGuiTableColumnFlags.WidthFixed, 46);
        ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthFixed, 76);

        var showCount = Math.Min(5, pulse.TopItems.Count);
        for (int i = 0; i < showCount; i++)
        {
          var item = pulse.TopItems[i];
          ImGui.TableNextRow();
          ImGui.TableNextColumn();
          ImGui.Text(item.ItemName);
          if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{item.ItemName}: {item.TotalGil:N0} gil across {item.SaleCount} sale{(item.SaleCount == 1 ? "" : "s")}");
          ImGui.TableNextColumn();
          CountingHouseUi.RightAligned($"{item.SaleCount}", disabled: true);
          ImGui.TableNextColumn();
          CountingHouseUi.RightAligned(MoneyText.Compact(item.TotalGil), color: ScroogeColors.Gold);
        }
        ImGui.EndTable();
      }

      ImGui.Spacing();
      ImGui.Separator();
      ImGui.Spacing();

      ImGui.TextColored(ScroogeColors.Header, "Weekly Rhythm (Sun-Sat)");
      DrawWeeklyRhythmBars(pulse.DayOfWeek);
    }
    CountingHouseUi.EndMetricCard();
  }

  private static void DrawWeeklyRhythmBars(DayOfWeekSummary dow)
  {
    if (dow.TotalGil <= 0)
    {
      ImGui.TextDisabled("No earned transactions to plot weekday rhythm.");
      return;
    }

    var peakVal = dow.PeakDayIndex >= 0 ? dow.DayTotals[dow.PeakDayIndex] : 1L;
    var availW = Math.Max(140f, ImGui.GetContentRegionAvail().X);
    var gap = 6f;
    var colW = (availW - gap * 6f) / 7f;
    var maxBarH = 34f;
    var origin = ImGui.GetCursorScreenPos();
    var dl = ImGui.GetWindowDrawList();
    var mouse = ImGui.GetMousePos();
    var winHovered = ImGui.IsWindowHovered();
    int hoveredDay = -1;

    for (int i = 0; i < 7; i++)
    {
      var x0 = origin.X + i * (colW + gap);
      var x1 = x0 + colW;
      var frac = peakVal > 0 ? (float)((double)dow.DayTotals[i] / peakVal) : 0f;
      var barH = dow.DayTotals[i] > 0 ? Math.Max(4f, maxBarH * frac) : 2f;

      dl.AddRectFilled(
        new Vector2(x0, origin.Y),
        new Vector2(x1, origin.Y + maxBarH),
        ImGui.ColorConvertFloat4ToU32(ScroogeColors.BarTrack), 3f);

      var fillColor = i == dow.PeakDayIndex ? ScroogeColors.Gold : ScroogeColors.Info;
      dl.AddRectFilled(
        new Vector2(x0, origin.Y + maxBarH - barH),
        new Vector2(x1, origin.Y + maxBarH),
        ImGui.ColorConvertFloat4ToU32(fillColor), 3f);

      var dayText = CountingHouse.DayNames[i];
      var textSize = ImGui.CalcTextSize(dayText);
      var labelColor = i == dow.PeakDayIndex ? ScroogeColors.Gold : ScroogeColors.Muted;
      dl.AddText(
        new Vector2(x0 + (colW - textSize.X) * 0.5f, origin.Y + maxBarH + 2f),
        ImGui.ColorConvertFloat4ToU32(labelColor),
        dayText);

      if (winHovered && mouse.X >= x0 && mouse.X <= x1 && mouse.Y >= origin.Y && mouse.Y <= origin.Y + maxBarH + 16f)
        hoveredDay = i;
    }

    ImGui.Dummy(new Vector2(availW, maxBarH + 16f));

    if (hoveredDay >= 0)
      ImGui.SetTooltip($"{CountingHouse.DayNames[hoveredDay]}: {dow.DayTotals[hoveredDay]:N0} gil ({(double)dow.DayTotals[hoveredDay] / dow.TotalGil * 100:0.0}%)");

    if (dow.PeakDayIndex >= 0)
    {
      ImGui.TextDisabled(
        $"Peak: {CountingHouse.DayNames[dow.PeakDayIndex]} (+{MoneyText.Compact(dow.DayTotals[dow.PeakDayIndex])}) · Thu-Sat: {dow.ThuToSatShare * 100:0}%");
    }
  }

  private void DrawPulseDailyLedger(PulseSnapshot pulse, long? since)
  {
    var balanceByDate = new Dictionary<string, (long TotalGil, long Delta)>(StringComparer.Ordinal);
    foreach (var (date, totalGil, delta) in pulse.DailyBalances)
      balanceByDate[date] = (totalGil, delta);

    var cutoffDate = since.HasValue ? TodayNet.DayKey(since.Value) : null;

    var dates = new SortedSet<string>(StringComparer.Ordinal);
    var cfByDate = new Dictionary<string, DailyCashflowRow>(StringComparer.Ordinal);
    foreach (var r in pulse.DailyCashflow)
    {
      cfByDate[r.Date] = r;
      if (cutoffDate == null || string.CompareOrdinal(r.Date, cutoffDate) >= 0)
        dates.Add(r.Date);
    }
    foreach (var (date, _, _) in pulse.DailyBalances)
    {
      if (cutoffDate == null || string.CompareOrdinal(date, cutoffDate) >= 0)
        dates.Add(date);
    }

    if (dates.Count == 0)
    {
      ImGui.TextDisabled("No daily cashflow or balance history in this range.");
      DrawDataRangeDisclaimer(since, _earliestTransaction.Get());
      return;
    }

    var dateList = dates.Reverse().ToList();
    var culture = CultureInfo.CurrentCulture;
    var earliest = _earliestTransaction.Get();
    var hasDisclaimer = HasDataRangeDisclaimer(since, earliest);
    var tableHeight = Math.Max(160f, ImGui.GetContentRegionAvail().Y - (hasDisclaimer ? 28f : 4f));

    if (ImGui.BeginTable("DailyLedger", 6,
        ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY,
        new Vector2(-1, tableHeight)))
    {
      ImGui.TableSetupColumn("Date", ImGuiTableColumnFlags.WidthStretch, 95);
      ImGui.TableSetupColumn("Market Board", ImGuiTableColumnFlags.WidthStretch, 110);
      ImGui.TableSetupColumn("Vendor", ImGuiTableColumnFlags.WidthStretch, 95);
      ImGui.TableSetupColumn("Spent", ImGuiTableColumnFlags.WidthStretch, 95);
      ImGui.TableSetupColumn("Net (Book)", ImGuiTableColumnFlags.WidthStretch, 105);
      ImGui.TableSetupColumn("End Balance", ImGuiTableColumnFlags.WidthStretch, 120);
      ImGui.TableSetupScrollFreeze(0, 1);
      ImGui.TableHeadersRow();

      foreach (var d in dateList)
      {
        cfByDate.TryGetValue(d, out var cf);
        var hasBal = balanceByDate.TryGetValue(d, out var bal);
        var dt = DateTime.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        ImGui.TableNextRow();
        ImGui.TableNextColumn(); ImGui.Text(dt.ToString("d", culture));
        ImGui.TableNextColumn(); CountingHouseUi.RightAligned(cf.MarketBoardGil > 0 ? Format.SignedGil(cf.MarketBoardGil) : "-", disabled: cf.MarketBoardGil == 0, color: cf.MarketBoardGil > 0 ? ScroogeColors.Earned : null);
        ImGui.TableNextColumn(); CountingHouseUi.RightAligned(cf.VendorGil > 0 ? Format.SignedGil(cf.VendorGil) : "-", disabled: cf.VendorGil == 0, color: cf.VendorGil > 0 ? ScroogeColors.Amber : null);
        ImGui.TableNextColumn(); CountingHouseUi.RightAligned(cf.SpentGil > 0 ? Format.SignedGil(-cf.SpentGil) : "-", disabled: cf.SpentGil == 0, color: cf.SpentGil > 0 ? ScroogeColors.Spent : null);
        ImGui.TableNextColumn();
        if (cf.TotalEarnedGil == 0 && cf.SpentGil == 0)
          CountingHouseUi.RightAligned("-", disabled: true);
        else
          CountingHouseUi.RightAligned(Format.SignedGil(cf.NetGil), color: ScroogeColors.ForDelta(cf.NetGil));

        ImGui.TableNextColumn();
        CountingHouseUi.RightAligned(hasBal ? Format.Gil(bal.TotalGil) : "-", disabled: !hasBal);
      }

      ImGui.EndTable();
    }

    DrawDataRangeDisclaimer(since, earliest);
  }

  private static void DrawLegendSwatch(Vector4 color, string text)
  {
    var p = ImGui.GetCursorScreenPos();
    var lineH = ImGui.GetTextLineHeight();
    var boxY = p.Y + (lineH - 8f) * 0.5f;
    ImGui.GetWindowDrawList().AddRectFilled(
      new Vector2(p.X, boxY),
      new Vector2(p.X + 8f, boxY + 8f),
      ImGui.ColorConvertFloat4ToU32(color), 2f);
    ImGui.Dummy(new Vector2(8f, lineH));
    ImGui.SameLine(0, 6);
    ImGui.Text(text);
  }

  // ---- Series Builders ----

  private void RefreshGilHistory(long? since)
  {
    Svc.Log.Debug("[GilHistory] Refreshing history data");
    _rawHistoryRows = GilStorage.GetTotalGilHistory();
    _historyLastRefresh = Plugin.Clock.UtcNow.LocalDateTime;
    _historyTabWasOpen = true;
    RebuildGilHistorySeries(since);
    Svc.Log.Information(
      $"[GilHistory] Loaded {_rawHistoryRows.Count} rows; " +
      $"carried-forward={_historyCarried}; plotted={_historyX?.Length ?? 0}; " +
      $"formats: total={_totalFormat}, player={_playerFormat}, retainer={_retainerFormat}");
  }

  private void RebuildGilHistorySeries(long? since)
  {
    var series = GilHistorySeries.Build(_rawHistoryRows ?? [], since);
    var count = series.Points.Count;
    _historyCarried = series.CarriedCount;

    if (count > 0)
    {
      _historyX = new double[count];
      _totalRaw = new long[count];
      _playerRaw = new long[count];
      _retainerRaw = new long[count];

      for (int i = 0; i < count; i++)
      {
        var pt = series.Points[i];
        _historyX[i] = pt.Timestamp;
        _playerRaw[i] = pt.PlayerGil;
        _retainerRaw[i] = pt.RetainerGil;
        _totalRaw[i] = pt.TotalGil;
      }

      (_totalY, _totalFormat) = GilHistorySeries.BuildScaled(_totalRaw);
      (_playerY, _playerFormat) = GilHistorySeries.BuildScaled(_playerRaw);
      (_retainerY, _retainerFormat) = GilHistorySeries.BuildScaled(_retainerRaw);
    }
    else
    {
      _historyX = [];
      _totalRaw = _playerRaw = _retainerRaw = [];
      _totalY = _playerY = _retainerY = [];
      _totalFormat = _playerFormat = _retainerFormat = "%.0f";
    }

    (_historyTickPositions, _historyTickLabels) = _historyX.Length >= 2
      ? GilHistorySeries.BuildHistoryXAxisTicks(_historyX, TimeZoneInfo.Local, CultureInfo.CurrentCulture)
      : (null, null);
  }

  private void RebuildCashflowArrays(List<DailyCashflowRow> rows, int filterIndex, DateTime today)
    => _cashflow = GilHistorySeries.BuildDailyCashflow(rows, RangeDays(filterIndex), today, CultureInfo.CurrentCulture);
}
