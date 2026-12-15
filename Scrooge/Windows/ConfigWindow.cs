using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;

namespace Scrooge.Windows;

/// <summary>
/// Scrooge plugin settings window styled with the Counting House palette:
/// compact quote + posture masthead over four everyday tabs
/// (<c>Pricing &amp; Routing</c>, <c>Rounds &amp; Retainers</c>, <c>Item Rules</c>,
/// <c>General</c>) with tuning, pacing, recording, and debug maintenance tucked inside
/// a collapsed <c>Advanced</c> fold under <c>General</c>.
/// </summary>
public sealed partial class ConfigWindow : Window
{
  private sealed record ConfigTelemetry(int? MeasuredSealRate, (int Tokens, long Timestamp)? BankedVentureTokens, long? TodayNet);

  private string _currentQuote = string.Empty;
  private string _currentQuoteAuthor = string.Empty;

  private TabCache<ConfigTelemetry>? _telemetryCacheField;
  private TabCache<ConfigTelemetry> TelemetryCache => _telemetryCacheField ??= new(ReadTelemetry, TabCache.Tab, Plugin.Clock);

  /// <summary>Refreshes the header quote and telemetry whenever the settings window opens.</summary>
  public override void OnOpen()
  {
    if (GilStorage.StorageAvailable)
    {
      try
      {
        var quote = GilStorage.GetRandomQuote();
        if (quote != null)
        {
          _currentQuote = quote.Text;
          _currentQuoteAuthor = quote.Author;
        }
      }
      catch (Exception ex)
      {
        Svc.Log.Warning(ex, "[Settings] Failed to load header quote");
        _currentQuote = string.Empty;
        _currentQuoteAuthor = string.Empty;
      }
    }
    else
    {
      _currentQuote = string.Empty;
      _currentQuoteAuthor = string.Empty;
    }
    _draftCurveCenter = null;
    _draftCurveWidth = null;
    _vendorRulesCache.Invalidate();
    _bannedRulesCache.Invalidate();
    _telemetryCacheField?.Invalidate();
  }

  /// <summary>Initializes the settings window with landscape-first default size and non-clipping bounds.</summary>
  public ConfigWindow()
    : base("Scrooge Configuration")
  {
    Size = new Vector2(940, 720);
    SizeCondition = ImGuiCond.FirstUseEver;
    SizeConstraints = new WindowSizeConstraints
    {
      MinimumSize = new Vector2(680, 500),
      MaximumSize = new Vector2(1280, 1600),
    };
  }

  private static ConfigTelemetry ReadTelemetry()
  {
    if (!GilStorage.StorageAvailable)
      return new ConfigTelemetry(null, null, null);

    int? measuredSealRate = null;
    try { measuredSealRate = VentureReturns.EmpiricalSealToGilRate(); }
    catch { /* storage unavailable - fallback remains active */ }

    (int Tokens, long Timestamp)? bankedTokens = null;
    try { bankedTokens = GilStorage.GetLatestVentureTokens(); }
    catch { /* ignore snapshot read failures */ }

    long? todayNet = null;
    try { todayNet = TodayNet.ComputeTodayNet(GilStorage.Connection, Plugin.Clock); }
    catch { /* ignore ledger read failures */ }

    return new ConfigTelemetry(measuredSealRate, bankedTokens, todayNet);
  }

  /// <summary>Draws the masthead and four-tab Counting House configuration window.</summary>
  public override void Draw()
  {
    var cfg = Plugin.Configuration;
    var telemetry = TelemetryCache.Get();

    DrawMasthead(cfg, telemetry);
    ImGui.Spacing();

    if (ImGui.BeginTabBar("##ConfigTabs"))
    {
      if (ImGui.BeginTabItem("Pricing & Routing"))
      {
        DrawPricingAndRoutingTab(cfg, telemetry);
        ImGui.EndTabItem();
      }

      if (ImGui.BeginTabItem("Rounds & Retainers"))
      {
        DrawRoundsAndRetainersTab(cfg);
        ImGui.EndTabItem();
      }

      if (ImGui.BeginTabItem("Item Rules"))
      {
        DrawItemRulesTab(cfg);
        ImGui.EndTabItem();
      }

      if (ImGui.BeginTabItem("General"))
      {
        DrawGeneralTab(cfg, telemetry);
        ImGui.EndTabItem();
      }

      ImGui.EndTabBar();
    }

    // Players care about the version (installer shows it); the exact-commit fingerprint only matters for dev testing.
    if (Plugin.PluginInterface.IsDev)
    {
      ImGui.Spacing();
      ImGui.TextDisabled($"build {BuildStamp.Line}");
    }
  }

