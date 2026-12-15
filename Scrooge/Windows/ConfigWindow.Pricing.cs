using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Scrooge.Windows;

/// <summary>Settings Pricing &amp; Routing tab: undercut write style, floors, Universalis fallback, thermostat, and exit weights.</summary>
public sealed partial class ConfigWindow
{
  private static readonly string[] PriceFloorLabels = ["None", "Vendor", "Doman 2x"];
  private static readonly PriceFloorMode[] PriceFloorValues =
  [
    PriceFloorMode.None,
    PriceFloorMode.Vendor,
    PriceFloorMode.DomanEnclave,
  ];

  private int? _draftCurveCenter;
  private int? _draftCurveWidth;

  private void DrawPricingAndRoutingTab(Configuration cfg, ConfigTelemetry telemetry)
  {
    var wide = IsWideLayout();

    if (wide && ImGui.BeginTable("##PricingGrid", 2, ImGuiTableFlags.SizingStretchSame))
    {
      ImGui.TableNextRow();
      ImGui.TableNextColumn();
      DrawUndercutCard(cfg);
      ImGui.Spacing();
      DrawFloorsAndCommunityCard(cfg);

      ImGui.TableNextColumn();
      DrawThermostatCard(cfg, telemetry);
      ImGui.Spacing();
      DrawExitWeightsCard(cfg);

      ImGui.EndTable();
      return;
    }

    DrawUndercutCard(cfg);
    ImGui.Spacing();
    DrawFloorsAndCommunityCard(cfg);
    ImGui.Spacing();
    DrawThermostatCard(cfg, telemetry);
    ImGui.Spacing();
    DrawExitWeightsCard(cfg);
  }

