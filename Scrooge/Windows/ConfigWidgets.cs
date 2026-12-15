using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;

namespace Scrooge.Windows;

/// <summary>
/// Shared configuration row, hint, enum dropdown, and hotkey selector widgets for <see cref="ConfigWindow"/>.
/// </summary>
internal static class ConfigWidgets
{
  /// <summary>Caches raw and spaced enum names once per enum type.</summary>
  private static class EnumNames<T> where T : struct, Enum
  {
    internal static readonly string[] Raw = Enum.GetNames<T>();

    internal static readonly string[] Display = [.. Raw.Select(FormatEnumName)];
  }

  /// <summary>Converts PascalCase enum names to display-friendly format (e.g. "FixedAmount" → "Fixed Amount").</summary>
  /// <param name="name">The raw PascalCase enum name.</param>
  /// <returns>The name with spaces inserted before each capital letter (except the first).</returns>
  internal static string FormatEnumName(string name)
  {
    var result = new System.Text.StringBuilder();

    for (int i = 0; i < name.Length; i++)
    {
      if (i > 0 && char.IsUpper(name[i]))
        result.Append(' ');

      result.Append(name[i]);
    }

    return result.ToString();
  }

  /// <summary>The '(?)' marker that trails whatever was just drawn, explaining itself on hover.</summary>
  /// <param name="text">The hover text.</param>
  internal static void Hint(string text)
  {
    ImGui.SameLine();
    ImGui.TextDisabled("(?)");
    CountingHouseUi.WrappedTooltipIfHovered(text);
  }

  /// <summary>
  /// Computes the shared label column offset for one or more form rows so aligned
  /// widgets never overlap long labels under wider fonts.
  /// </summary>
  /// <param name="minLabelWidth">Minimum label column width in pixels.</param>
  /// <param name="labels">The row labels sharing the column.</param>
  /// <returns>The widest required label offset including item spacing.</returns>
  internal static float LabelColumnWidth(float minLabelWidth, params ReadOnlySpan<string> labels)
  {
    var spacing = ImGui.GetStyle().ItemSpacing.X;
    var width = minLabelWidth;
    for (int i = 0; i < labels.Length; i++)
    {
      if (!string.IsNullOrEmpty(labels[i]))
        width = Math.Max(width, ImGui.CalcTextSize(labels[i]).X + spacing);
    }
    return width;
  }

  /// <summary>
  /// Computes a widget width that fits inside <paramref name="availWidth"/> without
  /// pushing trailing unit suffixes or <c>(?)</c> hint markers past the card edge.
  /// </summary>
  /// <param name="availWidth">Available horizontal content width in pixels.</param>
  /// <param name="labelColumnWidth">Reserved label column width in pixels.</param>
  /// <param name="widestSuffix">Widest trailing unit label on the row or card, if any.</param>
  /// <param name="hasHint">Whether a trailing <c>(?)</c> marker follows the row.</param>
  /// <param name="minWidth">Minimum usable widget width in pixels.</param>
  /// <param name="maxWidth">Maximum desired widget width in pixels.</param>
  /// <returns>The clamped widget width in pixels.</returns>
  internal static float FitWidgetWidth(
    float availWidth,
    float labelColumnWidth,
    string? widestSuffix = null,
    bool hasHint = true,
    float minWidth = 64f,
    float maxWidth = 150f)
  {
    var spacing = ImGui.GetStyle().ItemSpacing.X;
    var suffixW = string.IsNullOrEmpty(widestSuffix) ? 0f : spacing + ImGui.CalcTextSize(widestSuffix).X;
    var hintW = hasHint ? spacing + ImGui.CalcTextSize("(?)").X : 0f;
    var remaining = availWidth - labelColumnWidth - suffixW - hintW - 2f;
    return Math.Max(minWidth, Math.Min(maxWidth, remaining));
  }

