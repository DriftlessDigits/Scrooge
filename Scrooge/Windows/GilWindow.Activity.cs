using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>
/// The ACTIVITY room - unified transactions log with quick view pills:
/// All | Sales | By Category | Book Health.
/// </summary>
internal sealed partial class GilWindow
{
  private static readonly string[] ActivityViewLabels = ["All", "Sales", "By Category", "Book Health"];
  private static readonly string[] ActivityDirectionLabels = ["All", "Earned", "Spent"];
  private static readonly string[] ActivityTimeLabels = ["7 days", "30 days", "90 days", "All time"];

  private sealed record BookHealthSnapshot(
    List<(string Direction, string Source, long Total, int Count)> EarnedVsSpent,
    long? SnapshotDelta,
    int PendingSales);

  private readonly TabCache<(int TotalCount, List<TransactionRecord> Rows)> _transactions;
  private readonly TabCache<(int PendingCount, int TotalCount, List<SaleRecord> Sales)> _recentSales;
  private readonly TabCache<List<(string MacroGroup, string MainGroup, string Category, int Count, long Gil)>> _categories =
    new(() => GilStorage.GetCategoryTree(Durations.DaysAgo(Plugin.Clock.UnixSeconds(), 30)),
        TabCache.Tab, Plugin.Clock);

  private TabCache<BookHealthSnapshot>? _bookHealthCache;
  private TabCache<BookHealthSnapshot> BookHealthCache => _bookHealthCache ??= new(() =>
  {
    var since = SinceFor(_bookHealthTimeFilter, Plugin.Clock.UnixSeconds());
    return new BookHealthSnapshot(
      GilStorage.GetEarnedVsSpent(since),
      GilStorage.GetSnapshotDeltaInWindow(since),
      GilStorage.GetPendingSaleCount());
  }, TabCache.Tab, Plugin.Clock);

  private int _activityView; // 0=All, 1=Sales, 2=By Category, 3=Book Health

  // All view state
  private List<string>? _cachedSources;
  private int _txnDirectionFilter; // 0=All, 1=Earned, 2=Spent
  private int _txnSourceFilter;    // 0=All, 1+=source index
  private int _prevDirectionFilter = -1;
  private int _prevSourceFilter = -1;
  private int _txnPage;
  private int _txnTimeFilter; // 0=7d, 1=30d, 2=90d, 3=All
  private int _prevTimeFilter = -1;
  private const int TxnPageSize = 25;

  // Sales view state
  private int _salesTimeFilter = 3; // 0=7d, 1=30d, 2=90d, 3=All
  private int _prevSalesTimeFilter = -1;
  private int _salesPage;
  private const int SalesPageSize = 25;

  // Book Health state
  private int _bookHealthTimeFilter = 1; // 0=7d, 1=30d, 2=90d, 3=All
  private int _prevBookHealthTimeFilter = -1;

  private void DrawActivityTab()
  {
    CountingHouseUi.DrawPillBar("ActivityView", ActivityViewLabels, ref _activityView);
    ImGui.Separator();
    ImGui.Spacing();

    switch (_activityView)
    {
      case 0:
        DrawActivityAllView();
        break;
      case 1:
        DrawActivitySalesView();
        break;
      case 2:
        DrawActivityCategoryView();
        break;
      case 3:
        DrawActivityBookHealthView();
        break;
    }
  }

