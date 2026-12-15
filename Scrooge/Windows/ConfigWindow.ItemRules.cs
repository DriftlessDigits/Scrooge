using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>Settings Item Rules tab: searchable Always Vendor and Banned lists with cached sorting.</summary>
public sealed partial class ConfigWindow
{
  private sealed class RuleListCache
  {
    private readonly HashSet<uint> _snapshot = new();
    private string? _filter;
    private bool _valid;
    private List<(uint VariantId, string DisplayName)> _entries = [];

    internal List<(uint VariantId, string DisplayName)> Get(HashSet<uint> ids, string trimmedFilter)
    {
      if (_valid
          && string.Equals(_filter, trimmedFilter, StringComparison.Ordinal)
          && _snapshot.SetEquals(ids))
      {
        return _entries;
      }

      _snapshot.Clear();
      foreach (var id in ids)
        _snapshot.Add(id);

      _filter = trimmedFilter;
      _entries = BuildRuleEntries(ids, trimmedFilter);
      _valid = true;
      return _entries;
    }

    internal void Invalidate()
    {
      _valid = false;
      _snapshot.Clear();
      _entries = [];
    }
  }

  private string _itemRuleFilter = string.Empty;
  private readonly RuleListCache _vendorRulesCache = new();
  private readonly RuleListCache _bannedRulesCache = new();

