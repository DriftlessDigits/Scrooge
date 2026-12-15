using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>
/// The FLEET &amp; SHELF room - Retainer Fleet Health (bank, 30d sales, fresh/aging/stale
/// slot occupancy bars), clickable 5-bucket Shelf Age ribbon, and the pure read-only
/// On The Shelf listings table (with click-to-Board-Mirror).
/// </summary>
internal sealed partial class GilWindow
{
  private static readonly string[] ShelfAgeFallbackLabels = ["All Active", "Fresh <1d", "1-7 days", "7-14 days", "Stale 14d+"];
  private static readonly IReadOnlyDictionary<string, long> EmptyBanks = new Dictionary<string, long>();

  private readonly TabCache<(List<ListingRecord> Listings, List<ReceiptLine> Receipts, long LastFullScanAt)> _onMarket =
    new(() => (
      GilStorage.GetAllCurrentListings(),
      GilStorage.GetOpenReceipts(),
      GilStorage.GetLastFullScanTime()), TabCache.Tab, Plugin.Clock);

  private readonly TabCache<List<RetainerSummary>> _retainers30d =
    new(() => GilStorage.GetRetainerSummary(Durations.DaysAgo(Plugin.Clock.UnixSeconds(), 30)),
        TabCache.Tab, Plugin.Clock);

  private string? _fleetRetainerFilter;
  private ShelfAgeFilter _fleetAgeFilter = ShelfAgeFilter.All;

  private void DrawFleetTab()
  {
    var now = Plugin.Clock.UnixSeconds();
    var snap = _onMarket.Get();
    var allRows = OnMarketView.Build(snap.Listings, snap.Receipts, now);
    var banks = _cachedSnapshot?.RetainerGil ?? EmptyBanks;
    var sales30 = _retainers30d.Get();
    var bankGoal = Plugin.Configuration.GoalPerRetainer;

    var fleet = CountingHouse.BuildFleet(banks, sales30, allRows, bankGoal, now);

    if (allRows.Count == 0 && fleet.Count == 0)
    {
      ImGui.TextDisabled("No current retainer listings on record - visit a summoning bell during a Round to snapshot your listings.");
      return;
    }

    // ---- 1. Retainer Fleet Health ----
    if (fleet.Count > 0)
    {
      ImGui.TextColored(ScroogeColors.Header, "Retainer Fleet Health");
      ImGui.SameLine(0, 12);
      if (snap.LastFullScanAt > 0)
        ImGui.TextDisabled($"Bell scan {OnMarket.RelativeAt(snap.LastFullScanAt, now)} · click a retainer to filter listings");
      else
        ImGui.TextDisabled("Click a retainer row to filter listings");

      var fleetHeight = Math.Min(258f, Math.Max(78f, (fleet.Count + 1) * 23f + 8f));
      if (ImGui.BeginTable("FleetHealth", 5,
          ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY,
          new Vector2(-1, fleetHeight)))
      {
        ImGui.TableSetupColumn("Retainer", ImGuiTableColumnFlags.WidthStretch, 180);
        ImGui.TableSetupColumn("Bank", ImGuiTableColumnFlags.WidthFixed, 105);
        ImGui.TableSetupColumn("30d Sales", ImGuiTableColumnFlags.WidthFixed, 88);
        ImGui.TableSetupColumn("Listings (fresh / 7d+ / 14d+)", ImGuiTableColumnFlags.WidthStretch, 175);
        ImGui.TableSetupColumn("Ask Value", ImGuiTableColumnFlags.WidthFixed, 105);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();

        var goalTag = bankGoal > 0 ? $"[{MoneyText.Compact(bankGoal)}+]" : "";
        foreach (var r in fleet)
        {
          ImGui.TableNextRow();

          ImGui.TableNextColumn();
          var selected = string.Equals(_fleetRetainerFilter, r.Retainer, StringComparison.OrdinalIgnoreCase);
          if (ImGui.Selectable($"{r.Retainer}##fleet_{r.Retainer}", selected, ImGuiSelectableFlags.SpanAllColumns))
            _fleetRetainerFilter = selected ? null : r.Retainer;

          if (r.OverBankGoal && goalTag.Length > 0)
          {
            ImGui.SameLine(0, 8);
            ImGui.TextColored(ScroogeColors.Earned, goalTag);
          }
          if (r.NearFull)
          {
            ImGui.SameLine(0, 6);
            ImGui.TextColored(ScroogeColors.Amber, $"[{r.TotalSlots}/20]");
          }

          ImGui.TableNextColumn();
          CountingHouseUi.RightAligned(r.BankGil > 0 ? Format.Gil(r.BankGil) : "-",
            disabled: r.BankGil <= 0,
            color: r.OverBankGoal ? ScroogeColors.Earned : null);

          ImGui.TableNextColumn();
          CountingHouseUi.RightAligned(r.Sales30dGil > 0 ? MoneyText.Compact(r.Sales30dGil) : "-",
            disabled: r.Sales30dGil <= 0);
          if (r.Sales30dGil > 0 && ImGui.IsItemHovered())
            ImGui.SetTooltip($"{r.Sales30dGil:N0} gil across {r.Sales30dCount} sale{(r.Sales30dCount == 1 ? "" : "s")} (30d)");

          ImGui.TableNextColumn();
          var barW = Math.Max(42f, ImGui.GetContentRegionAvail().X - 46f);
          ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4f);
          ReadOnlySpan<(float Fraction, Vector4 Color)> slotSegments =
          [
            (r.FreshSlots / 20f, ScroogeColors.Earned),
            (r.Aging7To14Slots / 20f, ScroogeColors.Amber),
            (r.Stale14PlusSlots / 20f, ScroogeColors.Spent),
          ];
          CountingHouseUi.DrawStackedBar(slotSegments, barW, height: 8f, rounding: 3f);
          if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{r.FreshSlots} fresh (<7d) · {r.Aging7To14Slots} aging (7-14d) · {r.Stale14PlusSlots} stale (14d+) · {Math.Max(0, 20 - r.TotalSlots)} free");
          ImGui.SameLine(0, 6);
          ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 2f);
          CountingHouseUi.RightAligned($"{r.TotalSlots}/20",
            disabled: r.TotalSlots == 0,
            color: r.NearFull ? ScroogeColors.Amber : null);

          ImGui.TableNextColumn();
          CountingHouseUi.RightAligned(r.AskValue > 0 ? Format.Gil(r.AskValue) : "-", disabled: r.AskValue <= 0);
        }

        ImGui.EndTable();
      }

