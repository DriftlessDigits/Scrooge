using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Scrooge.Board;
using Scrooge.Rounds;

namespace Scrooge.Windows;

/// <summary>
/// Single-screen Counting House Review workspace without blocking gates or pagination.
/// Left pane groups Needs Eye (close calls and flagged standing listings) and auto-routed
/// exit groups with live counts and clickable score cells (<c>List</c> | <c>Desynth</c> |
/// <c>GC</c> | <c>Vendor</c>); right pane renders the selected row's facts, read-only past
/// ruling context, standing verbs, and inline Market Snapshot.
/// </summary>
internal sealed partial class AccountantWindow
{
  private string? _selectedKey;
  private List<string> _lastVisibleKeys = [];
  private List<string> _lastVisibleEyeKeys = [];
  private string _reviewFilter = "";
  private (string Key, int EvidenceStamp, long? CurrentAsk) _mirrorCacheKey;
  private BoardMirror.MirrorModel? _selectedMirror;

  private sealed record LiveReviewTarget(
    RoutedItem? Routed,
    InboxRow? Standing,
    RoutingExit PrePickExit,
    ExitDoors Doors);

  private readonly Dictionary<string, LiveReviewTarget> _liveByKey = new(StringComparer.Ordinal);
  private Dictionary<string, ReviewRow> _reviewByKey = new(StringComparer.Ordinal);
  private ReviewBoard? _reviewBoard;