  private void DrawItemRulesTab(Configuration cfg)
  {
    var vendorIds = cfg.AlwaysVendorItemIds;
    var bannedIds = cfg.BannedItemIds;
    var trimmedFilter = _itemRuleFilter.Trim();

    var vendorEntries = _vendorRulesCache.Get(vendorIds, trimmedFilter);
    var bannedEntries = _bannedRulesCache.Get(bannedIds, trimmedFilter);

    if (CountingHouseUi.BeginAutoCard("##CardRulesToolbar", 74f))
    {
      var filterW = Math.Clamp(ImGui.GetContentRegionAvail().X - 290f, 150f, 260f);
      ImGui.SetNextItemWidth(filterW);
      ImGui.InputTextWithHint("##ItemRulesFilter", "Filter rules by item name...", ref _itemRuleFilter, 128);
      if (!string.IsNullOrEmpty(_itemRuleFilter))
      {
        ImGui.SameLine();
        if (ImGui.SmallButton("Clear##ClearRulesFilter"))
          _itemRuleFilter = string.Empty;
      }

      ImGui.SameLine(0, 14);
      ImGui.TextDisabled($"Showing {vendorEntries.Count}/{vendorIds.Count} vendor · {bannedEntries.Count}/{bannedIds.Count} banned");

      ImGui.TextColored(ScroogeColors.Muted, "Tip: Right-click items in your bags (or on a retainer's sell list) to add or remove rules.");
    }
    CountingHouseUi.EndAutoCard();

    ImGui.Spacing();

    const string vendorRulesHint =
      "Rounds sell these items straight to a vendor without checking market prices. Right-click an item in your bag to add or remove it.";
    const string bannedRulesHint =
      "Scrooge never lists, desynths, turns in, or reprices banned items. Right-click an item in your bags or on a retainer's sell list to ban or unban it.";

    var avail = ImGui.GetContentRegionAvail();
    var listHeight = Math.Max(260f, avail.Y - (Plugin.PluginInterface.IsDev ? 26f : 6f));
    var wide = IsWideLayout();

    if (wide && ImGui.BeginTable("##ItemRulesSplit", 2, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();
      ImGui.TableNextColumn();
      DrawRuleListCard(
        cardId: "##CardVendorRules",
        tableId: "##VendorRuleRows",
        title: "Always Vendor",
        titleColor: ScroogeColors.Amber,
        subtitle: "Straight to the vendor, never the market board.",
        hint: vendorRulesHint,
        actionLabel: "Remove",
        emptyText: "No items set to always vendor.",
        entries: vendorEntries,
        totalCount: vendorIds.Count,
        backingSet: vendorIds,
        cache: _vendorRulesCache,
        cardHeight: listHeight);

      ImGui.TableNextColumn();
      DrawRuleListCard(
        cardId: "##CardBannedRules",
        tableId: "##BannedRuleRows",
        title: "Banned",
        titleColor: ScroogeColors.Spent,
        subtitle: "Scrooge leaves these alone.",
        hint: bannedRulesHint,
        actionLabel: "Unban",
        emptyText: "No items are banned.",
        entries: bannedEntries,
        totalCount: bannedIds.Count,
        backingSet: bannedIds,
        cache: _bannedRulesCache,
        cardHeight: listHeight);

      ImGui.EndTable();
      return;
    }

    var halfH = Math.Max(180f, listHeight * 0.5f - 4f);
    DrawRuleListCard("##CardVendorRules", "##VendorRuleRows", "Always Vendor", ScroogeColors.Amber,
      "Straight to the vendor, never the market board.",
      vendorRulesHint,
      "Remove", "No items set to always vendor.", vendorEntries, vendorIds.Count, vendorIds, _vendorRulesCache, halfH);
    ImGui.Spacing();
    DrawRuleListCard("##CardBannedRules", "##BannedRuleRows", "Banned", ScroogeColors.Spent,
      "Scrooge leaves these alone.",
      bannedRulesHint,
      "Unban", "No items are banned.", bannedEntries, bannedIds.Count, bannedIds, _bannedRulesCache, halfH);
  }

  private void DrawRuleListCard(
    string cardId,
    string tableId,
    string title,
    Vector4 titleColor,
    string subtitle,
    string hint,
    string actionLabel,
    string emptyText,
    List<(uint VariantId, string DisplayName)> entries,
    int totalCount,
    HashSet<uint> backingSet,
    RuleListCache cache,
    float cardHeight)
  {
    var badge = string.IsNullOrWhiteSpace(_itemRuleFilter) || entries.Count == totalCount
      ? $"{totalCount} item{(totalCount == 1 ? "" : "s")}"
      : $"{entries.Count} / {totalCount}";

    if (CountingHouseUi.BeginScrollCard(cardId, cardHeight))
    {
      CountingHouseUi.DrawCardHeader(title, badge, titleColor, titleColor);
      ImGui.TextDisabled(subtitle);
      ConfigWidgets.Hint(hint);
      ImGui.Spacing();

      if (totalCount == 0)
      {
        ImGui.TextDisabled(emptyText);
      }
      else if (entries.Count == 0)
      {
        ImGui.TextDisabled("No matching items.");
      }
      else
      {
        var tableH = Math.Max(100f, ImGui.GetContentRegionAvail().Y);
        if (ImGui.BeginTable(tableId, 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY, new Vector2(-1, tableH)))
        {
          ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
          ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, 68f);

          uint? toRemove = null;
          foreach (var (variantId, displayName) in entries)
          {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(displayName);

            ImGui.TableNextColumn();
            if (ImGui.SmallButton($"{actionLabel}##{variantId}"))
              toRemove = variantId;
          }

          ImGui.EndTable();

          if (toRemove.HasValue)
          {
            backingSet.Remove(toRemove.Value);
            Plugin.Configuration.Save();
            cache.Invalidate();
          }
        }
      }
    }
    CountingHouseUi.EndScrollCard();
  }

  private static List<(uint VariantId, string DisplayName)> BuildRuleEntries(
    HashSet<uint> ids,
    string trimmedFilter)
  {
    var hasFilter = trimmedFilter.Length > 0;
    var rows = new List<(uint VariantId, string SortKey, bool IsHq, string DisplayName)>(ids.Count);
    foreach (var id in ids)
    {
      var (itemId, isHq) = ItemVariant.Decode(id);
      var name = ItemCatalog.GetItemName(itemId);
      var display = Format.Hq(name, isHq);
      if (!hasFilter || display.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase))
        rows.Add((id, name, isHq, display));
    }

    // HashSet iteration order varies across reloads; sort by item name so lists read consistently.
    rows.Sort(static (a, b) =>
    {
      var cmp = StringComparer.OrdinalIgnoreCase.Compare(a.SortKey, b.SortKey);
      if (cmp != 0) return cmp;
      cmp = a.IsHq.CompareTo(b.IsHq);
      return cmp != 0 ? cmp : a.VariantId.CompareTo(b.VariantId);
    });

    var result = new List<(uint VariantId, string DisplayName)>(rows.Count);
    foreach (var row in rows)
      result.Add((row.VariantId, row.DisplayName));
    return result;
  }
}