  private static void BeginLabeledRow(string label, float width, float labelWidth)
  {
    ImGui.BeginGroup();
    ImGui.Text(label);
    if (labelWidth > 0f)
    {
      var safeWidth = Math.Max(labelWidth, ImGui.CalcTextSize(label).X + ImGui.GetStyle().ItemSpacing.X);
      ImGui.SameLine(safeWidth);
    }
    else
    {
      ImGui.SameLine();
    }
    ImGui.SetNextItemWidth(width);
  }

  private static void EndLabeledRow(string? suffix)
  {
    if (suffix != null)
    {
      ImGui.SameLine();
      ImGui.Text(suffix);
    }
    ImGui.EndGroup();
  }

  /// <summary>
  /// A label, a stepper, and an optional unit word, grouped so a trailing
  /// <see cref="Hint"/> hangs off the whole row rather than the last thing in it.
  /// </summary>
  /// <param name="label">The text drawn before the widget.</param>
  /// <param name="id">The widget's ImGui id (the '##name' form keeps the label out of it).</param>
  /// <param name="value">The value being edited.</param>
  /// <param name="width">Widget width in pixels.</param>
  /// <param name="step">Amount the -/+ buttons move the value.</param>
  /// <param name="stepFast">Amount the -/+ buttons move the value when held with ctrl.</param>
  /// <param name="suffix">Unit word drawn after the widget, if any.</param>
  /// <param name="labelWidth">Optional fixed label column width so multiple rows align their widgets.</param>
  /// <returns>True when the value changed this frame.</returns>
  internal static bool LabeledInt(string label, string id, ref int value, float width,
                                  int step = 1, int stepFast = 100, string? suffix = null, float labelWidth = 0f)
  {
    BeginLabeledRow(label, width, labelWidth);
    var changed = ImGui.InputInt(id, ref value, step, stepFast);
    EndLabeledRow(suffix);
    return changed;
  }

  /// <summary><see cref="LabeledInt"/>'s shape with a slider in place of the stepper.</summary>
  /// <param name="label">The text drawn before the widget.</param>
  /// <param name="id">The widget's ImGui id.</param>
  /// <param name="value">The value being edited.</param>
  /// <param name="min">Lowest value the slider offers.</param>
  /// <param name="max">Highest value the slider offers.</param>
  /// <param name="width">Widget width in pixels.</param>
  /// <param name="format">printf format for the number drawn inside the slider.</param>
  /// <param name="suffix">Unit word drawn after the widget, if any.</param>
  /// <param name="labelWidth">Optional fixed label column width so multiple rows align their widgets.</param>
  /// <returns>True when the value changed this frame.</returns>
  internal static bool LabeledSlider(string label, string id, ref int value, int min, int max, float width,
                                     string format = "%d", string? suffix = null, float labelWidth = 0f)
  {
    BeginLabeledRow(label, width, labelWidth);
    var changed = ImGui.SliderInt(id, ref value, min, max, format);
    EndLabeledRow(suffix);
    return changed;
  }

  /// <summary><see cref="LabeledSlider"/> for the knobs that measure in fractions.</summary>
  /// <param name="label">The text drawn before the widget.</param>
  /// <param name="id">The widget's ImGui id.</param>
  /// <param name="value">The value being edited.</param>
  /// <param name="min">Lowest value the slider offers.</param>
  /// <param name="max">Highest value the slider offers.</param>
  /// <param name="width">Widget width in pixels.</param>
  /// <param name="format">printf format for the number drawn inside the slider.</param>
  /// <param name="suffix">Unit word drawn after the widget, if any.</param>
  /// <param name="labelWidth">Optional fixed label column width so multiple rows align their widgets.</param>
  /// <returns>True when the value changed this frame.</returns>
  internal static bool LabeledFloat(string label, string id, ref float value, float min, float max, float width,
                                    string format = "%.3f", string? suffix = null, float labelWidth = 0f)
  {
    BeginLabeledRow(label, width, labelWidth);
    var changed = ImGui.SliderFloat(id, ref value, min, max, format);
    EndLabeledRow(suffix);
    return changed;
  }