  private static void DrawUndercutCard(Configuration cfg)
  {
    var modeBadge = cfg.UndercutMode switch
    {
      UndercutMode.FixedAmount => "FIXED",
      UndercutMode.GentlemansMatch => "MATCH",
      UndercutMode.CleanNumbers => "CLEAN",
      UndercutMode.Humanized => "HUMANIZED",
      _ => "WRITE",
    };

    if (CountingHouseUi.BeginAutoCard("##CardUndercut", 252f))
    {
      CountingHouseUi.DrawCardHeader("Undercut & Listing", modeBadge, ScroogeColors.Info);

      var availW = ImGui.GetContentRegionAvail().X;
      var labelW = ConfigWidgets.LabelColumnWidth(
        138f,
        "Undercut Style:",
        "Amount:",
        "Max Random Pinch:",
        "Max Price Increase:");

      ImGui.BeginGroup();
      ImGui.Text("Undercut Style:");
      ImGui.SameLine(labelW);
      var undercutMode = Plugin.Configuration.UndercutMode;
      ImGui.SetNextItemWidth(ConfigWidgets.FitWidgetWidth(availW, labelW, minWidth: 100f, maxWidth: 170f));
      if (ConfigWidgets.EnumCombo("##undercutModeCombo", ref undercutMode))
      {
        Plugin.Configuration.UndercutMode = undercutMode;
        SavePricing();
      }
      ImGui.EndGroup();
      ConfigWidgets.Hint("How Scrooge prices against the target listing: Fixed Amount subtracts a flat gil amount, Gentleman's Match matches it, Clean Numbers rounds down to a tidy step, and Humanized varies between those three. Your own retainers' listings are matched directly, and NQ items always undercut HQ listings.");

      if (Plugin.Configuration.UndercutMode == UndercutMode.FixedAmount)
      {
        var amount = Plugin.Configuration.UndercutAmount;
        var amountW = ConfigWidgets.FitWidgetWidth(availW, labelW, "Gil", minWidth: 88f, maxWidth: 130f);
        if (ConfigWidgets.LabeledInt("Amount:", "##undercutAmountFixed", ref amount, amountW, suffix: "Gil", labelWidth: labelW))
        {
          Plugin.Configuration.UndercutAmount = Math.Clamp(amount, 1, int.MaxValue);
          SavePricing();
        }
        ConfigWidgets.Hint("How many gil to subtract from the competing listing price.");
      }

      if (Plugin.Configuration.UndercutMode == UndercutMode.Humanized)
      {
        var maxPinch = Plugin.Configuration.HumanizedMaxPinch;
        var pinchW = ConfigWidgets.FitWidgetWidth(availW, labelW, "Gil", minWidth: 64f, maxWidth: 150f);
        if (ConfigWidgets.LabeledSlider("Max Random Pinch:", "##humanizedMaxPinch", ref maxPinch, 1, 10, pinchW, suffix: "Gil", labelWidth: labelW))
        {
          Plugin.Configuration.HumanizedMaxPinch = maxPinch;
          SavePricing();
        }
        ConfigWidgets.Hint("Maximum random undercut (1 to this many gil) used when Humanized mode picks a random cut under the competing listing.");
      }

      var hq = Plugin.Configuration.HQ;
      if (ImGui.Checkbox("Use HQ price", ref hq))
      {
        Plugin.Configuration.HQ = hq;
        SavePricing();
      }
      ConfigWidgets.Hint("When enabled, HQ items compare only against HQ listings and HQ sale history (falling back to NQ sales plus your HQ premium if no HQ sales exist). Turn off to compare against the cheapest listing regardless of quality.");

      var enableMaxIncrease = Plugin.Configuration.EnableMaxPriceIncreaseCap;
      if (ImGui.Checkbox("Max Price Increase Cap", ref enableMaxIncrease))
      {
        Plugin.Configuration.EnableMaxPriceIncreaseCap = enableMaxIncrease;
        SavePricing();
      }
      ConfigWidgets.Hint("Caps how far a standing listing's price can rise during a single reprice pass so large jumps climb over multiple checks. Fresh bag listings still post at the full market price right away.");

      if (Plugin.Configuration.EnableMaxPriceIncreaseCap)
      {
        var maxIncrease = Plugin.Configuration.MaxPriceIncreasePercentage;
        var increaseW = ConfigWidgets.FitWidgetWidth(availW, labelW, "%", minWidth: 64f, maxWidth: 150f);
        if (ConfigWidgets.LabeledFloat("Max Price Increase:", "##maxPriceIncreasePercentage",
                                       ref maxIncrease, 10f, 200f, increaseW, "%.0f", "%", labelWidth: labelW))
        {
          Plugin.Configuration.MaxPriceIncreasePercentage = MathF.Round(maxIncrease);
          SavePricing();
        }
        ConfigWidgets.Hint("Maximum upward price step per reprice pass, as a percentage of your current listing price. For example, 50% lets a 10,000g listing climb to at most 15,000g per check.");
      }

      ImGui.Spacing();
      DrawWritePreviewBox(cfg);
    }
    CountingHouseUi.EndAutoCard();
  }

  private static void DrawWritePreviewBox(Configuration cfg)
  {
    const int anchor = 10_000;
    if (CountingHouseUi.BeginInsetBox("##WritePreview", estimatedHeight: cfg.EnableMaxPriceIncreaseCap ? 74f : 56f))
    {
      ImGui.TextDisabled("WRITE PREVIEW (10,000 GIL ANCHOR)");

      var clean = UndercutWrite.Apply(
        anchor,
        isOwnListing: false,
        crossQuality: false,
        new UndercutStyle(UndercutMode.CleanNumbers, 1, 1),
        UndercutWrite.PreviewDice);

      var summary = cfg.UndercutMode switch
      {
        UndercutMode.FixedAmount =>
          $"Writes {Math.Max(anchor - cfg.UndercutAmount, 1):N0}g (-{cfg.UndercutAmount:N0}g under anchor)",
        UndercutMode.GentlemansMatch =>
          $"Writes {anchor:N0}g (exact match with lowest listing)",
        UndercutMode.CleanNumbers =>
          $"Writes {clean:N0}g (rounded down to clean interval)",
        UndercutMode.Humanized =>
          $"Rolls {Math.Max(anchor - cfg.HumanizedMaxPinch, 1):N0}-{anchor - 1:N0}g undercut, {anchor:N0}g match, or {clean:N0}g clean",
        _ => $"Writes {anchor:N0}g",
      };
      ImGui.TextColored(ScroogeColors.Info, summary);

      if (cfg.EnableMaxPriceIncreaseCap)
      {
        var maxClimb = anchor + (int)MathF.Round(anchor * cfg.MaxPriceIncreasePercentage / 100f);
        ImGui.TextDisabled($"Upward reprice cap: max {maxClimb:N0}g (+{cfg.MaxPriceIncreasePercentage:0}%) per pass");
      }
      else
      {
        ImGui.TextDisabled("Own retainer listings match exactly; HQ anchors step below.");
      }
    }
    CountingHouseUi.EndInsetBox();
  }