  private ReviewBoard BuildReviewBoard(List<InboxRow> standingRows)
  {
    _liveByKey.Clear();
    var mode = _conductor.Plan.Mode;
    var bagInputs = new List<ReviewBagInput>(mode == RoundMode.RepriceListings ? 0 : _cache.Items.Count);
    var nowUnix = Plugin.Clock.UnixSeconds();

    if (mode != RoundMode.RepriceListings)
    {
      foreach (var item in _cache.Items)
      {
        if (item.Verdict.IsExcluded || item.Verdict.Exit is RoutingExit.Ban or RoutingExit.Hold)
          continue;

        var key = BoardKeys.Bag(item);
        var prePick = ReviewModel.PrePickBagExit(item.Verdict, item.Doors);
        var market = item.Doors.List
          ? _cache.ReviewMarketSummary(item.ItemId, item.IsHq, currentAsk: null)
          : default;
        var (meltAttempts, meltAvg) = _cache.MeltRollupSummary(item.ItemId, item.IsHq);
        var lastSale = _cache.LastSaleFor(item.ItemId, item.IsHq);
        int? saleAge = lastSale is { Timestamp: > 0 } ls ? Durations.WholeDays(nowUnix - ls.Timestamp) : null;

        bagInputs.Add(new ReviewBagInput
        {
          Key = key,
          ItemId = item.ItemId,
          Name = item.Name,
          IsHq = item.IsHq,
          Ilvl = item.Ilvl,
          Quantity = item.Quantity,
          Verdict = item.Verdict,
          Doors = item.Doors,
          CurrentExit = item.Pile,
          PlayerOverrode = item.PlayerOverrode && item.Pile != prePick,
          PastRuling = item.PastRuling,
          LastSalePrice = lastSale?.Price ?? item.LastSalePrice,
          LastSaleAgeDays = saleAge,
          CheapestCompetitiveAsk = market.CheapestCompetitiveAsk,
          CompetitiveAskCount = market.CompetitiveAskCount,
          GoingRate = market.GoingRate,
          SaleCount = market.SaleCount,
          CommunityMedian = item.CommunityMedian,
          CommunitySampleCount = item.CommunitySampleCount,
          MarketVelocity = item.MarketVelocity,
          MeltAttempts = meltAttempts,
          MeltAverage = meltAvg,
          SealValue = item.SealValue,
          SkillupColor = item.SkillupColor,
        });
        _liveByKey.TryAdd(key, new LiveReviewTarget(item, null, prePick, item.Doors));
      }
    }

    var standingInputs = new List<ReviewStandingInput>(standingRows.Count);
    foreach (var s in standingRows)
    {
      var item = s.Item;
      var key = BoardKeys.Listed(item);
      var rawScores = _cache.ListedRowScores(item.ItemId, item.IsHq, item.RetainerName);
      var meltGrade = _cache.ListedMeltGrade(item.ItemId, item.IsHq);
      var doors = _cache.ListedDoors(item.ItemId, item.IsHq);
      var facts = _cache.ListedFactsFor(item.ItemId, item.IsHq);
      var relist = _cache.RelistPreview(item.ItemId, item.IsHq, item.RetainerName);
      var market = _cache.ReviewMarketSummary(item.ItemId, item.IsHq, item.CurrentListingPrice);
      var lastSale = _cache.LastSaleFor(item.ItemId, item.IsHq);
      int? saleAge = lastSale is { Timestamp: > 0 } ls ? Durations.WholeDays(nowUnix - ls.Timestamp) : null;
      var stagedAction = _actions.TryGetValue(item, out var staged) ? staged.Action : StandingAction.None;
      var keepListedStaged = _stagedKeepListed.Contains(LaneOf(item));
      var reAskNote = _reAsked.TryGetValue((item.ItemId, item.IsHq, item.RetainerName), out var note) ? note : "";

      long? floorPrice = null;
      string floorBinding = "";
      if (item.Result == PricingResult.BelowFloor)
      {
        var fl = PriceFloor.Effective(Plugin.Configuration.PriceFloorMode, item.VendorPrice, Plugin.Configuration.MinimumListingPrice);
        floorPrice = fl.Floor;
        floorBinding = fl.Binding switch
        {
          FloorBinding.PlayerMinimum => $"your {fl.Floor:N0} gil minimum",
          FloorBinding.DomanEnclave => $"Enclave {fl.Floor:N0} gil (2x vendor)",
          FloorBinding.Vendor => $"vendor {fl.Floor:N0} gil",
          _ => "price floor",
        };
      }

      standingInputs.Add(new ReviewStandingInput
      {
        Key = key,
        ItemId = item.ItemId,
        Name = item.ItemName,
        IsHq = item.IsHq,
        RetainerName = item.RetainerName,
        Quantity = Math.Max(1, item.Quantity),
        PricingResult = item.Result,
        CurrentAsk = item.CurrentListingPrice,
        RelistPreview = relist,
        FlagReason = s.Flag?.Reason ?? "",
        FlaggedPrice = s.Flag?.FlaggedPrice,
        RejectedPrice = item.RejectedPrice,
        VendorPrice = item.VendorPrice,
        FloorPrice = floorPrice,
        FloorBindingLabel = floorBinding,
        Scores = new RoutingScores(rawScores[0], rawScores[2], rawScores[1], rawScores[3], meltGrade),
        Doors = doors,
        StagedAction = stagedAction,
        KeepListedStaged = keepListedStaged,
        ReAskNote = reAskNote,
        LastSalePrice = lastSale?.Price ?? 0,
        LastSaleAgeDays = saleAge,
        CheapestCompetitiveAsk = market.CheapestCompetitiveAsk,
        CompetitiveAskCount = market.CompetitiveAskCount,
        GoingRate = market.GoingRate,
        SaleCount = market.SaleCount,
        SkillupColor = facts?.SkillupColor,
      });
      _liveByKey.TryAdd(key, new LiveReviewTarget(null, s, RoutingExit.List, doors));
    }

    int? freeSellSlots = mode != RoundMode.RepriceListings && FleetCapacity.ObservedAtUnix > 0
      ? FleetCapacity.FreeSlots
      : null;
    var board = ReviewModel.Build(
      bagInputs,
      standingInputs,
      freeSellSlots,
      Plugin.Configuration.RoutingReviewBandPct,
      Plugin.Clock.UtcNow.ToLocalTime().Offset,
      mode);

    _reviewBoard = board;
    _reviewByKey.Clear();
    foreach (var row in board.AllRows)
      _reviewByKey.TryAdd(row.Key, row);
    return board;
  }

