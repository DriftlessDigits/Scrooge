using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>The DESYNTH tab - the profitability readout and the raw yield ledger.</summary>
internal sealed partial class GilWindow
{
  private static readonly string[] DesynthTimeLabels = ["30 days", "90 days", "All time"];

  private readonly TabCache<DesynthView> _desynth;
  // Desynth tab state
  private int _desynthTimeFilter = 1; // 0=30d, 1=90d, 2=All
  private int _prevDesynthTimeFilter = -1;
  private int _desynthPage;
  private int _desynthSourcePage;
  // Last frame's Recent Yields open state - the source table's height depends on
  // whether the section below it will want room, and ImGui only answers that
  // after the header draws. One frame of lag, invisible in practice.
  private bool _desynthYieldsOpen;
  private const int DesynthPageSize = 25;

  /// <summary>One page of the desynth ledger plus the prices it is valued at.</summary>
  private readonly record struct DesynthView(
    List<DesynthSourceSummary> Summary,
    List<DesynthYieldRow> Yields,
    long YieldCount,
    Dictionary<(uint ItemId, bool IsHq), (int Price, long Timestamp, int? SoldAfterDays)> SalePrices);

  /// <summary>
  /// Renders the Desynth Almanac tab: per-source yield-per-attempt vs last sale comparison
  /// (plus GC seal value) above the expandable recent-yields ledger.
  /// </summary>
  private void DrawDesynthTab()
  {
    if (Plugin.DesynthYieldStore is not DesynthYieldStore store)
    {
      ImGui.TextDisabled("Yield storage unavailable this session.");
      return;
    }

    ImGui.SetNextItemWidth(100);
    ImGui.Combo("##DesynthTime", ref _desynthTimeFilter, DesynthTimeLabels, DesynthTimeLabels.Length);

    var now = Plugin.Clock.UnixSeconds();
    if (_desynthTimeFilter != _prevDesynthTimeFilter)
    {
      _desynthPage = 0;
      _desynthSourcePage = 0;
      _prevDesynthTimeFilter = _desynthTimeFilter;
      _desynth.Invalidate();
    }

    var view = _desynth.Get();

    if (view.Summary.Count == 0)
    {
      ImGui.TextDisabled("No desynth yields recorded yet — run a desynth to start the ledger.");
      return;
    }

    // --- By source item: the advisor view ---
    if (ImGui.CollapsingHeader("By Source Item", ImGuiTreeNodeFlags.DefaultOpen))
    {
      // Highlight last sale green only when a measured yield exists to beat.
      ImGui.TextDisabled("Green = last sale beats the measured yield. No yield measured, no verdict.");
      // Table owns the vertical scrollbar: split height when Recent Yields is expanded, otherwise use available space.
      var avail = ImGui.GetContentRegionAvail().Y;
      var sourceHeight = _desynthYieldsOpen
        ? Math.Max(140f, avail * 0.45f)
        : Math.Max(140f, avail - 110f);
      if (ImGui.BeginTable("DesynthSources", 5,
          ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Sortable | ImGuiTableFlags.ScrollY,
          new Vector2(-1, sourceHeight)))
      {
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 200);
        ImGui.TableSetupColumn("Desynths", ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending | ImGuiTableColumnFlags.WidthStretch, 60);
        // "Yield / attempt" ranks own sale, DC community, and vendor floor; "Item last sale" reads only own sales.
        ImGui.TableSetupColumn("Yield / attempt (best witness)", ImGuiTableColumnFlags.WidthStretch, 100);
        ImGui.TableSetupColumn("Item last sale (yours)", ImGuiTableColumnFlags.WidthStretch, 100);
        ImGui.TableSetupColumn("GC Seals", ImGuiTableColumnFlags.WidthStretch, 70);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();

        var (col, asc) = TableSort.Spec();
        var summary = col switch
        {
          1 => TableSort.Order(view.Summary, s => s.Attempts, asc),
          2 => TableSort.Order(view.Summary, s => s.Attempts > 0 ? s.YieldValue / s.Attempts : 0, asc),
          _ => TableSort.Order(view.Summary, s => GilTracker.GetItemName(s.SourceItemId), asc),
        };

        // The summary is the whole aggregate in memory, so the page is a slice - no
        // cache to drop when it turns.
        var sourcePages = Math.Max(1, (summary.Count + DesynthPageSize - 1) / DesynthPageSize);
        if (_desynthSourcePage >= sourcePages) _desynthSourcePage = sourcePages - 1;

        foreach (var row in summary.Skip(_desynthSourcePage * DesynthPageSize).Take(DesynthPageSize))
        {
          var yieldPerAttempt = row.Attempts > 0 ? row.YieldValue / row.Attempts : 0;
          var sourceSale = view.SalePrices.TryGetValue((row.SourceItemId, row.SourceIsHq), out var sale) ? sale.Price : (int?)null;

          ImGui.TableNextRow();
          ImGui.TableNextColumn();
          ImGui.Text(Format.Hq(GilTracker.GetItemName(row.SourceItemId), row.SourceIsHq));
          ImGui.TableNextColumn(); ImGui.Text($"{row.Attempts}");
          ImGui.TableNextColumn();
          // Provenance marker reflects the dominant witness tier; hover details every tier's contribution.
          ImGui.Text(yieldPerAttempt > 0
            ? DesynthWitness.Mark(yieldPerAttempt, row.OwnValue, row.CommunityValue, row.VendorValue)
            : "?");
          if (yieldPerAttempt > 0 && ImGui.IsItemHovered())
            ImGui.SetTooltip(DesynthWitness.Hover(row.OwnValue, row.CommunityValue, row.VendorValue));
          ImGui.TableNextColumn();
          if (sourceSale is int salePrice)
          {
            // Highlight when own sale beats a measured desynth yield (zero yield means unmeasured).
            if (yieldPerAttempt > 0 && salePrice > yieldPerAttempt)
            {
              ImGui.TextColored(ScroogeColors.Earned, $"{salePrice:N0}");
              if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Your last sale beats the desynth yield - consider listing instead.");
            }
            else
            {
              ImGui.Text($"{salePrice:N0}");
              if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Your own last sale of one.");
            }
          }
          else
            ImGui.TextDisabled("—");
          ImGui.TableNextColumn();
          // Label each missing-seal reason explicitly rather than collapsing null seal values to a dash.
          var (seals, sealState) = GcSeals.Explain(row.SourceItemId);
          if (seals is int s)
            ImGui.Text($"{s:N0}");
          else
            ImGui.TextDisabled(sealState switch
            {
              GcSealState.NotGear => "not gear",
              GcSealState.TooNew => "too new",
              GcSealState.NoSeals => "no seals",
              _ => "unreadable",
            });
        }

        ImGui.EndTable();
      }
      Pager("DesynthSrc", ref _desynthSourcePage, view.Summary.Count, DesynthPageSize);
      // Explain the unknown-yield '?' marker once in the footer.
      ImGui.TextDisabled("Unknown yields show ? and never color a row.");
    }

