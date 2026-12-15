using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

internal sealed partial class GilWindow
{
  private readonly TabCache<bool> _hasRetainerScan =
    new(GilStorage.HasAnyRetainerScan, TabCache.Tab, Plugin.Clock);

  /// <summary>
  /// Draws the 3-line cold-start guidance card at the top of the Gil Dashboard
  /// until the database records its first retainer scan.
  /// </summary>
  private void DrawColdStartCard()
  {
    if (!ColdStartCard.ShouldShow(_hasRetainerScan.Get()))
      return;

    DrawColdStartCardPanel("##gilColdStart");
  }

  /// <summary>Renders the bordered 3-line cold-start card shared by Rounds and the Dashboard.</summary>
  internal static void DrawColdStartCardPanel(string tableId)
  {
    if (ImGui.BeginTable(tableId, 1, ImGuiTableFlags.BordersOuter | ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();
      ImGui.TableNextColumn();
      ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0,
        ImGui.GetColorU32(new Vector4(0.18f, 0.16f, 0.12f, 0.35f)));
      ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Header);
      ImGui.TextWrapped(ColdStartCard.Line1);
      ImGui.PopStyleColor();
      ImGui.TextWrapped(ColdStartCard.Line2);
      ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Info);
      ImGui.TextWrapped(ColdStartCard.Line3);
      ImGui.PopStyleColor();
      ImGui.EndTable();
    }
    ImGui.Spacing();
  }
}