  /// <summary>
  /// A dropdown over an enum's live NAMES, so a retired member simply stops appearing
  /// and the surviving ordinals stay frozen for the configs that store them. Width is
  /// the caller's (set it with SetNextItemWidth before the call), as is the Save.
  /// </summary>
  /// <typeparam name="T">The enum being chosen from.</typeparam>
  /// <param name="label">The combo's ImGui id.</param>
  /// <param name="value">The current selection, replaced when the player picks another.</param>
  /// <param name="formatNames">
  /// True to space out PascalCase names for display; false for enums whose names are
  /// already the thing the player reads (key names, where spacing them would be noise).
  /// </param>
  /// <returns>True when the selection changed this frame.</returns>
  internal static bool EnumCombo<T>(string label, ref T value, bool formatNames = true) where T : struct, Enum
  {
    var names = EnumNames<T>.Raw;
    var display = formatNames ? EnumNames<T>.Display : names;
    var index = Array.IndexOf(names, value.ToString());

    if (!ImGui.Combo(label, ref index, display, display.Length))
      return false;

    value = Enum.Parse<T>(names[index]);
    return true;
  }

  /// <summary>
  /// Curated hotkey choices for the settings combos: modifiers first, then letters, digits,
  /// F-keys, and space, excluding irrelevant mouse, IME, and OEM virtual keys.
  /// </summary>
  private static readonly VirtualKey[] HotkeyChoices = BuildHotkeyChoices();

  private static readonly string[] HotkeyDisplayNames = Array.ConvertAll(HotkeyChoices, KeyDisplay);
  private static readonly Dictionary<VirtualKey, (VirtualKey[] Choices, string[] Display)> CustomHotkeyCache = new();

  private static VirtualKey[] BuildHotkeyChoices()
  {
    var keys = new List<VirtualKey>
    {
      VirtualKey.SHIFT,
      VirtualKey.CONTROL,
      VirtualKey.MENU,
      VirtualKey.SPACE,
    };
    for (var k = VirtualKey.A; k <= VirtualKey.Z; k++)
      keys.Add(k);
    for (var k = VirtualKey.KEY_0; k <= VirtualKey.KEY_9; k++)
      keys.Add(k);
    for (var k = VirtualKey.F1; k <= VirtualKey.F12; k++)
      keys.Add(k);
    return [.. keys];
  }

  /// <summary>Formats <see cref="VirtualKey"/> names into concise keyboard labels (e.g. MENU -> ALT, KEY_3 -> 3).</summary>
  internal static string KeyDisplay(VirtualKey key) => key switch
  {
    VirtualKey.MENU => "ALT",
    VirtualKey.SPACE => "SPACE",
    var k => k.ToString().Replace("KEY_", ""),
  };

  /// <summary>
  /// Dropdown over curated hotkeys; prepends any non-curated stored binding so existing configs
  /// stay visible and selectable.
  /// </summary>
  internal static bool KeyCombo(string label, ref VirtualKey value)
  {
    var choices = HotkeyChoices;
    var display = HotkeyDisplayNames;
    var index = Array.IndexOf(choices, value);
    if (index < 0)
    {
      if (!CustomHotkeyCache.TryGetValue(value, out var cached))
      {
        if (CustomHotkeyCache.Count >= 16)
          CustomHotkeyCache.Clear();
        cached = ([value, .. HotkeyChoices], [KeyDisplay(value), .. HotkeyDisplayNames]);
        CustomHotkeyCache[value] = cached;
      }
      choices = cached.Choices;
      display = cached.Display;
      index = 0;
    }

    if (!ImGui.Combo(label, ref index, display, display.Length))
      return false;

    value = choices[index];
    return true;
  }
}