    ImGui.Spacing();

    // --- Recent yields: the raw ledger ---
    _desynthYieldsOpen = ImGui.CollapsingHeader("Recent Yields");
    if (_desynthYieldsOpen)
    {
      var yieldsHeight = Math.Max(120f, ImGui.GetContentRegionAvail().Y - 34f);
      if (ImGui.BeginTable("DesynthYields", 4,
          ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY,
          new Vector2(-1, yieldsHeight)))
      {
        ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthStretch, 90);
        ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthStretch, 180);
        ImGui.TableSetupColumn("Yield", ImGuiTableColumnFlags.WidthStretch, 180);
        // Priced strictly from local last_sale_prices without DC or vendor fallbacks.
        ImGui.TableSetupColumn("Est. value (your sales)", ImGuiTableColumnFlags.WidthStretch, 90);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();

        foreach (var y in view.Yields)
        {
          var value = view.SalePrices.TryGetValue((y.YieldItemId, y.YieldIsHq), out var p) ? (long)p.Price * y.YieldQty : 0;
          ImGui.TableNextRow();
          ImGui.TableNextColumn(); ImGui.Text(OnMarket.RelativeAt(y.CapturedAt.ToUnixTimeSeconds(), now));
          ImGui.TableNextColumn(); ImGui.Text(Format.Hq(GilTracker.GetItemName(y.SourceItemId), y.SourceIsHq));
          ImGui.TableNextColumn(); ImGui.Text($"{(y.YieldQty > 1 ? $"{y.YieldQty}x " : "")}{Format.Hq(GilTracker.GetItemName(y.YieldItemId), y.YieldIsHq)}");
          ImGui.TableNextColumn();
          // BARE, not "~". In this column's grammar a tilde marks a DC community
          // price; this number is priced off your own sale of the mat, so wearing
          // one would claim a weaker witness than the cell actually has.
          if (value > 0)
          {
            ImGui.Text($"{value:N0}");
            if (ImGui.IsItemHovered())
              ImGui.SetTooltip("Priced off your own last sale of this material.");
          }
          else
          {
            ImGui.TextDisabled("—");
            if (ImGui.IsItemHovered())
              ImGui.SetTooltip("You haven't sold this material yet.");
          }
        }

        ImGui.EndTable();
      }

      if (Pager("Desynth", ref _desynthPage, view.YieldCount, DesynthPageSize))
        _desynth.Invalidate();
    }
  }
}
