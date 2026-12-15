using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Pins the fresh-install configuration defaults while proving legacy saved
/// <c>Scrooge.json</c> payloads keep every explicit setting untouched.
/// </summary>
public class FreshConfigDefaultsTests
{
  private static readonly JsonSerializerSettings DalamudLike = new()
  {
    TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
    TypeNameHandling = TypeNameHandling.Objects,
  };

  private sealed class PersistedConfigMirror
  {
    private UndercutMode _undercutMode = FreshConfigDefaults.UndercutMode;

    public UndercutMode UndercutMode
    {
      get => _undercutMode;
      set => _undercutMode = LegacyUndercutMode.Fold(value);
    }

    public PriceFloorMode PriceFloorMode { get; set; } = FreshConfigDefaults.PriceFloorMode;
    public int MinimumListingPrice { get; set; } = FreshConfigDefaults.MinimumListingPrice;
    public bool EnableJitter { get; set; } = FreshConfigDefaults.EnableJitter;
    public int GetMBPricesDelayMS { get; set; } = FreshConfigDefaults.GetMbPricesDelayMs;
    public bool ShowErrorsInChat { get; set; } = FreshConfigDefaults.ShowErrorsInChat;
    public bool ShowPriceAdjustmentsMessages { get; set; } = FreshConfigDefaults.ShowPriceAdjustmentsMessages;
    public bool ShowRetainerNames { get; set; } = FreshConfigDefaults.ShowRetainerNames;
    public int SealToGilRate { get; set; } = FreshConfigDefaults.SealToGilRate;
    public long GoalTotalGil { get; set; } = 0;
    public HashSet<uint> BannedItemIds { get; set; } = [];
    public HashSet<uint> AlwaysVendorItemIds { get; set; } = [];
  }

  private static string RepoRoot()
  {
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Scrooge", "Configuration.cs")))
      dir = dir.Parent;
    Assert.NotNull(dir);
    return dir!.FullName;
  }

  [Fact]
  public void FreshDefaults_MatchRulingTwoValues()
  {
    Assert.Equal(PriceFloorMode.Vendor, FreshConfigDefaults.PriceFloorMode);
    Assert.Equal(75, FreshConfigDefaults.MinimumListingPrice);
    Assert.Equal(UndercutMode.Humanized, FreshConfigDefaults.UndercutMode);
    Assert.Equal(3000, FreshConfigDefaults.GetMbPricesDelayMs);
    Assert.True(FreshConfigDefaults.EnableJitter);
    Assert.False(FreshConfigDefaults.ShowPriceAdjustmentsMessages);
    Assert.False(FreshConfigDefaults.ShowRetainerNames);
    Assert.True(FreshConfigDefaults.ShowErrorsInChat);
    Assert.Equal(8, FreshConfigDefaults.SealToGilRate);
  }

  [Fact]
  public void FreshConfig_StartsWithFreshDefaults()
  {
    var cfg = new PersistedConfigMirror();

    Assert.Equal(PriceFloorMode.Vendor, cfg.PriceFloorMode);
    Assert.Equal(75, cfg.MinimumListingPrice);
    Assert.Equal(UndercutMode.Humanized, cfg.UndercutMode);
    Assert.Equal(3000, cfg.GetMBPricesDelayMS);
    Assert.True(cfg.EnableJitter);
    Assert.False(cfg.ShowPriceAdjustmentsMessages);
    Assert.False(cfg.ShowRetainerNames);
    Assert.True(cfg.ShowErrorsInChat);
    Assert.Equal(8, cfg.SealToGilRate);
  }

