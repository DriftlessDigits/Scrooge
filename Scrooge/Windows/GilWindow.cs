using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using ECommons.DalamudServices;

namespace Scrooge.Windows;

/// <summary>
/// Gil Dashboard window ("The Counting House"): Masthead + four rooms
/// (<c>Pulse</c>, <c>Retainers &amp; Listings</c>, <c>Ventures &amp; Desynth</c>, <c>Activity</c>).
///
/// <para>THE SHELL. Owns the window lifecycle, compact Masthead (money line,
/// clickable goal strip, world readouts + Round door), and the 4-room tab
/// dispatch. Each room owns its own caches and state in <c>GilWindow.&lt;Room&gt;.cs</c>;
/// shared UI primitives live in <see cref="CountingHouseUi"/>, and dashboard range,
/// pager, disclaimer, and tooltip helpers live in <c>GilWindow.Shared.cs</c>.</para>
/// </summary>
internal sealed partial class GilWindow : Window
{
  private bool _selectPulse;
  private bool _selectFleet;
  private bool _selectVenturesDesynth;

  /// <summary>Opens the dashboard on the Pulse tab.</summary>
  internal void OpenOnPulse()
  {
    _selectPulse = true;
    IsOpen = true;
  }

  /// <summary>Opens the dashboard on the Pulse tab (alias for legacy /scrooge books door).</summary>
  internal void OpenOnBooks() => OpenOnPulse();

  /// <summary>Invalidates cached Activity data when the dashboard opens so new transactions appear immediately.</summary>
  public override void OnOpen()
  {
    _cachedSources = null;
    _transactions.Invalidate();
  }

  public GilWindow() : base("Scrooge - Gil Dashboard")
  {
    Size = new Vector2(980, 720);
    SizeCondition = ImGuiCond.FirstUseEver;
    SizeConstraints = new WindowSizeConstraints
    {
      MinimumSize = new Vector2(460, 360),
      MaximumSize = new Vector2(1300, 1800)
    };

    // The dashboard is the front door; settings live behind the cog.
    TitleBarButtons.Add(new TitleBarButton
    {
      Icon = Dalamud.Interface.FontAwesomeIcon.Cog,
      IconOffset = new Vector2(2, 1),
      Click = _ => Plugin.ConfigWindow.Toggle(),
      ShowTooltip = () =>
      {
        ImGui.BeginTooltip();
        ImGui.Text("Scrooge settings");
        ImGui.EndTooltip();
      },
    });

    _desynth = new TabCache<DesynthView>(() =>
    {
      var store = Plugin.DesynthYieldStore!;
      var since = SinceForDesynth(_desynthTimeFilter, Plugin.Clock.UnixSeconds());
      return new DesynthView(
        store.ReadSourceSummary(since),
        store.ReadRecent(DesynthPageSize, _desynthPage * DesynthPageSize),
        store.Count(),
        GilStorage.GetLastSalePrices());
    }, TabCache.Tab, Plugin.Clock);

    _ventures = new TabCache<VenturesView>(() =>
    {
      List<(long CapturedAt, string Retainer, uint ItemId, int Quantity, bool IsHq,
        uint? VentureId, int? VentureCost, string? VentureCategory)> rows;
      try { rows = GilStorage.GetVentureReturns(VentureReturns.WindowDays); }
      catch { rows = []; }

      var lastSales = VentureReturns.ReadLastSalePrices();
      var viewRows = new List<VentureReturnRow>(rows.Count);
      foreach (var r in rows)
      {
        var estimatedValue = VentureReturns.EstimatedTotalValue(r.ItemId, r.IsHq, r.Quantity, lastSales);
        viewRows.Add(new VentureReturnRow(
          r.CapturedAt,
          r.Retainer,
          Format.Hq(GilTracker.GetItemName(r.ItemId), r.IsHq),
          r.Quantity,
          estimatedValue));
      }

      return new VenturesView(viewRows, GilStorage.MeasureWeeklyVentureBurn(), VentureReturns.BurnPerDay());
    }, TabCache.Tab, Plugin.Clock);

    _transactions = new TabCache<(int, List<TransactionRecord>)>(() =>
    {
      var dir = _txnDirectionFilter switch { 1 => "earned", 2 => "spent", _ => null };
      var src = _cachedSources is { } sources && _txnSourceFilter > 0 && _txnSourceFilter <= sources.Count
        ? sources[_txnSourceFilter - 1]
        : null;
      var since = SinceFor(_txnTimeFilter, Plugin.Clock.UnixSeconds());
      return (GilStorage.GetTransactionCount(dir, src, since),
              GilStorage.GetTransactions(dir, src, since, TxnPageSize, _txnPage * TxnPageSize));
    }, TabCache.OnDemand, Plugin.Clock);

    _recentSales = new TabCache<(int, int, List<SaleRecord>)>(() =>
    {
      var since = SinceFor(_salesTimeFilter, Plugin.Clock.UnixSeconds());
      return (GilStorage.GetPendingSaleCount(),
              GilStorage.GetRecentSaleCount(since),
              GilStorage.GetRecentSales(SalesPageSize, _salesPage * SalesPageSize, since));
    }, TabCache.Tab, Plugin.Clock);
  }