  private void DrawReview(List<InboxRow> standingRows)
  {
    var board = BuildReviewBoard(standingRows);

    if (board.SellSlotWarning is { } slotWarning)
    {
      if (CountingHouseUi.BeginInsetBox("##reviewSellSlotWarn", height: 0f, estimatedHeight: 28f, borderOverride: ScroogeColors.Amber))
      {
        ImGui.TextColored(ScroogeColors.Amber, slotWarning);
        if (ImGui.IsItemHovered())
          ImGui.SetTooltip("Queued listings exceed free retainer sell slots. Click Desynth, GC, or Vendor on rows below to clear space, or continue anyway.");
      }
      CountingHouseUi.EndInsetBox();
      ImGui.Spacing();
    }

    // Toolbar: search filter (hidden for short Reprice Reviews) + concise summary count.
    if (ReviewModel.ShowSearchFilter(_conductor.Plan.Mode, board.AllRows.Count))
    {
      var toolbarW = ImGui.GetContentRegionAvail().X;
      ImGui.SetNextItemWidth(Math.Clamp(toolbarW * 0.34f, 160f, 280f));
      ImGui.InputTextWithHint("##reviewFilter", "Filter items...", ref _reviewFilter, 64);
      ImGui.SameLine();
    }
    else
    {
      _reviewFilter = "";
    }
    ImGui.TextDisabled($"{board.NeedsEyeRows.Count} needs eye | {board.AllRows.Count} total");

    var filter = _reviewFilter.Trim();
    static bool MatchesFilter(ReviewRow r, string q)
      => q.Length == 0
        || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
        || r.Qualifier.Contains(q, StringComparison.OrdinalIgnoreCase);

    var visibleEye = board.NeedsEyeRows.Where(r => MatchesFilter(r, filter)).ToList();
    var visibleGroups = board.ExitSections
      .Select(s => (Section: s, Rows: board.RowsInSection(s).Where(r => MatchesFilter(r, filter)).ToList()))
      .Where(g => g.Rows.Count > 0)
      .ToList();

    var currentVisibleKeys = new List<string>(visibleEye.Count + visibleGroups.Sum(g => g.Rows.Count));
    foreach (var r in visibleEye) currentVisibleKeys.Add(r.Key);
    foreach (var g in visibleGroups)
      foreach (var r in g.Rows)
        currentVisibleKeys.Add(r.Key);

    _selectedKey = ReviewModel.ResolveSelection(_selectedKey, _lastVisibleKeys, currentVisibleKeys);
    if (_selectedKey is null && board.AllRows.Count > 0)
      _selectedKey = board.AllRows[0].Key;

    ReviewRow? selectedRow = _selectedKey is { } sk && _reviewByKey.TryGetValue(sk, out var cur) ? cur : null;

    _lastVisibleKeys = currentVisibleKeys;
    _lastVisibleEyeKeys = visibleEye.Select(r => r.Key).ToList();

    ImGui.Spacing();
    var avail = ImGui.GetContentRegionAvail();
    var paneHeight = Math.Max(180f, avail.Y);
    var leftWidth = avail.X >= 640f
      ? Math.Clamp(avail.X * 0.54f, 320f, avail.X - 340f)
      : avail.X * 0.54f;

    if (CountingHouseUi.BeginScrollCard("##reviewTablePane", paneHeight, width: leftWidth))
      DrawReviewTable(visibleEye, visibleGroups, board);
    CountingHouseUi.EndScrollCard();

    ImGui.SameLine();

    if (CountingHouseUi.BeginScrollCard("##reviewDetailPane", paneHeight,
        selectedRow?.HighlightAmber == true ? ScroogeColors.Amber : null))
    {
      DrawReviewDetail(selectedRow);
    }
    CountingHouseUi.EndScrollCard();
  }