  private void DrawActivityAllView()
  {
    _cachedSources ??= GilStorage.GetDistinctSources();
    if (_txnSourceFilter > _cachedSources.Count)
      _txnSourceFilter = 0;

    ImGui.SetNextItemWidth(100);
    ImGui.Combo("##Direction", ref _txnDirectionFilter, ActivityDirectionLabels, ActivityDirectionLabels.Length);
    ImGui.SameLine();

    var sourceLabels = new string[_cachedSources.Count + 1];
    sourceLabels[0] = "All Sources";
    for (int i = 0; i < _cachedSources.Count; i++)
      sourceLabels[i + 1] = GilSources.Label(_cachedSources[i]);
    ImGui.SetNextItemWidth(150);
    ImGui.Combo("##Source", ref _txnSourceFilter, sourceLabels, sourceLabels.Length);
    ImGui.SameLine();

    ImGui.SetNextItemWidth(100);
    ImGui.Combo("##Time", ref _txnTimeFilter, ActivityTimeLabels, ActivityTimeLabels.Length);

    var now = Plugin.Clock.UnixSeconds();
    var since = SinceFor(_txnTimeFilter, now);

    if (_txnDirectionFilter != _prevDirectionFilter
        || _txnSourceFilter != _prevSourceFilter
        || _txnTimeFilter != _prevTimeFilter)
    {
      _txnPage = 0;
      _prevDirectionFilter = _txnDirectionFilter;
      _prevSourceFilter = _txnSourceFilter;
      _prevTimeFilter = _txnTimeFilter;
      _transactions.Invalidate();
    }

    var (txnTotalCount, transactions) = _transactions.Get();

    if (transactions.Count == 0)
    {
      ImGui.TextDisabled("No transactions found.");
      return;
    }

    var culture = System.Globalization.CultureInfo.CurrentCulture;
    var earliest = _earliestTransaction.Get();
    var showDisclaimer = HasDataRangeDisclaimer(since, earliest);
    var reservedHeight = showDisclaimer ? 50f : 30f;
    var tableHeight = Math.Max(140f, ImGui.GetContentRegionAvail().Y - reservedHeight);
    if (ImGui.BeginTable("Transactions", 5,
        ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Sortable | ImGuiTableFlags.ScrollY,
        new Vector2(-1, tableHeight)))
    {
      ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending | ImGuiTableColumnFlags.WidthStretch, 110);
      ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthStretch, 100);
      ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 150);
      ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.WidthStretch, 100);
      ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 55);
      ImGui.TableSetupScrollFreeze(0, 1);
      ImGui.TableHeadersRow();

      var (col, asc) = TableSort.Spec();
      var sorted = col switch
      {
        1 => TableSort.Order(transactions, t => t.Source, asc),
        2 => TableSort.Order(transactions, t => t.ItemName, asc),
        3 => TableSort.Order(transactions, t => t.Amount, asc),
        4 => TableSort.Order(transactions, t => t.Quantity, asc),
        _ => TableSort.Order(transactions, t => t.Timestamp, asc),
      };

      foreach (var txn in sorted)
      {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.Text(txn.LocalTime.ToString("g", culture));
        ImGui.TableNextColumn();
        ImGui.Text(GilSources.Label(txn.Source));
        ImGui.TableNextColumn();
        var name = string.IsNullOrEmpty(txn.ItemName) ? "-" : txn.ItemName;
        ImGui.Text(name);
        DrawCategoryChainTooltipIfHovered(txn.Category);
        ImGui.TableNextColumn();
        var signedAmount = txn.Direction == "earned" ? txn.Amount : -txn.Amount;
        CountingHouseUi.RightAligned(Format.SignedGil(signedAmount), color: ScroogeColors.ForDelta(signedAmount));
        ImGui.TableNextColumn();
        CountingHouseUi.RightAligned(txn.Quantity > 1 ? $"x{txn.Quantity}" : "");
      }

      ImGui.EndTable();
    }

    DrawDataRangeDisclaimer(since, earliest);

    if (Pager("Txn", ref _txnPage, txnTotalCount, TxnPageSize))
      _transactions.Invalidate();
  }

  private void DrawActivitySalesView()
  {
    ImGui.SetNextItemWidth(100);
    ImGui.Combo("##SalesTime", ref _salesTimeFilter, ActivityTimeLabels, ActivityTimeLabels.Length);

    var now = Plugin.Clock.UnixSeconds();
    var since = SinceFor(_salesTimeFilter, now);
    if (_salesTimeFilter != _prevSalesTimeFilter)
    {
      _salesPage = 0;
      _prevSalesTimeFilter = _salesTimeFilter;
      _recentSales.Invalidate();
    }

    var (pendingCount, totalCount, recentSales) = _recentSales.Get();
    if (pendingCount > 0)
    {
      ImGui.SameLine(0, 16);
      ImGui.TextDisabled($"{pendingCount} pending, marked * below - visit a summoning bell to confirm retainer and buyer.");
    }

    if (recentSales.Count == 0)
    {
      ImGui.Spacing();
      ImGui.TextDisabled("No retainer sales recorded yet.");
      return;
    }

    ImGui.Spacing();
    var tableHeight = Math.Max(140f, ImGui.GetContentRegionAvail().Y - 30f);
    if (ImGui.BeginTable("RecentSales", 6,
        ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Sortable | ImGuiTableFlags.ScrollY,
        new Vector2(-1, tableHeight)))
    {
      ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 200);
      ImGui.TableSetupColumn("Retainer", ImGuiTableColumnFlags.WidthFixed, 105);
      ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 45);
      ImGui.TableSetupColumn("Price", ImGuiTableColumnFlags.WidthFixed, 90);
      ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthFixed, 95);
      ImGui.TableSetupColumn("When",
        ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending | ImGuiTableColumnFlags.WidthFixed, 95);
      ImGui.TableSetupScrollFreeze(0, 1);
      ImGui.TableHeadersRow();

      var (col, asc) = TableSort.Spec();
      recentSales = col switch
      {
        0 => TableSort.Order(recentSales, s => s.ItemName, asc),
        1 => TableSort.Order(recentSales, s => s.RetainerName, asc),
        2 => TableSort.Order(recentSales, s => s.Quantity, asc),
        3 => TableSort.Order(recentSales, s => s.UnitPrice, asc),
        4 => TableSort.Order(recentSales, s => s.TotalGil, asc),
        _ => TableSort.Order(recentSales, s => s.SaleTimestamp, asc),
      };

      foreach (var sale in recentSales)
      {
        ImGui.TableNextRow();
        var itemLabel = Format.Hq(sale.ItemName, sale.IsHQ);
        if (sale.IsPending) itemLabel += " *";

        ImGui.TableNextColumn();
        if (sale.IsPending) ImGui.TextDisabled(itemLabel); else ImGui.Text(itemLabel);
        DrawCategoryChainTooltipIfHovered(sale.Category);

        ImGui.TableNextColumn();
        var retainer = string.IsNullOrEmpty(sale.RetainerName) ? "-" : sale.RetainerName;
        if (sale.IsPending) ImGui.TextDisabled(retainer); else ImGui.Text(retainer);

        ImGui.TableNextColumn();
        CountingHouseUi.RightAligned($"x{sale.Quantity}", disabled: sale.IsPending);

        ImGui.TableNextColumn();
        CountingHouseUi.RightAligned($"{sale.UnitPrice:N0}", disabled: sale.IsPending);

        ImGui.TableNextColumn();
        CountingHouseUi.RightAligned($"{sale.TotalGil:N0}", disabled: sale.IsPending);

        ImGui.TableNextColumn();
        CountingHouseUi.RightAligned(OnMarket.RelativeAt(sale.SaleTimestamp, now), disabled: sale.IsPending);
      }

      ImGui.EndTable();
    }

    if (Pager("Sales", ref _salesPage, totalCount, SalesPageSize))
      _recentSales.Invalidate();
  }

  private void DrawActivityCategoryView()
  {
    ImGui.TextDisabled("Last 30 days");
    ImGui.Spacing();

    var tree = _categories.Get();
    if (tree.Count == 0)
    {
      ImGui.TextDisabled("No category data yet.");
      return;
    }

    var macroGroups = tree
      .Where(r => !string.IsNullOrEmpty(r.MacroGroup))
      .GroupBy(r => r.MacroGroup)
      .OrderByDescending(g => g.Sum(r => r.Gil))
      .Select(g => (Group: g.Key, Count: g.Sum(r => r.Count), Gil: g.Sum(r => r.Gil)))
      .ToList();

    var unmapped = tree.Where(r => string.IsNullOrEmpty(r.MacroGroup)).ToList();
    if (unmapped.Count > 0)
      macroGroups.Add(("Uncategorized", unmapped.Sum(r => r.Count), unmapped.Sum(r => r.Gil)));

    if (ImGui.BeginChild("##CategoryTreeScroll", new Vector2(0, Math.Max(140f, ImGui.GetContentRegionAvail().Y)), false))
    {
      if (ImGui.CollapsingHeader("By Group", ImGuiTreeNodeFlags.DefaultOpen))
      {
        if (ImGui.BeginTable("CatMacro", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Sortable))
        {
          ImGui.TableSetupColumn("Group", ImGuiTableColumnFlags.WidthStretch, 150);
          ImGui.TableSetupColumn("Sales", ImGuiTableColumnFlags.WidthFixed, 65);
          ImGui.TableSetupColumn("Total Gil", ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.WidthFixed, 110);
          ImGui.TableHeadersRow();

          var (col, asc) = TableSort.Spec();
          macroGroups = col switch
          {
            1 => TableSort.Order(macroGroups, g => g.Count, asc),
            2 => TableSort.Order(macroGroups, g => g.Gil, asc),
            _ => TableSort.Order(macroGroups, g => g.Group, asc),
          };

          foreach (var g in macroGroups)
          {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.Text(g.Group);
            ImGui.TableNextColumn(); CountingHouseUi.RightAligned($"{g.Count}");
            ImGui.TableNextColumn(); CountingHouseUi.RightAligned($"{g.Gil:N0}");
          }

          ImGui.EndTable();
        }
      }

      ImGui.Spacing();
      var mainGroups = tree
        .GroupBy(r => r.MainGroup)
        .OrderByDescending(g => g.Sum(r => r.Gil));

      if (ImGui.CollapsingHeader("By Category", ImGuiTreeNodeFlags.DefaultOpen))
      {
        if (ImGui.BeginTable("CatMain", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
        {
          ImGui.TableSetupColumn("Category", ImGuiTableColumnFlags.WidthStretch, 150);
          ImGui.TableSetupColumn("Sales", ImGuiTableColumnFlags.WidthFixed, 65);
          ImGui.TableSetupColumn("Total Gil", ImGuiTableColumnFlags.WidthFixed, 110);
          ImGui.TableHeadersRow();

          foreach (var g in mainGroups)
          {
            var macro = g.Select(r => r.MacroGroup).FirstOrDefault(m => !string.IsNullOrEmpty(m)) ?? "";
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.Text(g.Key);
            DrawParentChainTooltipIfHovered(macro);
            ImGui.TableNextColumn(); CountingHouseUi.RightAligned($"{g.Sum(r => r.Count)}");
            ImGui.TableNextColumn(); CountingHouseUi.RightAligned($"{g.Sum(r => r.Gil):N0}");
          }

          ImGui.EndTable();
        }
      }

      ImGui.Spacing();
      if (ImGui.CollapsingHeader("By Item Type", ImGuiTreeNodeFlags.DefaultOpen))
      {
        if (ImGui.BeginTable("CatMicro", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
        {
          ImGui.TableSetupColumn("Item Category", ImGuiTableColumnFlags.WidthStretch, 150);
          ImGui.TableSetupColumn("Sales", ImGuiTableColumnFlags.WidthFixed, 65);
          ImGui.TableSetupColumn("Total Gil", ImGuiTableColumnFlags.WidthFixed, 110);
          ImGui.TableHeadersRow();

          foreach (var row in tree.OrderByDescending(r => r.Gil))
          {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.Text(row.Category);
            DrawParentChainTooltipIfHovered(row.MainGroup, row.MacroGroup);
            ImGui.TableNextColumn(); CountingHouseUi.RightAligned($"{row.Count}");
            ImGui.TableNextColumn(); CountingHouseUi.RightAligned($"{row.Gil:N0}");
          }

          ImGui.EndTable();
        }
      }
    }
    ImGui.EndChild();
  }

  private void DrawActivityBookHealthView()
  {
    ImGui.TextDisabled("Range:");
    ImGui.SameLine(0, 8);
    CountingHouseUi.DrawPillBar("BookHealthTime", RangeLabels, ref _bookHealthTimeFilter);

    if (_bookHealthTimeFilter != _prevBookHealthTimeFilter)
    {
      _prevBookHealthTimeFilter = _bookHealthTimeFilter;
      BookHealthCache.Invalidate();
    }

    var since = SinceFor(_bookHealthTimeFilter, Plugin.Clock.UnixSeconds());
    var health = BookHealthCache.Get();
    var split = GilSources.SplitRows(health.EarnedVsSpent);
    var totalEarned = split.Earned.Sum(e => e.Total);
    var totalSpent = split.Spent.Sum(s => s.Total);
    var txNet = totalEarned - totalSpent;
    var tieOut = CountingHouse.ComputeTieOut(txNet, health.SnapshotDelta);

    ImGui.SameLine(0, 18);
    ImGui.TextDisabled($"Pending chat sales: {health.PendingSales}");

    ImGui.Spacing();

    if (ImGui.BeginTable("##BookHealthCards", 3, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();

      ImGui.TableNextColumn();
      if (CountingHouseUi.BeginMetricCard("##BhTxNet", 72f))
      {
        ImGui.TextDisabled("LOGGED INCOME & SPEND");
        ImGui.TextColored(ScroogeColors.ForDelta(txNet), Format.SignedGil(txNet));
        ImGui.TextDisabled($"+{MoneyText.Compact(totalEarned)} in · -{MoneyText.Compact(totalSpent)} out");
      }
      CountingHouseUi.EndMetricCard();
      CountingHouseUi.WrappedTooltipIfHovered(
        "Net total of every individual gil-in and gil-out event Scrooge recorded during this date range (retainer sales, vendors, roulettes, teleports, market buys, etc.).",
        360f);

      ImGui.TableNextColumn();
      if (CountingHouseUi.BeginMetricCard("##BhSnapDelta", 72f))
      {
        ImGui.TextDisabled("ACTUAL GIL CHANGE");
        if (tieOut.SnapshotDelta is long sd)
        {
          ImGui.TextColored(ScroogeColors.ForDelta(sd), Format.SignedGil(sd));
          ImGui.TextDisabled("Total balance end minus start");
        }
        else
        {
          ImGui.TextDisabled("-");
          ImGui.TextDisabled("Needs 2+ snapshots in range");
        }
      }
      CountingHouseUi.EndMetricCard();
      CountingHouseUi.WrappedTooltipIfHovered(
        "Your actual total gil balance (wallet + all retainers) at the end of this range minus what it was at the start.",
        360f);

      ImGui.TableNextColumn();
      if (CountingHouseUi.BeginMetricCard("##BhGap", 72f))
      {
        ImGui.TextDisabled("UNTRACKED DIFFERENCE");
        if (tieOut.HasSnapshotDelta)
        {
          ImGui.TextColored(Math.Abs(tieOut.Gap) < 10_000 ? ScroogeColors.Earned : ScroogeColors.Amber,
            Format.SignedGil(tieOut.Gap));
          ImGui.TextDisabled("Actual change minus logged");
        }
        else
        {
          ImGui.TextDisabled("-");
          ImGui.TextDisabled("Unavailable");
        }
      }
      CountingHouseUi.EndMetricCard();
      CountingHouseUi.WrappedTooltipIfHovered(
        "How much your actual gil balance moved beyond the transactions logged in this exact window. Small gaps usually mean retainer sales crossed the start/end boundary before visiting a bell, or gil moved while Scrooge was unloaded.",
        360f);

      ImGui.EndTable();
    }

    ImGui.TextDisabled("Differences usually reflect retainer bell-read timing at window boundaries; /scrooge sitrep holds exact wallet and sale audits.");
    ImGui.Spacing();

    var allSources = split.Earned.Concat(split.Spent).ToList();
    if (allSources.Count == 0)
    {
      ImGui.TextDisabled("No transaction sources in this range.");
      DrawDataRangeDisclaimer(since, _earliestTransaction.Get());
      return;
    }

    var tableHeight = Math.Max(140f, ImGui.GetContentRegionAvail().Y - 24f);
    if (ImGui.BeginTable("BookHealthSources", 4,
        ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Sortable | ImGuiTableFlags.ScrollY,
        new Vector2(-1, tableHeight)))
    {
      ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthStretch, 180);
      ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthFixed, 85);
      ImGui.TableSetupColumn("Total",
        ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending | ImGuiTableColumnFlags.WidthFixed, 125);
      ImGui.TableSetupColumn("Entries", ImGuiTableColumnFlags.WidthFixed, 75);
      ImGui.TableSetupScrollFreeze(0, 1);
      ImGui.TableHeadersRow();

      var (col, asc) = TableSort.Spec();
      allSources = col switch
      {
        0 => TableSort.Order(allSources, s => GilSources.Label(s.Source), asc),
        1 => TableSort.Order(allSources, s => s.Direction, asc),
        3 => TableSort.Order(allSources, s => s.Count, asc),
        _ => TableSort.Order(allSources, s => s.Total, asc),
      };

      foreach (var row in allSources)
      {
        var earned = row.Direction == "earned";
        ImGui.TableNextRow();
        ImGui.TableNextColumn(); ImGui.Text(GilSources.Label(row.Source));
        ImGui.TableNextColumn(); ImGui.TextColored(earned ? ScroogeColors.Earned : ScroogeColors.Spent, earned ? "Income" : "Expense");
        ImGui.TableNextColumn(); CountingHouseUi.RightAligned($"{(earned ? "+" : "-")}{row.Total:N0}", color: earned ? ScroogeColors.Earned : ScroogeColors.Spent);
        ImGui.TableNextColumn(); CountingHouseUi.RightAligned($"{row.Count:N0}");
      }

      ImGui.EndTable();
    }

    DrawDataRangeDisclaimer(since, _earliestTransaction.Get());
  }
}