      ImGui.Spacing();
    }

    // ---- 2. 5-Card Clickable Shelf Age Ribbon ----
    var retainerScoped = string.IsNullOrEmpty(_fleetRetainerFilter)
      ? allRows
      : allRows.Where(r => string.Equals(r.Retainer, _fleetRetainerFilter, StringComparison.OrdinalIgnoreCase)).ToList();
    var ageBuckets = CountingHouse.SummarizeShelfAges(retainerScoped, now);

    if (ImGui.GetContentRegionAvail().X >= 560f
        && ImGui.BeginTable("##ShelfAgeRibbon", 5, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();
      for (int i = 0; i < ageBuckets.Count; i++)
      {
        ImGui.TableNextColumn();
        DrawShelfAgeCard(ageBuckets[i], i);
      }
      ImGui.EndTable();
    }
    else
    {
      var ageIdx = (int)_fleetAgeFilter;
      if (CountingHouseUi.DrawPillBar("ShelfAgeFallback", ShelfAgeFallbackLabels, ref ageIdx))
        _fleetAgeFilter = (ShelfAgeFilter)ageIdx;
    }

    ImGui.Spacing();

    // ---- 3. Pure On The Shelf Listings Table ----
    var filtered = CountingHouse.FilterShelf(allRows, _fleetRetainerFilter, _fleetAgeFilter, now);
    var (count, gilAtAsk) = OnMarketView.Summarize(filtered);

    ImGui.TextColored(ScroogeColors.Info,
      $"{count} listing{(count == 1 ? "" : "s")} · {Format.Gil(gilAtAsk)} at ask");

    if (!string.IsNullOrEmpty(_fleetRetainerFilter) || _fleetAgeFilter != ShelfAgeFilter.All)
    {
      ImGui.SameLine(0, 12);
      var scopeText = !string.IsNullOrEmpty(_fleetRetainerFilter)
        ? $"Retainer: {_fleetRetainerFilter}"
        : "All retainers";
      if (_fleetAgeFilter != ShelfAgeFilter.All)
        scopeText += $" · {ageBuckets[(int)_fleetAgeFilter].Label}";
      ImGui.TextColored(ScroogeColors.Amber, scopeText);
      ImGui.SameLine(0, 10);
      if (ImGui.SmallButton("Clear filters##ClearFleetFilter"))
      {
        _fleetRetainerFilter = null;
        _fleetAgeFilter = ShelfAgeFilter.All;
      }
    }

    ImGui.SameLine(0, 14);
    ImGui.TextDisabled("Click any row to open Board Mirror.");
    ImGui.Separator();

    if (filtered.Count == 0)
    {
      ImGui.TextDisabled(allRows.Count == 0
        ? "No current retainer listings on record."
        : "No listings match the current retainer / age filter.");
      return;
    }

    var tableHeight = Math.Max(140f, ImGui.GetContentRegionAvail().Y);
    if (!ImGui.BeginTable("OnMarketListings", 6,
        ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Sortable | ImGuiTableFlags.ScrollY,
        new Vector2(-1, tableHeight)))
      return;

    ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 220);
    ImGui.TableSetupColumn("Retainer", ImGuiTableColumnFlags.WidthFixed, 110);
    ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.PreferSortDescending, 48);
    ImGui.TableSetupColumn("Price",
      ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending, 96);
    ImGui.TableSetupColumn("Listed", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.PreferSortDescending, 82);
    ImGui.TableSetupColumn("Rank", ImGuiTableColumnFlags.WidthFixed, 175);
    ImGui.TableSetupScrollFreeze(0, 1);
    ImGui.TableHeadersRow();

    var sorted = SortOnMarketRows(filtered);
    foreach (var row in sorted)
    {
      ImGui.TableNextRow();

      ImGui.TableNextColumn();
      var itemLabel = Format.Hq(row.ItemName, row.IsHq);
      if (ImGui.Selectable($"{itemLabel}##om{row.ItemId}:{row.IsHq}:{row.Retainer}:{row.SlotIndex}",
          false, ImGuiSelectableFlags.SpanAllColumns))
      {
        Plugin.BoardMirror.Open(row.ItemId, row.IsHq, row.ItemName, row.Price > 0 ? row.Price : null);
      }

      ImGui.TableNextColumn();
      ImGui.Text(row.Retainer);

      ImGui.TableNextColumn();
      CountingHouseUi.RightAligned($"x{row.Quantity}", disabled: row.Quantity <= 1);

      ImGui.TableNextColumn();
      CountingHouseUi.RightAligned(row.Price > 0 ? Format.Gil(row.Price) : "-", disabled: row.Price <= 0);

      ImGui.TableNextColumn();
      var ageBucket = CountingHouse.ClassifyShelfAge(row.FirstSeen, now);
      var ageColor = ageBucket switch
      {
        ShelfAgeFilter.Stale14Plus => ScroogeColors.Spent,
        ShelfAgeFilter.Days7To14 => ScroogeColors.Amber,
        _ => (Vector4?)null,
      };
      CountingHouseUi.RightAligned(row.ListedLabel, color: ageColor);

      ImGui.TableNextColumn();
      var rankText = OnMarketView.RankText(row);
      if (row.QueuePosition is null)
        ImGui.TextDisabled(rankText);
      else if (row.QueuePosition > 0 && row.QueueTag is not null)
        ImGui.TextColored(ScroogeColors.Amber, rankText);
      else
        ImGui.Text(rankText);

      if (OnMarketView.RankTooltip(row) is { Length: > 0 } tip)
      {
        var rectMin = ImGui.GetItemRectMin();
        var rectMax = ImGui.GetItemRectMax();
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(rectMin, rectMax))
          ImGui.SetTooltip(tip);
      }
    }

    ImGui.EndTable();
  }

  private void DrawShelfAgeCard(ShelfAgeBucket bucket, int index)
  {
    var active = _fleetAgeFilter == bucket.Filter;
    if (CountingHouseUi.BeginMetricCard($"##ShelfAgeCard_{index}", 52f, active))
    {
      var titleColor = active ? ScroogeColors.Gold : bucket.Filter switch
      {
        ShelfAgeFilter.FreshUnder1d => ScroogeColors.Earned,
        ShelfAgeFilter.Days7To14 => ScroogeColors.Amber,
        ShelfAgeFilter.Stale14Plus => ScroogeColors.Spent,
        _ => ScroogeColors.Header,
      };
      ImGui.TextColored(titleColor, bucket.Label);
      ImGui.Text($"{MoneyText.Compact(bucket.AskGil)} · {bucket.SlotCount}");
    }
    CountingHouseUi.EndMetricCard();

    if (ImGui.IsItemClicked())
      _fleetAgeFilter = (active && bucket.Filter != ShelfAgeFilter.All) ? ShelfAgeFilter.All : bucket.Filter;
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip($"{bucket.Label}: {bucket.AskGil:N0} gil at ask across {bucket.SlotCount} listing{(bucket.SlotCount == 1 ? "" : "s")}. Repricing preserves listed date. Click to filter.");
  }

  private static List<OnMarketViewRow> SortOnMarketRows(List<OnMarketViewRow> rows)
  {
    var (col, asc) = TableSort.Spec();
    return col switch
    {
      0 => TableSort.Order(rows, r => r.ItemName, asc),
      1 => (asc
        ? rows.OrderBy(r => r.Retainer, StringComparer.OrdinalIgnoreCase)
        : rows.OrderByDescending(r => r.Retainer, StringComparer.OrdinalIgnoreCase))
        .ThenBy(r => r.ItemName, StringComparer.OrdinalIgnoreCase)
        .ToList(),
      2 => TableSort.Order(rows, r => r.Quantity, asc),
      3 => TableSort.Order(rows, r => r.Price, asc),
      // Listed shows age while FirstSeen is timestamp: descending puts newest first, ascending puts oldest slow movers first.
      4 => TableSort.Order(rows, r => r.FirstSeen, asc),
      5 => TableSort.NullsLast(rows, r => r.QueuePosition, r => r.ItemName, asc),
      _ => TableSort.Order(rows, r => r.Price, asc),
    };
  }
}