  private static void DrawFloorsAndCommunityCard(Configuration cfg)
  {
    var uniOn = cfg.EnableUniversalis;
    var uniBadge = uniOn ? $"UNIVERSALIS · {cfg.UniversalisTrustDays}d" : "LOCAL ONLY";
    var uniColor = uniOn ? ScroogeColors.Earned : ScroogeColors.Muted;

    if (CountingHouseUi.BeginAutoCard("##CardFloors", 232f))
    {
      CountingHouseUi.DrawCardHeader("Price Floors & Community", uniBadge, uniColor);

      ImGui.Text("Price Floor Mode:");
      ConfigWidgets.Hint("Lowest legal market price for listing; below-floor items route to desynth, GC turn-in, or vendor instead. Vendor uses NPC sell value, while Doman Enclave uses 2x vendor value and keeps items in your bags for manual donation.");

      var floorIdx = Array.IndexOf(PriceFloorValues, Plugin.Configuration.PriceFloorMode);
      if (floorIdx < 0) floorIdx = 0;
      if (CountingHouseUi.DrawPillBar("PriceFloorMode", PriceFloorLabels, ref floorIdx))
      {
        Plugin.Configuration.PriceFloorMode = PriceFloorValues[floorIdx];
        if (Plugin.Configuration.PriceFloorMode == PriceFloorMode.DomanEnclave)
        {
          Plugin.Configuration.AutoVendorSellOnPriceCheckFail = false;
        }
        SavePricing();
      }

      ImGui.Spacing();
      var minPrice = Plugin.Configuration.MinimumListingPrice;
      var minLabelW = ConfigWidgets.LabelColumnWidth(0f, "Minimum Listing Price:");
      var minInputW = ConfigWidgets.FitWidgetWidth(ImGui.GetContentRegionAvail().X, minLabelW, "Gil", minWidth: 84f, maxWidth: 130f);
      if (ConfigWidgets.LabeledInt("Minimum Listing Price:", "##minimumListingPrice", ref minPrice, minInputW, suffix: "Gil"))
      {
        Plugin.Configuration.MinimumListingPrice = Math.Max(minPrice, 0);
        SavePricing();
      }
      ConfigWidgets.Hint("Your personal minimum price in gil; Scrooge enforces whichever is higher between this amount and the Price Floor Mode. Items priced below the floor are never marked up to list (set to 0 to disable).");

      var isDomanEnclave = Plugin.Configuration.PriceFloorMode == PriceFloorMode.DomanEnclave;
      if (isDomanEnclave) ImGui.BeginDisabled();
      var autoVendor = Plugin.Configuration.AutoVendorSellOnPriceCheckFail;
      if (ImGui.Checkbox("Auto vendor-sell items that fail price checks", ref autoVendor))
      {
        Plugin.Configuration.AutoVendorSellOnPriceCheckFail = autoVendor;
        SavePricing();
      }
      if (isDomanEnclave) ImGui.EndDisabled();
      ConfigWidgets.Hint("Automatically vendor-sells bag items that fall below your price floor instead of skipping them. Disabled under Doman Enclave mode so items stay in your bags; Always Vendor items still sell regardless.");

      if (isDomanEnclave)
      {
        ImGui.TextColored(ScroogeColors.Gold, "Held in bags for 2x Doman Enclave donation.");
      }

      ImGui.Spacing();
      ImGui.Separator();
      ImGui.Spacing();

      var enableUni = Plugin.Configuration.EnableUniversalis;
      if (ImGui.Checkbox("Use Universalis market data", ref enableUni))
      {
        Plugin.Configuration.EnableUniversalis = enableUni;
        SavePricing();
      }
      ConfigWidgets.Hint("Reads community market velocity and data-center sale prices from Universalis as a fallback when your own sale history is thin (nothing is uploaded). Your own local sales always take priority.");
      ImGui.TextDisabled(enableUni
        ? $"DC fallback active ({cfg.UniversalisTrustDays}d trust / {cfg.UniversalisCacheTtlHours}h cache)"
        : "Using local book and board evidence only.");
    }
    CountingHouseUi.EndAutoCard();
  }