  private void DrawReviewTable(
    List<ReviewRow> visibleEye,
    List<(ReviewSection Section, List<ReviewRow> Rows)> visibleGroups,
    ReviewBoard board)
  {
    if (visibleEye.Count == 0 && visibleGroups.Count == 0)
    {
      ImGui.TextDisabled("No items match your filter.");
      return;
    }

    if (!ImGui.BeginTable("##reviewTable", 5,
        ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
      return;

    ImGui.TableSetupScrollFreeze(0, 1);
    ImGui.TableSetupColumn("Item",    ImGuiTableColumnFlags.WidthStretch);
    ImGui.TableSetupColumn("List",    ImGuiTableColumnFlags.WidthFixed, 68f);
    ImGui.TableSetupColumn("Desynth", ImGuiTableColumnFlags.WidthFixed, 72f);
    ImGui.TableSetupColumn("GC",      ImGuiTableColumnFlags.WidthFixed, 64f);
    ImGui.TableSetupColumn("Vendor",  ImGuiTableColumnFlags.WidthFixed, 56f);
    ImGui.TableHeadersRow();

    if (visibleEye.Count > 0)
    {
      CountingHouseUi.DrawTableSectionDivider(
        ReviewModel.GroupHeader(ReviewSection.NeedsEye, board.NeedsEyeRows.Count),
        5,
        ScroogeColors.Amber);
      foreach (var row in visibleEye)
        DrawReviewRow(row);
    }

    foreach (var (section, rows) in visibleGroups)
    {
      var liveSectionCount = board.RowsInSection(section).Count;
      CountingHouseUi.DrawTableSectionDivider(
        ReviewModel.GroupHeader(section, liveSectionCount),
        5,
        ScroogeColors.Header);
      foreach (var row in rows)
        DrawReviewRow(row);
    }

    ImGui.EndTable();
  }

  private void AdvanceNeedsEyeSelection(string decidedKey)
  {
    if (ReviewModel.NextEyeSelection(_lastVisibleEyeKeys, decidedKey) is { } nextKey)
      _selectedKey = nextKey;
  }

  private void DrawReviewRow(ReviewRow row)
  {
    ImGui.TableNextRow();
    var isSelected = string.Equals(_selectedKey, row.Key, StringComparison.Ordinal);

    ImGui.TableNextColumn();
    var displayName = row.Quantity > 1
      ? $"{row.Name} x{row.Quantity}"
      : row.Name;
    var hasSecondLine = row.Qualifier.Length > 0 || row.StatusBadge.Length > 0;
    var lineH = ImGui.GetTextLineHeight();
    var itemSpacingY = ImGui.GetStyle().ItemSpacing.Y;
    var frameH = ImGui.GetFrameHeight();
    var rowHeight = hasSecondLine
      ? Math.Max(frameH, lineH * 2f + itemSpacingY)
      : Math.Max(frameH, lineH);

    var rowStart = ImGui.GetCursorPos();

    ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
    ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Vector4.Zero);
    ImGui.PushStyleColor(ImGuiCol.HeaderActive, Vector4.Zero);
    if (ImGui.Selectable($"##rowSel_{row.Key}", false,
        ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap,
        new Vector2(0f, rowHeight)))
    {
      _selectedKey = row.Key;
    }
    ImGui.PopStyleColor(3);

    var itemMin = ImGui.GetItemRectMin();
    var itemMax = ImGui.GetItemRectMax();
    var rowHovered = ImGui.IsItemHovered()
      || (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(itemMin, itemMax));

    if (isSelected)
    {
      ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ScroogeColors.RowSelectedTint));
      var cellPadY = ImGui.GetStyle().CellPadding.Y;
      var stripeColor = row.HighlightAmber ? ScroogeColors.Amber : ScroogeColors.CardActiveBorder;
      ImGui.GetWindowDrawList().AddRectFilled(
        new Vector2(itemMin.X, itemMin.Y - cellPadY),
        new Vector2(itemMin.X + 3f, itemMax.Y + cellPadY),
        ImGui.ColorConvertFloat4ToU32(stripeColor));
    }
    else if (rowHovered)
    {
      ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ScroogeColors.RowHoverTint));
    }

    ImGui.SetCursorPos(rowStart);
    if (!hasSecondLine)
    {
      var textOffsetY = Math.Max(0f, (rowHeight - lineH) * 0.5f);
      if (textOffsetY > 0.5f)
        ImGui.SetCursorPosY(rowStart.Y + textOffsetY);
    }
    ImGui.TextUnformatted(displayName);
    CountingHouseUi.DrawHqTag(row.IsHq);

    if (hasSecondLine)
    {
      if (row.Qualifier.Length > 0)
      {
        ImGui.TextDisabled(row.Qualifier);
        if (row.StatusBadge.Length > 0)
        {
          ImGui.SameLine();
          ImGui.TextDisabled("-");
          ImGui.SameLine();
        }
      }
      if (row.StatusBadge.Length > 0)
        ImGui.TextColored(ScroogeColors.Amber, row.StatusBadge);
    }

    for (var i = 0; i < row.Cells.Length; i++)
    {
      ImGui.TableNextColumn();
      DrawReviewScoreCell(row, row.Cells[i]);
    }
  }

  private void DrawReviewScoreCell(ReviewRow row, ReviewScoreCell cell)
  {
    var width = ImGui.GetContentRegionAvail().X;
    var cellId = $"##rc_{row.Key}_{cell.Exit}";

    if (!cell.DoorOpen)
    {
      ImGui.BeginDisabled(true);
      ImGui.Button($"{cell.Text}{cellId}", new Vector2(width, 0));
      ImGui.EndDisabled();
      if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        ImGui.SetTooltip(cell.Tooltip);
      return;
    }

    Vector4? textTint = cell.SkillupColor switch
    {
      DesynthSkillupColor.Red => ScroogeColors.TagRed,
      DesynthSkillupColor.Yellow => ScroogeColors.TagYellow,
      _ when cell.IsStandingAsk => ScroogeColors.Info,
      _ when cell.IsOverrideAmber => ScroogeColors.Amber,
      _ when cell.IsActive => ScroogeColors.TextPrimary,
      _ => null,
    };

    var bgTint = cell.IsOverrideAmber
      ? ScroogeColors.AmberOverlay
      : cell.IsActive
        ? ScroogeColors.PillActiveBg
        : ScroogeColors.PillInactiveBg;

    ImGui.PushStyleColor(ImGuiCol.Button, bgTint);
    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ScroogeColors.CardActiveBorder);
    if (textTint is Vector4 tt)
      ImGui.PushStyleColor(ImGuiCol.Text, tt);
    if (cell.IsActive || cell.IsOverrideAmber)
    {
      ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
      ImGui.PushStyleColor(ImGuiCol.Border,
        cell.IsOverrideAmber ? ScroogeColors.Amber : ScroogeColors.CardActiveBorder);
    }

    if (ImGui.Button($"{cell.Text}{cellId}", new Vector2(width, 0)))
    {
      _selectedKey = row.Key;
      _choices.Make(new PlayerChoice.RuleRow(row.Key, cell.Exit));
      AdvanceNeedsEyeSelection(row.Key);
    }

    if (cell.IsActive || cell.IsOverrideAmber)
    {
      ImGui.PopStyleColor();
      ImGui.PopStyleVar();
    }
    if (textTint.HasValue)
      ImGui.PopStyleColor();
    ImGui.PopStyleColor(2);

    if (ImGui.IsItemHovered())
      ImGui.SetTooltip(cell.Tooltip);
  }

  private void DrawReviewDetail(ReviewRow? row)
  {
    if (row is null)
    {
      ImGui.TextDisabled("Select an item on the left to inspect its exits and board details.");
      return;
    }

    var badgeText = row.IsStanding
      ? (row.KeepListedStaged
        ? "Keep Listed"
        : row.StagedAction != StandingAction.None
          ? StandingReAsk.Verb(row.StagedAction)
          : "Needs Eye")
      : ReviewExits.ShortName(row.CurrentExit);
    var badgeColor = row.HighlightAmber ? ScroogeColors.Amber : ScroogeColors.Earned;

    CountingHouseUi.DrawCardHeader(
      row.Name,
      badge: badgeText,
      badgeColor: badgeColor);

    if (row.IsHq || row.Qualifier.Length > 0)
    {
      if (row.IsHq)
      {
        CountingHouseUi.DrawHqTag(true, sameLine: false);
        if (row.Qualifier.Length > 0)
        {
          ImGui.SameLine();
          ImGui.TextDisabled($"- {row.Qualifier}");
        }
      }
      else
      {
        ImGui.TextDisabled(row.Qualifier);
      }
      ImGui.Spacing();
    }

    if (row.NeedsEyeSummary.Length > 0)
    {
      if (CountingHouseUi.BeginInsetBox("##detailNeedEye", height: 0f, estimatedHeight: 32f,
          borderOverride: ScroogeColors.Amber))
      {
        ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Amber);
        ImGui.TextWrapped(row.NeedsEyeSummary);
        ImGui.PopStyleColor();
      }
      CountingHouseUi.EndInsetBox();
      ImGui.Spacing();
    }

    if (row.PastRulingNote.Length > 0)
    {
      CountingHouseUi.DrawBadge(
        row.PastRulingNote,
        ScroogeColors.Muted,
        "Previous Round choice (context only - Scrooge still picks today's best exit).");
      ImGui.Spacing();
    }

    if (CountingHouseUi.BeginInsetBox("##detailFacts", height: 0f, estimatedHeight: 90f))
    {
      foreach (var fact in row.Facts)
      {
        ImGui.TextDisabled($"{fact.Label}:");
        ImGui.SameLine();
        ImGui.TextWrapped(fact.Value);
      }
    }
    CountingHouseUi.EndInsetBox();

    ImGui.Spacing();
    DrawInlineMarketSnapshot(row);
    ImGui.Spacing();

    if (row.IsStanding && _liveByKey.TryGetValue(row.Key, out var live) && live.Standing is { } standing)
    {
      DrawDetailStandingVerbs(row, standing.Item);
    }
    else
    {
      DrawDetailBagExits(row);
    }

    DrawDetailFooter(row);
  }

  private BoardMirror.MirrorModel? GetCachedMirror(ReviewRow row)
  {
    if (!row.BoardSpeaks)
    {
      _mirrorCacheKey = default;
      _selectedMirror = null;
      return null;
    }

    var key = (row.Key, _cache.EvidenceStamp, row.CurrentAsk);
    if (_mirrorCacheKey.Equals(key))
      return _selectedMirror;

    _mirrorCacheKey = key;
    if (BoardCache.EvaluateBanked(row.ItemId, row.IsHq, row.CurrentAsk) is { } banked)
    {
      _selectedMirror = BoardMirror.Compose(
        banked.Snapshot,
        banked.ScanAt,
        banked.SalesRaw,
        row.IsHq,
        banked.Answer.Decision,
        Plugin.Clock.UnixSeconds(),
        hqOnly: banked.HqPricing);
    }
    else
    {
      _selectedMirror = null;
    }

    return _selectedMirror;
  }

  private void DrawInlineMarketSnapshot(ReviewRow row)
  {
    if (CountingHouseUi.BeginInsetBox("##detailSnap", height: 0f, estimatedHeight: 132f))
    {
      if (!row.BoardSpeaks)
      {
        ImGui.TextColored(ScroogeColors.Info, "Market Board");
        ImGui.TextDisabled("Untradeable item - no market board listings or sales tape.");
      }
      else if (GetCachedMirror(row) is { } mirror)
      {
        ImGui.TextColored(ScroogeColors.Info, "Market Snapshot");
        ImGui.SameLine();
        ImGui.TextDisabled($"({mirror.Rows.Count} asks, {mirror.Sales.Count} sales)");
        if (ImGui.IsItemHovered())
          ImGui.SetTooltip($"{mirror.BoardHeader}\n{mirror.TapeHeader}");

        DrawFullBoardHeaderButton(row);

        if (mirror.Rows.Count == 0 && mirror.Sales.Count == 0)
        {
          ImGui.TextDisabled("No banked board listings or sales for this item yet.");
        }
        else if (ImGui.GetContentRegionAvail().X >= 330f)
        {
          if (ImGui.BeginTable("##detailSnapCols", 2, ImGuiTableFlags.SizingStretchSame))
          {
            ImGui.TableNextColumn();
            DrawSnapBoardTable(mirror);
            ImGui.TableNextColumn();
            DrawSnapSalesTable(mirror);
            ImGui.EndTable();
          }
        }
        else
        {
          DrawSnapBoardTable(mirror);
          ImGui.Spacing();
          DrawSnapSalesTable(mirror);
        }
      }
      else
      {
        ImGui.TextColored(ScroogeColors.Info, "Market Snapshot");
        DrawFullBoardHeaderButton(row);
        ImGui.TextDisabled("Board snapshot unavailable.");
      }
    }
    CountingHouseUi.EndInsetBox();
  }

  private static void DrawFullBoardHeaderButton(ReviewRow row)
  {
    const string label = "Full Board";
    CountingHouseUi.AlignRightOnLine(CountingHouseUi.ButtonWidth(label), wrapIfTight: true);

    ImGui.PushStyleColor(ImGuiCol.Button, ScroogeColors.PillInactiveBg);
    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ScroogeColors.PillActiveBg);
    if (ImGui.SmallButton($"{label}###reviewFullBoard"))
      Plugin.BoardMirror.Open(row.ItemId, row.IsHq, row.Name, row.CurrentAsk);
    ImGui.PopStyleColor(2);
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip("Open the full Board Mirror to inspect all sellers and buyer history.");
  }

  private static void DrawSnapBoardTable(BoardMirror.MirrorModel mirror)
  {
    ImGui.TextDisabled($"Board ({mirror.Rows.Count})");
    CountingHouseUi.DrawBoardSnapshotTable("##snapBoard", mirror.Rows, compact: true, maxRows: 5, emptyText: "No current asks.");
  }

  private static void DrawSnapSalesTable(BoardMirror.MirrorModel mirror)
  {
    ImGui.TextDisabled($"Recent Sales ({mirror.Sales.Count})");
    CountingHouseUi.DrawSaleTapeTable("##snapTape", mirror.Sales, compact: true, maxRows: 5, emptyText: "No recent sales.");
  }

  private void DrawDetailFooter(ReviewRow row)
  {
    if (row.IsStanding)
      return;

    ImGui.Spacing();
    ImGui.Separator();
    ImGui.Spacing();

    if (ImGui.SmallButton($"Always Vendor###detAlwaysVendor_{row.Key}"))
      ApplyBagItemRule(row, ban: false);
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip("Always route this item variant directly to Vendor in future Rounds.");

    ImGui.SameLine();
    ImGui.PushStyleColor(ImGuiCol.Button, ScroogeColors.SurfaceInset);
    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ScroogeColors.BanStripe);
    ImGui.PushStyleColor(ImGuiCol.Border, ScroogeColors.DangerBorder);
    ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Spent);
    ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
    if (ImGui.SmallButton($"Ban###detBan_{row.Key}"))
      ApplyBagItemRule(row, ban: true);
    ImGui.PopStyleVar();
    ImGui.PopStyleColor(4);
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip("Permanently hide and ignore this item variant in future Rounds.");
  }

  private void ApplyBagItemRule(ReviewRow row, bool ban)
  {
    var nextEye = ReviewModel.NextEyeSelectionAfterRemoval(_lastVisibleEyeKeys, row.Key);
    _choices.Make(new PlayerChoice.SetItemRule(row.ItemId, row.IsHq, Ban: ban));
    if (nextEye is not null)
      _selectedKey = nextEye;
  }

  private void DrawDetailBagExits(ReviewRow row)
  {
    ImGui.TextDisabled("Exit:");
    for (var i = 0; i < row.Cells.Length; i++)
    {
      var cell = row.Cells[i];
      if (i > 0) ImGui.SameLine();
      ImGui.BeginDisabled(!cell.DoorOpen);
      var btnColor = cell.IsOverrideAmber ? ScroogeColors.Amber
        : cell.IsActive ? ScroogeColors.CardActiveBorder
        : ScroogeColors.PillInactiveBg;
      ImGui.PushStyleColor(ImGuiCol.Button, btnColor);
      if (ImGui.Button($"{ReviewExits.ShortName(cell.Exit)}###detExit_{row.Key}_{cell.Exit}"))
      {
        _choices.Make(new PlayerChoice.RuleRow(row.Key, cell.Exit));
        AdvanceNeedsEyeSelection(row.Key);
      }
      ImGui.PopStyleColor();
      ImGui.EndDisabled();
      if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        ImGui.SetTooltip(cell.Tooltip);
    }
  }

  private void DrawDetailStandingVerbs(ReviewRow row, PricingItem item)
  {
    ImGui.TextDisabled("Action:");
    var call = CallClassOf(item);
    var maxRightX = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
    var style = ImGui.GetStyle();
    var padW = style.FramePadding.X * 2f;

    for (var i = 0; i < row.StandingVerbs.Count; i++)
    {
      var verb = row.StandingVerbs[i];
      if (i > 0)
      {
        var neededW = ImGui.CalcTextSize(verb.Label).X + padW;
        var nextX = ImGui.GetItemRectMax().X + style.ItemSpacing.X;
        if (nextX + neededW <= maxRightX)
          ImGui.SameLine();
      }

      var isActive = verb.IsDismiss
        ? row.KeepListedStaged
        : _actions.TryGetValue(item, out var staged) && staged.Action == verb.Action;

      ImGui.PushStyleColor(ImGuiCol.Button,
        isActive ? ScroogeColors.Amber : ScroogeColors.PillActiveBg);
      ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ScroogeColors.CardActiveBorder);
      ImGui.PushStyleColor(ImGuiCol.Text,
        isActive ? ScroogeColors.SurfaceInset : ScroogeColors.TextPrimary);
      ImGui.PushStyleColor(ImGuiCol.Border,
        isActive ? ScroogeColors.CardActiveBorder : ScroogeColors.CardBorder);
      ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, isActive ? 1.5f : 1f);

      var idSuffix = verb.IsDismiss ? $"dismiss_{i}" : $"{verb.Action}";
      if (ImGui.Button($"{verb.Label}###detVerb_{row.Key}_{idSuffix}"))
      {
        if (verb.IsDismiss)
          _choices.Make(new PlayerChoice.DismissStanding(row.Key));
        else if (isActive)
          _choices.Make(new PlayerChoice.UnstageVerb(item));
        else
          _choices.Make(new PlayerChoice.StageVerb(item, verb.Action, call));

        if (!isActive)
          AdvanceNeedsEyeSelection(row.Key);
      }

      ImGui.PopStyleVar();
      ImGui.PopStyleColor(4);

      if (ImGui.IsItemHovered())
      {
        var tip = verb.IsDismiss
          ? (isActive
            ? "Staged to keep listed (flag clears on Continue). Click again to clear."
            : "Leave this listing on the market and clear the flag on Continue.")
          : (isActive
            ? "Staged for the Retainers step. Click again to clear."
            : $"Stage '{verb.Label}' to run at the Retainers bell.");
        ImGui.SetTooltip(tip);
      }
    }
  }
}
