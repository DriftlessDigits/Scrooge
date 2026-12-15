using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>
/// Shared Counting House visual primitives reused across <see cref="GilWindow"/>,
/// <see cref="ConfigWindow"/>, and the Round/Run Log surfaces: framed cards,
/// inset preview wells, posture chips, badges, segmented pills, and horizontal
/// bars. Keeps border weights, surface colors, and alignment identical across
/// every Scrooge window.
/// </summary>
internal static class CountingHouseUi
{
  private sealed record CardFrame(uint Key, float PaddingY, bool Visible, bool Measure);

  private static readonly Dictionary<uint, float> AutoCardHeights = new();
  private static readonly Stack<CardFrame> CardStack = new();

  /// <summary>Opens a fixed-height framed Counting House card; always pair with <see cref="EndMetricCard"/>.</summary>
  internal static bool BeginMetricCard(string id, float height, bool active = false, Vector4? borderOverride = null)
  {
    ImGui.PushStyleColor(ImGuiCol.ChildBg, ScroogeColors.CardBg);
    ImGui.PushStyleColor(ImGuiCol.Border, borderOverride ?? (active ? ScroogeColors.CardActiveBorder : ScroogeColors.CardBorder));
    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 8f));
    ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 6f);
    return ImGui.BeginChild(id, new Vector2(0, height), true,
      ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
  }

  /// <summary>Closes a card opened with <see cref="BeginMetricCard"/>.</summary>
  internal static void EndMetricCard()
  {
    ImGui.EndChild();
    ImGui.PopStyleVar(2);
    ImGui.PopStyleColor(2);
  }

  /// <summary>
  /// Opens a framed Counting House card whose height auto-fits its drawn content
  /// on subsequent frames while using <paramref name="estimatedHeight"/> before
  /// the first measurement. Always pair with <see cref="EndAutoCard"/>.
  /// </summary>
  internal static bool BeginAutoCard(string id, float estimatedHeight, Vector4? borderOverride = null)
    => BeginMeasuredChild(id, estimatedHeight, ScroogeColors.CardBg,
      borderOverride ?? ScroogeColors.CardBorder, new Vector2(12f, 10f), 6f);

  /// <summary>Closes a card opened with <see cref="BeginAutoCard"/> and records its fitted height.</summary>
  internal static void EndAutoCard() => EndMeasuredChild();

  /// <summary>Opens a scrollable framed Counting House card with fixed or available height; pair with <see cref="EndScrollCard"/>.</summary>
  internal static bool BeginScrollCard(string id, float height, Vector4? borderOverride = null, float width = 0f)
  {
    ImGui.PushStyleColor(ImGuiCol.ChildBg, ScroogeColors.CardBg);
    ImGui.PushStyleColor(ImGuiCol.Border, borderOverride ?? ScroogeColors.CardBorder);
    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 10f));
    ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 6f);
    return ImGui.BeginChild(id, new Vector2(width, height), true);
  }

  /// <summary>Closes a card opened with <see cref="BeginScrollCard"/>.</summary>
  internal static void EndScrollCard()
  {
    ImGui.EndChild();
    ImGui.PopStyleVar(2);
    ImGui.PopStyleColor(2);
  }

  /// <summary>
  /// Opens a darker recessed inner well inside a Counting House card for live
  /// write/chat previews or hotkey tiles. When <paramref name="height"/> is
  /// zero or negative, auto-fits its drawn content like <see cref="BeginAutoCard"/>.
  /// Always pair with <see cref="EndInsetBox"/>.
  /// </summary>
  internal static bool BeginInsetBox(string id, float height = 0f, float estimatedHeight = 46f, Vector4? borderOverride = null)
  {
    if (height > 0f)
    {
      if (CardStack.Count > 32) CardStack.Clear();
      CardStack.Push(new CardFrame(0, 0f, false, false));
      ImGui.PushStyleColor(ImGuiCol.ChildBg, ScroogeColors.SurfaceInset);
      ImGui.PushStyleColor(ImGuiCol.Border, borderOverride ?? ScroogeColors.CardBorder);
      ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(9f, 7f));
      ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 4f);
      return ImGui.BeginChild(id, new Vector2(0, height), true,
        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
    }

    return BeginMeasuredChild(id, estimatedHeight, ScroogeColors.SurfaceInset,
      borderOverride ?? ScroogeColors.CardBorder, new Vector2(9f, 7f), 4f);
  }

  /// <summary>Closes a well opened with <see cref="BeginInsetBox"/>.</summary>
  internal static void EndInsetBox() => EndMeasuredChild();

  /// <summary>Opens a scrollable recessed inner well for live feeds or transcripts; pair with <see cref="EndScrollInsetBox"/>.</summary>
  internal static bool BeginScrollInsetBox(string id, float height, Vector4? borderOverride = null)
  {
    ImGui.PushStyleColor(ImGuiCol.ChildBg, ScroogeColors.SurfaceInset);
    ImGui.PushStyleColor(ImGuiCol.Border, borderOverride ?? ScroogeColors.CardBorder);
    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(9f, 7f));
    ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 4f);
    return ImGui.BeginChild(id, new Vector2(0, height), true);
  }

  /// <summary>Closes a scrollable well opened with <see cref="BeginScrollInsetBox"/>.</summary>
  internal static void EndScrollInsetBox()
  {
    ImGui.EndChild();
    ImGui.PopStyleVar(2);
    ImGui.PopStyleColor(2);
  }

  private static bool BeginMeasuredChild(string id, float estimatedHeight, Vector4 bg, Vector4 border, Vector2 padding, float rounding)
  {
    if (CardStack.Count > 32) CardStack.Clear();
    var key = ImGui.GetID(id);
    var height = AutoCardHeights.TryGetValue(key, out var cached) ? cached : estimatedHeight;
    ImGui.PushStyleColor(ImGuiCol.ChildBg, bg);
    ImGui.PushStyleColor(ImGuiCol.Border, border);
    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, padding);
    ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, rounding);
    var visible = ImGui.BeginChild(id, new Vector2(0, height), true,
      ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
    CardStack.Push(new CardFrame(key, padding.Y, visible, true));
    return visible;
  }

  private static void EndMeasuredChild()
  {
    if (CardStack.Count > 0)
    {
      var frame = CardStack.Pop();
      if (frame.Visible && frame.Measure)
      {
        var needed = MathF.Ceiling(ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + frame.PaddingY + 2f);
        needed = Math.Max(28f, needed);
        if (!AutoCardHeights.TryGetValue(frame.Key, out var prev) || MathF.Abs(prev - needed) >= 1.5f)
        {
          if (!AutoCardHeights.ContainsKey(frame.Key) && AutoCardHeights.Count >= 256)
            AutoCardHeights.Clear();
          AutoCardHeights[frame.Key] = needed;
        }
      }
    }

    ImGui.EndChild();
    ImGui.PopStyleVar(2);
    ImGui.PopStyleColor(2);
  }

  /// <summary>
  /// Draws a Counting House card title in parchment gold (or <paramref name="titleColor"/>),
  /// an optional right-aligned status badge, a subtle separator, and an optional muted subtitle.
  /// </summary>
  internal static void DrawCardHeader(string title, string? badge = null, Vector4? badgeColor = null,
    Vector4? titleColor = null, string? subtitle = null)
  {
    ImGui.TextColored(titleColor ?? ScroogeColors.Header, title);
    if (!string.IsNullOrEmpty(badge))
    {
      var tint = badgeColor ?? ScroogeColors.Muted;
      var badgeW = ImGui.CalcTextSize(badge).X + 14f;
      var rightX = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - badgeW;
      if (rightX > ImGui.GetCursorPosX() + ImGui.CalcTextSize(title).X + 8f)
      {
        ImGui.SameLine();
        ImGui.SetCursorPosX(rightX);
        DrawBadge(badge, tint);
      }
    }

    ImGui.Separator();
    if (!string.IsNullOrEmpty(subtitle))
    {
      ImGui.TextDisabled(subtitle);
    }
    ImGui.Spacing();
  }

  /// <summary>Draws a compact rounded status badge using <see cref="ImDrawListPtr"/>.</summary>
  internal static void DrawBadge(string text, Vector4 tint, string? tooltip = null)
  {
    var textSize = ImGui.CalcTextSize(text);
    var size = new Vector2(textSize.X + 14f, textSize.Y + 4f);
    var p = ImGui.GetCursorScreenPos();
    var dl = ImGui.GetWindowDrawList();
    var borderCol = new Vector4(tint.X, tint.Y, tint.Z, 0.45f);

    dl.AddRectFilled(p, p + size, ImGui.ColorConvertFloat4ToU32(ScroogeColors.BadgeBg), 4f);
    dl.AddRect(p, p + size, ImGui.ColorConvertFloat4ToU32(borderCol), 4f);
    dl.AddText(new Vector2(p.X + 7f, p.Y + 2f), ImGui.ColorConvertFloat4ToU32(tint), text);

    ImGui.Dummy(size);
    if (!string.IsNullOrEmpty(tooltip) && ImGui.IsItemHovered())
      ImGui.SetTooltip(tooltip);
  }

  /// <summary>
  /// Draws a framed horizontal status chip showing a muted <paramref name="label"/>
  /// beside a colored <paramref name="value"/> (e.g., <c>FLOOR  Vendor · 75g min</c>).
  /// </summary>
  internal static Vector2 MeasurePostureChip(string label, string value)
  {
    var labelSize = ImGui.CalcTextSize(label);
    var valueSize = ImGui.CalcTextSize(value);
    return new Vector2(labelSize.X + valueSize.X + 24f, Math.Max(labelSize.Y, valueSize.Y) + 8f);
  }

  /// <summary>Draws a framed posture chip measured by <see cref="MeasurePostureChip"/>.</summary>
  internal static void DrawPostureChip(string label, string value, Vector4 valueColor, string? tooltip = null)
  {
    var labelSize = ImGui.CalcTextSize(label);
    var valueSize = ImGui.CalcTextSize(value);
    var size = new Vector2(labelSize.X + valueSize.X + 24f, Math.Max(labelSize.Y, valueSize.Y) + 8f);
    var p = ImGui.GetCursorScreenPos();
    var dl = ImGui.GetWindowDrawList();

    dl.AddRectFilled(p, p + size, ImGui.ColorConvertFloat4ToU32(ScroogeColors.SurfaceInset), 4f);
    dl.AddRect(p, p + size, ImGui.ColorConvertFloat4ToU32(ScroogeColors.CardBorder), 4f);
    dl.AddText(new Vector2(p.X + 8f, p.Y + 4f), ImGui.ColorConvertFloat4ToU32(ScroogeColors.Muted), label);
    dl.AddText(new Vector2(p.X + 8f + labelSize.X + 8f, p.Y + 4f), ImGui.ColorConvertFloat4ToU32(valueColor), value);

    ImGui.Dummy(size);
    if (!string.IsNullOrEmpty(tooltip) && ImGui.IsItemHovered())
      ImGui.SetTooltip(tooltip);
  }

  /// <summary>Draws a single horizontal bar over a dark track using ImDrawList.</summary>
  internal static void DrawHorizontalBar(float fraction, Vector4 fillColor, float width = -1f, float height = 6f, float rounding = 3f)
  {
    var avail = width > 0f ? width : Math.Max(20f, ImGui.GetContentRegionAvail().X);
    var p = ImGui.GetCursorScreenPos();
    var dl = ImGui.GetWindowDrawList();
    dl.AddRectFilled(p, new Vector2(p.X + avail, p.Y + height),
      ImGui.ColorConvertFloat4ToU32(ScroogeColors.BarTrack), rounding);

    var clamped = Math.Clamp(fraction, 0f, 1f);
    if (clamped > 0.005f)
    {
      var fillW = Math.Max(height, avail * clamped);
      dl.AddRectFilled(p, new Vector2(p.X + Math.Min(avail, fillW), p.Y + height),
        ImGui.ColorConvertFloat4ToU32(fillColor), rounding);
    }

    ImGui.Dummy(new Vector2(avail, height));
  }

  /// <summary>Draws a contiguous multi-segment horizontal bar over a dark track using ImDrawList.</summary>
  internal static void DrawStackedBar(ReadOnlySpan<(float Fraction, Vector4 Color)> segments, float width = -1f, float height = 10f, float rounding = 3f)
  {
    var avail = width > 0f ? width : Math.Max(20f, ImGui.GetContentRegionAvail().X);
    var p = ImGui.GetCursorScreenPos();
    var dl = ImGui.GetWindowDrawList();
    dl.AddRectFilled(p, new Vector2(p.X + avail, p.Y + height),
      ImGui.ColorConvertFloat4ToU32(ScroogeColors.BarTrack), rounding);

    var x = p.X;
    var maxRight = p.X + avail;
    for (int i = 0; i < segments.Length; i++)
    {
      var (frac, color) = segments[i];
      if (frac <= 0f) continue;
      var segW = avail * frac;
      var right = Math.Min(maxRight, x + segW);
      if (right > x + 0.5f)
      {
        dl.AddRectFilled(new Vector2(x, p.Y), new Vector2(right, p.Y + height),
          ImGui.ColorConvertFloat4ToU32(color), i == 0 || right >= maxRight - 0.5f ? rounding : 0f);
        x = right;
      }
      if (x >= maxRight) break;
    }

    ImGui.Dummy(new Vector2(avail, height));
  }

  /// <summary>Draws a compact pill selector bar and returns true when <paramref name="selected"/> changed.</summary>
  internal static bool DrawPillBar(string idPrefix, ReadOnlySpan<string> labels, ref int selected)
  {
    var changed = false;
    for (int i = 0; i < labels.Length; i++)
    {
      if (i > 0) ImGui.SameLine(0, 6);
      var active = i == selected;
      ImGui.PushStyleColor(ImGuiCol.Button, active ? ScroogeColors.PillActiveBg : ScroogeColors.PillInactiveBg);
      if (ImGui.SmallButton($"{labels[i]}##{idPrefix}_{i}"))
      {
        if (selected != i)
        {
          selected = i;
          changed = true;
        }
      }
      ImGui.PopStyleColor();
    }
    return changed;
  }

  /// <summary>Draws a toggleable filter pill and returns true when <paramref name="active"/> flipped.</summary>
  internal static bool DrawTogglePill(string label, string id, ref bool active)
  {
    ImGui.PushStyleColor(ImGuiCol.Button, active ? ScroogeColors.PillActiveBg : ScroogeColors.PillInactiveBg);
    var clicked = ImGui.SmallButton($"{label}##{id}");
    ImGui.PopStyleColor();
    if (!clicked) return false;
    active = !active;
    return true;
  }

  /// <summary>Right-aligns text against the current column's available width.</summary>
  internal static void RightAligned(string text, bool disabled = false, Vector4? color = null)
  {
    var width = Math.Max(1f, ImGui.GetContentRegionAvail().X);
    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0f, width - ImGui.CalcTextSize(text).X));
    if (disabled) ImGui.TextDisabled(text);
    else if (color is Vector4 c) ImGui.TextColored(c, text);
    else ImGui.Text(text);
  }

  /// <summary>Draws a word-wrapped ImGui tooltip when <paramref name="text"/> is non-empty.</summary>
  internal static void DrawWrappedTooltip(string text, float wrapWidth = 420f)
  {
    if (string.IsNullOrEmpty(text))
      return;

    ImGui.BeginTooltip();
    ImGui.PushTextWrapPos(wrapWidth);
    ImGui.TextUnformatted(text);
    ImGui.PopTextWrapPos();
    ImGui.EndTooltip();
  }

  /// <summary>Draws a word-wrapped tooltip when the previously drawn item is hovered.</summary>
  internal static void WrappedTooltipIfHovered(string text, float wrapWidth = 420f)
  {
    if (!string.IsNullOrEmpty(text) && ImGui.IsItemHovered())
      DrawWrappedTooltip(text, wrapWidth);
  }

  /// <summary>Draws an inline <c>HQ</c> tag in <see cref="ScroogeColors.HqGold"/> when <paramref name="isHq"/> is true.</summary>
  internal static void DrawHqTag(bool isHq, bool sameLine = true, float spacing = -1f)
  {
    if (!isHq)
      return;

    if (sameLine)
    {
      if (spacing >= 0f)
        ImGui.SameLine(0f, spacing);
      else
        ImGui.SameLine();
    }
    ImGui.TextColored(ScroogeColors.HqGold, "HQ");
  }

  /// <summary>Draws an <c>HQ</c> table cell in gold or a muted dash for normal-quality rows.</summary>
  internal static void DrawHqCell(bool isHq)
  {
    if (isHq)
      ImGui.TextColored(ScroogeColors.HqGold, "HQ");
    else
      ImGui.TextDisabled("-");
  }

  /// <summary>Draws a vertically centered status dot (filled or hollow circle) sized to frame height.</summary>
  internal static void DrawStatusDot(Vector4 color, float radius = 4f, bool filled = true)
  {
    var h = ImGui.GetFrameHeight();
    var p = ImGui.GetCursorScreenPos();
    var center = new Vector2(p.X + radius, p.Y + h * 0.5f);
    var dl = ImGui.GetWindowDrawList();
    var colU32 = ImGui.ColorConvertFloat4ToU32(color);
    if (filled)
      dl.AddCircleFilled(center, radius, colU32);
    else
      dl.AddCircle(center, radius, colU32);
    ImGui.Dummy(new Vector2(radius * 2f, h));
  }

  /// <summary>
  /// Draws a shaded inset section header row across <paramref name="totalColumns"/> columns,
  /// placing <paramref name="label"/> in <paramref name="labelColumn"/>.
  /// </summary>
  internal static void DrawTableSectionDivider(string label, int totalColumns, Vector4? textColor = null, int labelColumn = 0)
  {
    ImGui.TableNextRow();
    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ScroogeColors.SurfaceInset));
    for (var c = 0; c < totalColumns; c++)
    {
      ImGui.TableNextColumn();
      if (c != labelColumn)
        continue;

      if (textColor is Vector4 color)
        ImGui.TextColored(color, label);
      else
        ImGui.TextDisabled(label);
    }
  }

  /// <summary>Computes the rendered width of an ImGui button or small button for <paramref name="label"/>.</summary>
  internal static float ButtonWidth(string label)
    => ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2f;

  /// <summary>
  /// Positions the cursor on the previous item's line right-aligned to fit <paramref name="width"/>
  /// when at least <paramref name="minGap"/> pixels remain; otherwise either wraps to a new line
  /// (<paramref name="wrapIfTight"/>) or advances inline with standard item spacing.
  /// </summary>
  internal static bool AlignRightOnLine(float width, float minGap = 8f, bool wrapIfTight = false)
  {
    ImGui.SameLine(0f, 0f);
    var cursorX = ImGui.GetCursorPosX();
    var avail = ImGui.GetContentRegionAvail().X;
    var rightX = cursorX + avail - width;
    if (cursorX + minGap <= rightX)
    {
      ImGui.SetCursorPosX(rightX);
      return true;
    }

    if (wrapIfTight)
    {
      ImGui.NewLine();
      return false;
    }

    ImGui.SetCursorPosX(cursorX + ImGui.GetStyle().ItemSpacing.X);
    return false;
  }

  /// <summary>Semantic text color for a <see cref="BoardMirror.MirrorCall"/> classification.</summary>
  internal static Vector4 MirrorCallColor(BoardMirror.MirrorCall call) => call switch
  {
    BoardMirror.MirrorCall.Own => ScroogeColors.Earned,
    BoardMirror.MirrorCall.Crasher => ScroogeColors.TagRed,
    BoardMirror.MirrorCall.Dreamer => ScroogeColors.Muted,
    BoardMirror.MirrorCall.OffLane => ScroogeColors.Stale,
    BoardMirror.MirrorCall.Unjudged => ScroogeColors.Stale,
    _ => ScroogeColors.Info,
  };

  /// <summary>
  /// Draws the board listings snapshot table in either full 5-column mode (Board Mirror)
  /// or compact 3-column capped mode (Review inline snapshot).
  /// </summary>
  internal static void DrawBoardSnapshotTable(
    string tableId,
    IReadOnlyList<BoardMirror.MirrorRow> rows,
    bool compact = false,
    int maxRows = int.MaxValue,
    string? emptyText = null)
    => DrawMirrorTable(
      tableId,
      rows,
      compact,
      maxRows,
      emptyText,
      entityColumn: "Seller",
      tailColumn: "Call",
      compactTailWidth: 78f,
      fullTailWidth: 90f,
      priceOf: static row => row.UnitPrice,
      qtyOf: static row => row.Quantity,
      isHqOf: static row => row.IsHq,
      entityOf: static row => row.Retainer,
      drawTail: static (row, isCompact) =>
      {
        var word = BoardMirror.CallWord(row.Call);
        if (isCompact && word.Length == 0)
          ImGui.TextDisabled("-");
        else
          ImGui.TextColored(MirrorCallColor(row.Call), word);
      });

  /// <summary>
  /// Draws the recent sales tape table in either full 5-column mode (Board Mirror)
  /// or compact 3-column capped mode (Review inline snapshot).
  /// </summary>
  internal static void DrawSaleTapeTable(
    string tableId,
    IReadOnlyList<BoardMirror.MirrorSaleRow> sales,
    bool compact = false,
    int maxRows = int.MaxValue,
    string? emptyText = null)
    => DrawMirrorTable(
      tableId,
      sales,
      compact,
      maxRows,
      emptyText,
      entityColumn: "Buyer",
      tailColumn: "When",
      compactTailWidth: 54f,
      fullTailWidth: 70f,
      priceOf: static sale => sale.UnitPrice,
      qtyOf: static sale => sale.Quantity,
      isHqOf: static sale => sale.IsHq,
      entityOf: static sale => sale.Buyer,
      drawTail: static (sale, _) => ImGui.TextDisabled(sale.WhenText));

  private static void DrawMirrorTable<T>(
    string tableId,
    IReadOnlyList<T> items,
    bool compact,
    int maxRows,
    string? emptyText,
    string entityColumn,
    string tailColumn,
    float compactTailWidth,
    float fullTailWidth,
    Func<T, long> priceOf,
    Func<T, int> qtyOf,
    Func<T, bool> isHqOf,
    Func<T, string> entityOf,
    Action<T, bool> drawTail)
  {
    if (items.Count == 0 || maxRows <= 0)
    {
      if (!string.IsNullOrEmpty(emptyText))
        ImGui.TextDisabled(emptyText);
      return;
    }

    var cols = compact ? 3 : 5;
    if (!ImGui.BeginTable(tableId, cols, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
      return;

    if (compact)
    {
      ImGui.TableSetupColumn("Price", ImGuiTableColumnFlags.WidthStretch);
      ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 28f);
      ImGui.TableSetupColumn(tailColumn == "When" ? "Age" : tailColumn, ImGuiTableColumnFlags.WidthFixed, compactTailWidth);
    }
    else
    {
      ImGui.TableSetupColumn("Price", ImGuiTableColumnFlags.WidthStretch, 80f);
      ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthStretch, 40f);
      ImGui.TableSetupColumn("HQ", ImGuiTableColumnFlags.WidthStretch, 30f);
      ImGui.TableSetupColumn(entityColumn, ImGuiTableColumnFlags.WidthStretch, 120f);
      ImGui.TableSetupColumn(tailColumn, ImGuiTableColumnFlags.WidthStretch, fullTailWidth);
    }
    ImGui.TableHeadersRow();

    var limit = Math.Min(items.Count, maxRows);
    for (var i = 0; i < limit; i++)
    {
      var item = items[i];
      var isHq = isHqOf(item);
      ImGui.TableNextRow();
      if (compact)
      {
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(Format.Gil(priceOf(item)));
        DrawHqTag(isHq, sameLine: true, spacing: 3f);

        ImGui.TableNextColumn();
        RightAligned($"{qtyOf(item)}");

        ImGui.TableNextColumn();
        drawTail(item, true);
      }
      else
      {
        ImGui.TableNextColumn(); ImGui.TextUnformatted(Format.Gil(priceOf(item)));
        ImGui.TableNextColumn(); ImGui.TextUnformatted($"{qtyOf(item)}");
        ImGui.TableNextColumn(); DrawHqCell(isHq);
        ImGui.TableNextColumn(); ImGui.TextUnformatted(entityOf(item));
        ImGui.TableNextColumn(); drawTail(item, false);
      }
    }

    ImGui.EndTable();
  }
}