  private void DrawThermostatCard(Configuration cfg, ConfigTelemetry telemetry)
  {
    if (CountingHouseUi.BeginAutoCard("##CardThermostat", 328f))
    {
      var activeRate = telemetry.MeasuredSealRate ?? cfg.SealToGilRate;
      CountingHouseUi.DrawCardHeader("Venture Token Thermostat", "S-CURVE", ScroogeColors.Gold);

      int? liveStock = null;
      var playerReady = false;
      try
      {
        playerReady = Plugin.Game.PlayerAvailable;
        if (playerReady) liveStock = Plugin.Game.VentureTokens;
      }
      catch { /* outside game */ }
      var isLive = playerReady && liveStock.HasValue;
      var stock = isLive ? liveStock : telemetry.BankedVentureTokens?.Tokens;
      var recordedAt = isLive ? null : telemetry.BankedVentureTokens?.Timestamp;

      DrawThermostatCurve(cfg, activeRate, stock, isLive, recordedAt);
      ImGui.Spacing();

      var curveFull = Plugin.Configuration.SealCurveFullBelow;
      var curveZero = Plugin.Configuration.SealCurveZeroAbove;
      var savedCenter = (curveFull + curveZero) / 2;
      var savedWidth = (curveZero - curveFull) / 2;
      var curveCenter = _draftCurveCenter ?? savedCenter;
      var curveWidth = _draftCurveWidth ?? savedWidth;

      var availW = ImGui.GetContentRegionAvail().X;
      var labelW = ConfigWidgets.LabelColumnWidth(
        138f,
        "Token sweet spot:",
        "A GC seal is worth:");
      var spacing = ImGui.GetStyle().ItemSpacing.X;
      var plusMinusW = ImGui.CalcTextSize("+/-").X + spacing * 2f;
      var hintW = ImGui.CalcTextSize("(?)").X + spacing;
      var eachSpotW = Math.Max(52f, Math.Min(88f, (availW - labelW - plusMinusW - hintW - 2f) * 0.5f));

      ImGui.BeginGroup();
      ImGui.Text("Token sweet spot:");
      ImGui.SameLine(labelW);
      ImGui.SetNextItemWidth(eachSpotW);
      if (ImGui.InputInt("##sealCurveCenter", ref curveCenter, 0, 0))
        _draftCurveCenter = curveCenter;
      var centerDone = ImGui.IsItemDeactivatedAfterEdit();
      ImGui.SameLine();
      ImGui.TextDisabled("+/-");
      ImGui.SameLine();
      ImGui.SetNextItemWidth(eachSpotW);
      if (ImGui.InputInt("##sealCurveWidth", ref curveWidth, 0, 0))
        _draftCurveWidth = curveWidth;
      var widthDone = ImGui.IsItemDeactivatedAfterEdit();
      ImGui.EndGroup();
      if (centerDone || widthDone)
      {
        var finalCenter = Math.Max(0, _draftCurveCenter ?? savedCenter);
        var finalWidth = Math.Clamp(_draftCurveWidth ?? savedWidth, 0, finalCenter);
        Plugin.Configuration.SealCurveFullBelow = finalCenter - finalWidth;
        Plugin.Configuration.SealCurveZeroAbove = finalCenter + finalWidth;
        Plugin.Configuration.Save();
        _draftCurveCenter = null;
        _draftCurveWidth = null;
      }
      ConfigWidgets.Hint("Target range for your venture token stock: GC seals score full value below the low end (and close calls involving GC turn-in tilt to turn-in automatically), half value at the midpoint, and zero above the top end.");

      var sealDisplay = SealRateDisplay.Describe(telemetry.MeasuredSealRate);
      if (sealDisplay.IsMeasured)
      {
        var earnedBorder = new Vector4(ScroogeColors.Earned.X, ScroogeColors.Earned.Y, ScroogeColors.Earned.Z, 0.45f);
        if (CountingHouseUi.BeginInsetBox("##MeasuredSealRate", estimatedHeight: 32f, borderOverride: earnedBorder))
        {
          ImGui.TextColored(ScroogeColors.Earned, sealDisplay.MeasuredText!);
          ConfigWidgets.Hint("Measured from your last 30 days of stamped venture returns (10+ ventures) and used to value Grand Company seals.");
        }
        CountingHouseUi.EndInsetBox();
      }
      else
      {
        var sealRate = Plugin.Configuration.SealToGilRate;
        var sealW = ConfigWidgets.FitWidgetWidth(availW, labelW, "Gil", minWidth: 84f, maxWidth: 120f);
        if (ConfigWidgets.LabeledInt("A GC seal is worth:", "##sealToGilRate", ref sealRate, sealW, 5, 25, suffix: "Gil", labelWidth: labelW) && sealRate >= 0)
        {
          Plugin.Configuration.SealToGilRate = sealRate;
          Plugin.Configuration.Save();
        }
        ConfigWidgets.Hint("Fallback gil value per Grand Company seal used until 10 stamped venture returns are recorded, after which Scrooge measures your real rate automatically.");
        ImGui.TextDisabled("Auto-calibrates once 10 stamped ventures are recorded.");
      }
    }
    CountingHouseUi.EndAutoCard();
  }