  private void DrawMasthead(Configuration cfg, ConfigTelemetry telemetry)
  {
    var floorLabel = cfg.PriceFloorMode switch
    {
      PriceFloorMode.DomanEnclave => "Doman 2x",
      PriceFloorMode.Vendor => "Vendor",
      _ => "None",
    };
    var floorValue = cfg.MinimumListingPrice > 0
      ? $"{floorLabel} · {cfg.MinimumListingPrice:N0}g min"
      : floorLabel;
    var floorColor = cfg.PriceFloorMode == PriceFloorMode.DomanEnclave
      ? ScroogeColors.Gold
      : cfg.PriceFloorMode == PriceFloorMode.Vendor
        ? ScroogeColors.Earned
        : cfg.MinimumListingPrice > 0 ? ScroogeColors.Info : ScroogeColors.Amber;

    var writeValue = cfg.UndercutMode switch
    {
      UndercutMode.FixedAmount => $"Fixed (-{cfg.UndercutAmount:N0}g)",
      UndercutMode.GentlemansMatch => "Match",
      UndercutMode.CleanNumbers => "Clean",
      UndercutMode.Humanized => $"Humanized (1-{cfg.HumanizedMaxPinch}g)",
      _ => ConfigWidgets.FormatEnumName(cfg.UndercutMode.ToString()),
    };

    var activeRate = telemetry.MeasuredSealRate ?? cfg.SealToGilRate;
    var sealRange = $"{MoneyText.Compact(cfg.SealCurveFullBelow)}-{MoneyText.Compact(cfg.SealCurveZeroAbove)}";
    var sealsValue = telemetry.MeasuredSealRate is int measured
      ? $"{sealRange} · ~{measured}g/s"
      : $"{sealRange} · ~{activeRate}g/s est";
    var sealsColor = telemetry.MeasuredSealRate.HasValue ? ScroogeColors.Earned : ScroogeColors.Muted;

    var vendorCount = cfg.AlwaysVendorItemIds.Count;
    var banCount = cfg.BannedItemIds.Count;
    var rulesValue = $"{vendorCount} vendor · {banCount} banned";
    var rulesColor = vendorCount + banCount > 0 ? ScroogeColors.Amber : ScroogeColors.Muted;

    if (CountingHouseUi.BeginAutoCard("##ConfigMasthead", string.IsNullOrEmpty(_currentQuote) ? 46f : 102f))
    {
      if (!string.IsNullOrEmpty(_currentQuote))
      {
        ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Header);
        ImGui.TextWrapped($"\"{_currentQuote}\"");
        ImGui.Text($"  - {_currentQuoteAuthor}");
        ImGui.PopStyleColor();
        ImGui.Spacing();
      }

      DrawChipRow(
      [
        ("FLOOR", floorValue, floorColor, "Active price floor mode and minimum listing floor. Scrooge enforces the higher of the two."),
        ("WRITE", writeValue, ScroogeColors.Info, "How Scrooge prices your listing relative to competing sellers."),
        ("SEALS", sealsValue, sealsColor, "Venture token thermostat sweet spot (full value to zero value) and GC seal-to-gil rate."),
        ("RULES", rulesValue, rulesColor, "Items tagged Always Vendor or Banned via bag or sell-list right-click menus."),
      ]);
    }
    CountingHouseUi.EndAutoCard();
  }

  private static void DrawChipRow(ReadOnlySpan<(string Label, string Value, Vector4 Color, string Tooltip)> chips)
  {
    var availW = ImGui.GetContentRegionAvail().X;
    var rowUsed = 0f;
    for (int i = 0; i < chips.Length; i++)
    {
      var chip = chips[i];
      var size = CountingHouseUi.MeasurePostureChip(chip.Label, chip.Value);
      if (i > 0 && rowUsed + 8f + size.X <= availW - 2f)
      {
        ImGui.SameLine(0, 8);
        rowUsed += 8f + size.X;
      }
      else
      {
        rowUsed = size.X;
      }
      CountingHouseUi.DrawPostureChip(chip.Label, chip.Value, chip.Color, chip.Tooltip);
    }
  }

  /// <summary>
  /// Persist a pricing knob and drop the run's cached prices so active runs and hotkey
  /// bursts immediately re-price against the updated settings.
  /// </summary>
  private static void SavePricing()
  {
    Plugin.Configuration.Save();
    Plugin.PinchHost.ClearCachedPrices();
  }

  /// <summary>
  /// Scrollbar-invariant wide-layout check: keyed off window width minus window padding
  /// rather than <see cref="ImGui.GetContentRegionAvail"/> so an outer vertical scrollbar
  /// appearing in 1-column mode can never bounce the tab back and forth across 840px.
  /// </summary>
  private static bool IsWideLayout()
    => ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X * 2f >= 840f;
}