  private readonly TabCache<(GilSnapshot? Snapshot, int PendingCount)> _headline =
    new(() => (GilStorage.GetLatestSnapshot(), GilStorage.GetPendingSaleCount()), TabCache.Headline, Plugin.Clock);

  private readonly TabCache<long> _todayNet =
    new(() => TodayNet.ComputeTodayNet(GilStorage.Connection, Plugin.Clock), TabCache.Headline, Plugin.Clock);
  private readonly TabCache<long> _trailing30dNet = new(ComputeTrailing30dNet, TabCache.Headline, Plugin.Clock);

  private GilSnapshot? _cachedSnapshot;
  private int _cachedPendingCount;
  private long _cachedTodayNet;
  private long _cachedTrailing30dNet;

  private readonly TabCache<long?> _earliestTransaction =
    new(GilStorage.GetEarliestTransactionTimestamp, TabCache.Tab, Plugin.Clock);

  public override void Draw()
  {
    // Storage failed closed at startup - render an error notice instead of querying.
    if (!GilStorage.StorageAvailable)
    {
      ImGui.TextColored(ScroogeColors.Warning,
        "Gil storage is unavailable this session - the database failed to open or migrate.");
      ImGui.TextDisabled("See the Dalamud log for the failure, then /xlplugins reload Scrooge.");
      return;
    }

    DrawColdStartCard();

    (_cachedSnapshot, _cachedPendingCount) = _headline.Get();
    _cachedTodayNet = _todayNet.Get();
    _cachedTrailing30dNet = _trailing30dNet.Get();

    DrawMasthead();

    ImGui.Spacing();
    if (ImGui.BeginTabBar("##GilTabs"))
    {
      var pulseFlags = _selectPulse ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
      _selectPulse = false;
      if (ImGui.BeginTabItem("Pulse", pulseFlags))
      {
        DrawPulseTab();
        ImGui.EndTabItem();
      }

      var fleetFlags = _selectFleet ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
      _selectFleet = false;
      if (ImGui.BeginTabItem("Retainers & Listings", fleetFlags))
      {
        DrawFleetTab();
        ImGui.EndTabItem();
      }

      var enginesFlags = _selectVenturesDesynth ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
      _selectVenturesDesynth = false;
      if (ImGui.BeginTabItem("Ventures & Desynth", enginesFlags))
      {
        DrawEnginesTab();
        ImGui.EndTabItem();
      }

      if (ImGui.BeginTabItem("Activity"))
      {
        DrawActivityTab();
        ImGui.EndTabItem();
      }

      ImGui.EndTabBar();
    }
  }

  /// <summary>
  /// Compact Counting House Masthead: total gil + today's movement + player/retainer split +
  /// pending indicator + Open Rounds door, clickable 3-bar goal strip with pace, and world readouts.
  /// </summary>
  private void DrawMasthead()
  {
    var snap = _cachedSnapshot;
    var availX = ImGui.GetContentRegionAvail().X;

    if (availX >= 520f && ImGui.BeginTable("##MastheadTop", 2, ImGuiTableFlags.SizingStretchProp))
    {
      ImGui.TableSetupColumn("Money", ImGuiTableColumnFlags.WidthStretch, 1f);
      ImGui.TableSetupColumn("Door", ImGuiTableColumnFlags.WidthFixed, 145f);
      ImGui.TableNextRow();

      ImGui.TableNextColumn();
      DrawMoneySummaryLine(snap, ImGui.GetContentRegionAvail().X);

      ImGui.TableNextColumn();
      Plugin.Accountant.DrawDashboardRoundButton(fillWidth: true);

      ImGui.EndTable();
    }
    else
    {
      DrawMoneySummaryLine(snap, availX);
      Plugin.Accountant.DrawDashboardRoundButton(fillWidth: false);
    }

    if (snap != null)
    {
      var goals = GilGoals.GetProgress(snap);
      if (goals.Count > 0)
      {
        ImGui.Spacing();
        if (goals.Count > 1 && availX >= 640f
            && ImGui.BeginTable("##HeaderGoals", goals.Count, ImGuiTableFlags.SizingStretchSame))
        {
          ImGui.TableNextRow();
          foreach (var g in goals)
          {
            ImGui.TableNextColumn();
            DrawClickableGoalBar(g, snap);
          }
          ImGui.EndTable();
        }
        else
        {
          foreach (var g in goals)
            DrawClickableGoalBar(g, snap);
        }
      }
    }

    ImGui.Separator();
    Plugin.Accountant.DrawDashboardStrip(includeButton: false);
    ImGui.Separator();
  }