  [Fact]
  public void LegacyJson_PreservesSavedValuesUntouched()
  {
    var typeTag = $"{typeof(PersistedConfigMirror).FullName}, {typeof(PersistedConfigMirror).Assembly.GetName().Name}";
    var legacyJson = $$"""
    {
      "$type": "{{typeTag}}",
      "PriceFloorMode": 0,
      "MinimumListingPrice": 0,
      "UndercutMode": 0,
      "GetMBPricesDelayMS": 5000,
      "EnableJitter": false,
      "ShowPriceAdjustmentsMessages": true,
      "ShowRetainerNames": true,
      "ShowErrorsInChat": false,
      "SealToGilRate": 10,
      "GoalTotalGil": 25000000,
      "BannedItemIds": [ 4856 ],
      "AlwaysVendorItemIds": [ 1004856 ]
    }
    """;

    var loaded = JsonConvert.DeserializeObject<PersistedConfigMirror>(legacyJson, DalamudLike);

    Assert.NotNull(loaded);
    Assert.Equal(PriceFloorMode.None, loaded!.PriceFloorMode);
    Assert.Equal(0, loaded.MinimumListingPrice);
    Assert.Equal(UndercutMode.FixedAmount, loaded.UndercutMode);
    Assert.Equal(5000, loaded.GetMBPricesDelayMS);
    Assert.False(loaded.EnableJitter);
    Assert.True(loaded.ShowPriceAdjustmentsMessages);
    Assert.True(loaded.ShowRetainerNames);
    Assert.False(loaded.ShowErrorsInChat);
    Assert.Equal(10, loaded.SealToGilRate);
    Assert.Equal(25_000_000, loaded.GoalTotalGil);
    Assert.Contains(4856u, loaded.BannedItemIds);
    Assert.Contains(1004856u, loaded.AlwaysVendorItemIds);
  }

  [Fact]
  public void ConfigurationSource_InitializesFreshDefaultsFromSharedConstants()
  {
    var root = RepoRoot();
    var cfgText = File.ReadAllText(Path.Combine(root, "Scrooge", "Configuration.cs"));

    Assert.Matches(@"private\s+UndercutMode\s+_undercutMode\s*=\s*FreshConfigDefaults\.UndercutMode\s*;", cfgText);
    Assert.Matches(@"public\s+PriceFloorMode\s+PriceFloorMode\s*\{\s*get;\s*set;\s*\}\s*=\s*FreshConfigDefaults\.PriceFloorMode\s*;", cfgText);
    Assert.Matches(@"public\s+int\s+MinimumListingPrice\s*\{\s*get;\s*set;\s*\}\s*=\s*FreshConfigDefaults\.MinimumListingPrice\s*;", cfgText);
    Assert.Matches(@"public\s+bool\s+EnableJitter\s*\{\s*get;\s*set;\s*\}\s*=\s*FreshConfigDefaults\.EnableJitter\s*;", cfgText);
    Assert.Matches(@"public\s+int\s+GetMBPricesDelayMS\s*\{\s*get;\s*set;\s*\}\s*=\s*FreshConfigDefaults\.GetMbPricesDelayMs\s*;", cfgText);
    Assert.Matches(@"public\s+bool\s+ShowErrorsInChat\s*\{\s*get;\s*set;\s*\}\s*=\s*FreshConfigDefaults\.ShowErrorsInChat\s*;", cfgText);
    Assert.Matches(@"public\s+bool\s+ShowPriceAdjustmentsMessages\s*\{\s*get;\s*set;\s*\}\s*=\s*FreshConfigDefaults\.ShowPriceAdjustmentsMessages\s*;", cfgText);
    Assert.Matches(@"public\s+bool\s+ShowRetainerNames\s*\{\s*get;\s*set;\s*\}\s*=\s*FreshConfigDefaults\.ShowRetainerNames\s*;", cfgText);
    Assert.Matches(@"public\s+int\s+SealToGilRate\s*\{\s*get;\s*set;\s*\}\s*=\s*FreshConfigDefaults\.SealToGilRate\s*;", cfgText);

    // RoutingConfig keeps PriceFloorMode.None / 0 so pure RoutingRulesTests stay unchanged.
    var routingCfg = new RoutingConfig();
    Assert.Equal(PriceFloorMode.None, routingCfg.FloorMode);
    Assert.Equal(0, routingCfg.MinimumListingPrice);
  }
}