  private static void DrawThermostatCurve(Configuration cfg, int baseRate, int? stock, bool isLive, long? recordedAt)
  {
    var w = Math.Max(180f, ImGui.GetContentRegionAvail().X);
    const float h = 132f;
    var p = ImGui.GetCursorScreenPos();
    var dl = ImGui.GetWindowDrawList();

    dl.AddRectFilled(p, new Vector2(p.X + w, p.Y + h), ImGui.ColorConvertFloat4ToU32(ScroogeColors.SurfaceInset), 4f);
    dl.AddRect(p, new Vector2(p.X + w, p.Y + h), ImGui.ColorConvertFloat4ToU32(ScroogeColors.CardBorder), 4f);

    const float leftPad = 44f;
    const float rightPad = 12f;
    const float topPad = 12f;
    const float bottomPad = 24f;
    var x0 = p.X + leftPad;
    var x1 = p.X + w - rightPad;
    var y0 = p.Y + topPad;
    var y1 = p.Y + h - bottomPad;
    var plotW = Math.Max(40f, x1 - x0);
    var plotH = Math.Max(36f, y1 - y0);

    var fullBelow = Math.Max(0, cfg.SealCurveFullBelow);
    var zeroAbove = Math.Max(fullBelow, cfg.SealCurveZeroAbove);
    var baseMax = Math.Max(4000, zeroAbove + 500);
    var maxWithStock = stock is int s ? Math.Min(s + 400, Math.Max(baseMax, zeroAbove * 2 + 1000)) : baseMax;
    var maxX = ((Math.Max(baseMax, maxWithStock) + 499) / 500) * 500;

    float MapX(double val) => x0 + (float)(Math.Clamp(val / maxX, 0.0, 1.0) * plotW);
    float MapY(double factor) => y1 - (float)(Math.Clamp(factor, 0.0, 1.0) * plotH);

    // Shaded full-value and melt zones
    if (fullBelow > 0)
      dl.AddRectFilled(new Vector2(x0, y0), new Vector2(MapX(fullBelow), y1), ImGui.ColorConvertFloat4ToU32(ScroogeColors.CurveFullTint));
    if (zeroAbove < maxX)
      dl.AddRectFilled(new Vector2(MapX(zeroAbove), y0), new Vector2(x1, y1), ImGui.ColorConvertFloat4ToU32(ScroogeColors.CurveMeltTint));

    // Horizontal guides at 100%, 50%, 0%
    var gridU32 = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.07f));
    var mutedU32 = ImGui.ColorConvertFloat4ToU32(ScroogeColors.Muted);
    for (int g = 0; g <= 2; g++)
    {
      var frac = 1.0 - g * 0.5;
      var gy = MapY(frac);
      dl.AddLine(new Vector2(x0, gy), new Vector2(x1, gy), gridU32, 1f);
      var lbl = g == 0 ? "100%" : g == 1 ? "50%" : "0%";
      dl.AddText(new Vector2(p.X + 4f, gy - 6f), mutedU32, lbl);
    }

    // S-curve evaluated directly from SealRunway.CurveFactor
    const int steps = 56;
    var fillU32 = ImGui.ColorConvertFloat4ToU32(ScroogeColors.GoldFill);
    var goldU32 = ImGui.ColorConvertFloat4ToU32(ScroogeColors.Gold);
    var prevPt = new Vector2(MapX(0), MapY(SealRunway.CurveFactor(0, cfg.SealCurveFullBelow, cfg.SealCurveZeroAbove)));
    for (int i = 1; i <= steps; i++)
    {
      var xVal = (int)Math.Round(maxX * (i / (double)steps));
      var factor = SealRunway.CurveFactor(xVal, cfg.SealCurveFullBelow, cfg.SealCurveZeroAbove);
      var currPt = new Vector2(MapX(xVal), MapY(factor));
      dl.AddQuadFilled(prevPt, currPt, new Vector2(currPt.X, y1), new Vector2(prevPt.X, y1), fillU32);
      dl.AddLine(prevPt, currPt, goldU32, 2.2f);
      prevPt = currPt;
    }

    // Live or recorded stock dot
    if (stock is int curStock)
    {
      var clampedStock = Math.Clamp(curStock, 0, maxX);
      var eff = SealRunway.Effective(baseRate, curStock, cfg.SealCurveFullBelow, cfg.SealCurveZeroAbove);
      var sx = MapX(clampedStock);
      var sy = MapY(eff.Factor);
      var dropU32 = ImGui.ColorConvertFloat4ToU32(new Vector4(ScroogeColors.Gold.X, ScroogeColors.Gold.Y, ScroogeColors.Gold.Z, 0.30f));
      dl.AddLine(new Vector2(sx, sy), new Vector2(sx, y1), dropU32, 1f);
      dl.AddCircleFilled(new Vector2(sx, sy), 7.5f, fillU32);
      dl.AddCircleFilled(new Vector2(sx, sy), 4.2f, goldU32);
    }

    // X-axis tick labels
    var center = (fullBelow + zeroAbove) / 2;
    dl.AddText(new Vector2(x0, y1 + 4f), mutedU32, "0");
    if (center > 0 && center < maxX)
    {
      var midLbl = $"{center:N0} mid";
      var midW = ImGui.CalcTextSize(midLbl).X;
      var midX = MapX(center) - midW * 0.5f;
      if (midX > x0 + 20f && midX + midW < x1 - 44f)
        dl.AddText(new Vector2(midX, y1 + 4f), mutedU32, midLbl);
    }
    var maxLbl = $"{maxX:N0}";
    dl.AddText(new Vector2(x1 - ImGui.CalcTextSize(maxLbl).X, y1 + 4f), mutedU32, maxLbl);

    ImGui.Dummy(new Vector2(w, h));
    if (ImGui.IsItemHovered())
    {
      var mouse = ImGui.GetMousePos();
      var frac = Math.Clamp((mouse.X - x0) / plotW, 0f, 1f);
      var hoverStock = (int)Math.Round(frac * maxX);
      var hoverSeal = SealRunway.Effective(baseRate, hoverStock, cfg.SealCurveFullBelow, cfg.SealCurveZeroAbove);
      ImGui.SetTooltip($"{hoverStock:N0} tokens -> {hoverSeal.Factor * 100:0}% value (~{hoverSeal.EffectiveRate:0.0} gil/seal)");
    }

    // Readout line beneath plot
    if (stock is int cur)
    {
      var eff = SealRunway.Effective(baseRate, cur, cfg.SealCurveFullBelow, cfg.SealCurveZeroAbove);
      var col = eff.Factor >= 0.75 ? ScroogeColors.Earned
        : eff.Factor > 0.05 ? ScroogeColors.Gold
        : ScroogeColors.Lavender;
      var tag = isLive ? "Live stock"
        : recordedAt is long ts ? $"Last recorded ({OnMarket.RelativeAt(ts, Plugin.Clock.UnixSeconds())})"
        : "Last recorded";
      var scaleNote = cur > maxX ? " [off scale]" : "";
      ImGui.TextColored(col, $"{tag}: {cur:N0} tokens -> {eff.Factor * 100:0}% (~{eff.EffectiveRate:0.0} gil/seal){scaleNote}");
    }
    else
    {
      var midFactor = SealRunway.CurveFactor(center, cfg.SealCurveFullBelow, cfg.SealCurveZeroAbove);
      ImGui.TextDisabled($"Midpoint ({center:N0} tokens): seals score {midFactor * 100:0}% (~{baseRate * midFactor:0.0} gil/seal)");
    }
  }

  private static void DrawExitWeightsCard(Configuration cfg)
  {
    if (CountingHouseUi.BeginAutoCard("##CardExitWeights", 156f))
    {
      CountingHouseUi.DrawCardHeader("Exit Weights & Review Band", subtitle: "Scrooge weighs list, desynth, and turn-in, then picks the best exit.");

      const string skillupHover =
        "Gil value assigned to a desynth skill-up chance when comparing desynth against listing or GC turn-in. Set Red higher than Yellow if you prioritize rarer skill-up gains.";

      var dotLabelW = ConfigWidgets.LabelColumnWidth(146f, "Yellow skill-up worth:", "Red skill-up worth:");

      CountingHouseUi.DrawStatusDot(ScroogeColors.TagYellow);
      ImGui.SameLine(0, 6);
      var worthYellow = Plugin.Configuration.SkillupWorthYellow;
      var yellowW = ConfigWidgets.FitWidgetWidth(ImGui.GetContentRegionAvail().X, dotLabelW, "Gil", minWidth: 70f, maxWidth: 120f);
      if (ConfigWidgets.LabeledInt("Yellow skill-up worth:", "##skillupWorthYellow", ref worthYellow, yellowW, 0, 0, suffix: "Gil", labelWidth: dotLabelW))
      {
        Plugin.Configuration.SkillupWorthYellow = Math.Max(0, worthYellow);
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint(skillupHover);

      CountingHouseUi.DrawStatusDot(ScroogeColors.TagRed);
      ImGui.SameLine(0, 6);
      var worthRed = Plugin.Configuration.SkillupWorthRed;
      var redW = ConfigWidgets.FitWidgetWidth(ImGui.GetContentRegionAvail().X, dotLabelW, "Gil", minWidth: 70f, maxWidth: 120f);
      if (ConfigWidgets.LabeledInt("Red skill-up worth:", "##skillupWorthRed", ref worthRed, redW, 0, 0, suffix: "Gil", labelWidth: dotLabelW))
      {
        Plugin.Configuration.SkillupWorthRed = Math.Max(0, worthRed);
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint(skillupHover);

      var reviewBand = Plugin.Configuration.RoutingReviewBandPct;
      var bandLabelW = ConfigWidgets.LabelColumnWidth(160f, "Review close-call %:");
      var bandW = ConfigWidgets.FitWidgetWidth(ImGui.GetContentRegionAvail().X, bandLabelW, minWidth: 64f, maxWidth: 150f);
      if (ConfigWidgets.LabeledSlider("Review close-call %:", "##routingReviewBand", ref reviewBand, 0, 50, bandW, "%d%%", labelWidth: bandLabelW))
      {
        Plugin.Configuration.RoutingReviewBandPct = reviewBand;
        Plugin.Configuration.Save();
      }
      ConfigWidgets.Hint("Flags an item for Review when the top two exits score within this percentage of each other. Larger values send more close calls to Review.");

      CountingHouseUi.DrawHorizontalBar(reviewBand / 50f, ScroogeColors.Amber, height: 5f, rounding: 2.5f);
      ImGui.TextDisabled($"Top-2 exits within {reviewBand}% float to Review in amber.");
    }
    CountingHouseUi.EndAutoCard();
  }
}