  private void DrawMoneySummaryLine(GilSnapshot? snap, float availX)
  {
    if (snap == null)
    {
      ImGui.TextDisabled("No data yet - run a Round to start tracking.");
      return;
    }

    var retainerTotal = snap.RetainerGil.Values.Sum();

    ImGui.SetWindowFontScale(1.30f);
    ImGui.TextColored(ScroogeColors.Gold, Format.GilIcon(snap.TotalGil));
    ImGui.SetWindowFontScale(1f);

    if (availX >= 480f) ImGui.SameLine(0, 18);
    if (_cachedTodayNet == 0)
      ImGui.TextDisabled("Today: no movement");
    else
      ImGui.TextColored(ScroogeColors.ForDelta(_cachedTodayNet), $"Today: {Format.SignedGil(_cachedTodayNet)}");
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip("Gains minus losses booked since midnight. Retainer sales count the second they sell, not when the bell next reads the balance.");

    ImGui.SameLine(0, 14);
    if (_cachedPendingCount > 0)
    {
      ImGui.TextColored(ScroogeColors.Warning, $"Pending: {_cachedPendingCount}");
      if (ImGui.IsItemHovered())
        ImGui.SetTooltip($"{_cachedPendingCount} unconfirmed {(_cachedPendingCount == 1 ? "sale" : "sales")} - visit a summoning bell to confirm retainer and buyer details.");
    }
    else
    {
      ImGui.TextDisabled("Pending: 0");
    }

    if (availX >= 700f) ImGui.SameLine(0, 16);
    ImGui.TextDisabled($"Player {Format.Gil(snap.PlayerGil)} | Retainers {Format.Gil(retainerTotal)}");
    if (ImGui.IsItemHovered() && snap.RetainerGil.Count > 0)
    {
      ImGui.BeginTooltip();
      var goal = Plugin.Configuration.GoalPerRetainer;
      foreach (var (name, gil) in snap.RetainerGil.OrderByDescending(r => r.Value))
      {
        if (goal > 0 && gil >= goal)
          ImGui.TextColored(ScroogeColors.Earned, $"{name}: {gil:N0}");
        else
          ImGui.Text($"{name}: {gil:N0}");
      }
      if (goal > 0)
      {
        ImGui.Separator();
        ImGui.TextDisabled($"Green = at the {goal:N0} bank mark");
      }
      ImGui.EndTooltip();
    }
  }

  private void DrawClickableGoalBar(GilGoals.GoalProgress g, GilSnapshot snap)
  {
    var label = g.Label;
    if (!g.Achieved && g.Label.StartsWith("Total worth:", StringComparison.Ordinal))
    {
      var paceDays = CountingHouse.ComputeGoalPaceDays(
        snap.TotalGil, Plugin.Configuration.GoalTotalGil, _cachedTrailing30dNet, 30);
      if (paceDays is int days)
        label += $" (~{days}d)";
    }

    ImGui.BeginGroup();
    var labelColor = g.Achieved ? ScroogeColors.Earned : ScroogeColors.Muted;
    ImGui.TextColored(labelColor, $"{label} · {g.Fraction * 100:0}%");
    CountingHouseUi.DrawHorizontalBar(g.Fraction, g.Achieved ? ScroogeColors.Earned : ScroogeColors.Gold, height: 4f, rounding: 2f);
    ImGui.EndGroup();

    if (ImGui.IsItemHovered())
      ImGui.SetTooltip("Click to edit goals and view milestones.");
    if (ImGui.IsItemClicked())
    {
      _selectPulse = true;
      _pulseView = 2;
    }
  }

  private static long ComputeTrailing30dNet()
  {
    var since = Durations.DaysAgo(Plugin.Clock.UnixSeconds(), 30);
    var split = GilSources.SplitRows(GilStorage.GetEarnedVsSpent(since));
    return split.Earned.Sum(e => e.Total) - split.Spent.Sum(s => s.Total);
  }
}
