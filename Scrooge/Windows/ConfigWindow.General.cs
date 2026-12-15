using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>Settings General tab: chat verbosity toggles, live example preview, interface/log toggles, and collapsed Advanced fold.</summary>
public sealed partial class ConfigWindow
{
  private void DrawGeneralTab(Configuration cfg, ConfigTelemetry telemetry)
  {
    var wide = IsWideLayout();

    if (wide && ImGui.BeginTable("##GeneralTopGrid", 2, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();
      ImGui.TableNextColumn();
      DrawChatOutputCard(cfg);

      ImGui.TableNextColumn();
      DrawInterfaceCard(cfg, telemetry);

      ImGui.EndTable();
    }
    else
    {
      DrawChatOutputCard(cfg);
      ImGui.Spacing();
      DrawInterfaceCard(cfg, telemetry);
    }

    ImGui.Spacing();
    if (ImGui.CollapsingHeader("Advanced"))
    {
      ImGui.Spacing();
      DrawAdvancedSection(cfg);
    }
  }

  private static void DrawChatOutputCard(Configuration cfg)
  {
    if (CountingHouseUi.BeginAutoCard("##CardChatOutput", 242f))
    {
      CountingHouseUi.DrawCardHeader("Chat Output", subtitle: "What a run says in chat while it works.");

      var chatErrors = Plugin.Configuration.ShowErrorsInChat;
      if (ImGui.Checkbox("Show errors in chat", ref chatErrors))
      {
        Plugin.Configuration.ShowErrorsInChat = chatErrors;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Prints per-item warnings in chat when an item sits below your price floor, has no market data, or fails to price. Run-wide errors always print.");

      var adjustmentsMessages = Plugin.Configuration.ShowPriceAdjustmentsMessages;
      if (ImGui.Checkbox("Show price adjustments", ref adjustmentsMessages))
      {
        Plugin.Configuration.ShowPriceAdjustmentsMessages = adjustmentsMessages;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Prints each item's price change (with a clickable item link), held listings, and items priced from your own sale history. Vendor sales and run summaries always print.");

      var retainerNames = Plugin.Configuration.ShowRetainerNames;
      if (ImGui.Checkbox("Show retainer names", ref retainerNames))
      {
        Plugin.Configuration.ShowRetainerNames = retainerNames;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Prints each retainer's name in chat before Scrooge processes their listings.");

      ImGui.Spacing();
      if (CountingHouseUi.BeginInsetBox("##ChatPreview", estimatedHeight: 118f))
      {
        ImGui.TextDisabled("CHAT PREVIEW (EXAMPLE LINES)");
        var adjustLine = ChatVoice.PriceUpdate("Cedar Lumber", 4200, 4198, -0.05f)?.Unlinked
          ?? "Cedar Lumber: Pinching from 4,200 to 4,198, a cut of 0.05%";
        var errorLine = ChatVoice.BelowFloor("Walnut Chair", new EffectiveFloor(75, FloorBinding.PlayerMinimum), 60).Unlinked;

        DrawPreviewLine(retainerNames, ScroogeColors.Info, "Now Pinching items of retainer: Merchant");
        DrawPreviewLine(adjustmentsMessages, ScroogeColors.Earned, adjustLine);
        DrawPreviewLine(chatErrors, ScroogeColors.Warning, errorLine);
        ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Info);
        ImGui.TextWrapped("[Scrooge] Standing listings complete - vendored 2 items for 1,450 gil.");
        ImGui.PopStyleColor();
      }
      CountingHouseUi.EndInsetBox();
    }
    CountingHouseUi.EndAutoCard();
  }

  private static void DrawPreviewLine(bool enabled, Vector4 color, string text)
  {
    ImGui.PushStyleColor(ImGuiCol.Text, enabled ? color : ScroogeColors.Muted);
    ImGui.TextWrapped(text);
    ImGui.PopStyleColor();
  }

  private static void DrawInterfaceCard(Configuration cfg, ConfigTelemetry telemetry)
  {
    if (CountingHouseUi.BeginAutoCard("##CardInterface", 220f))
    {
      CountingHouseUi.DrawCardHeader("Interface & Run Log");

      var dtrOn = Plugin.Configuration.EnableDtrToday;
      if (ImGui.Checkbox("Today's gil in the server info bar", ref dtrOn))
      {
        Plugin.Configuration.EnableDtrToday = dtrOn;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Shows your live net gil earned or spent since local midnight in the server info bar. Click it to open the Gil Dashboard.");

      if (CountingHouseUi.BeginInsetBox("##DtrPreviewBox", estimatedHeight: 40f))
      {
        ImGui.TextDisabled("SERVER INFO BAR");
        if (dtrOn && telemetry.TodayNet is long net)
        {
          ImGui.TextColored(ScroogeColors.ForDelta(net), $"$ Today: {Format.SignedGil(net)}");
        }
        else if (dtrOn)
        {
          ImGui.TextDisabled("Hidden until today's movement is recorded");
        }
        else
        {
          ImGui.TextDisabled("Hidden from server info bar");
        }
      }
      CountingHouseUi.EndInsetBox();

      ImGui.Spacing();
      ImGui.Separator();
      ImGui.Spacing();

      var enableLedger = Plugin.Configuration.EnableLedger;
      if (ImGui.Checkbox("Keep Run Log", ref enableLedger))
      {
        Plugin.Configuration.EnableLedger = enableLedger;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Opens the Run Log window during Rounds and keeps a searchable transcript of every price change, sale, desynth, and skip. Turning this off disables logging entirely.");

      ImGui.TextDisabled("Records run transcripts for /scrooge log and Copy All.");
    }
    CountingHouseUi.EndAutoCard();
  }
}
