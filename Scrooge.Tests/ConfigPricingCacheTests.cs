using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Contract inspection over <c>ConfigWindow*.cs</c> and <c>LivePricingSettings.cs</c>:
/// ensures every pricing knob stays wired to <c>SavePricing()</c> across the 4-tab reorganization,
/// inert <c>Undercut Self</c> stays out of the UI, and the collapsed <c>Advanced</c> fold and
/// measured seal-rate gate are intact.
/// </summary>
public class ConfigPricingCacheTests
{
  private static string PluginSourceDir()
  {
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
    {
      if (File.Exists(Path.Combine(dir.FullName, "Scrooge.sln"))
          && File.Exists(Path.Combine(dir.FullName, "Scrooge", "Scrooge.csproj")))
        return Path.Combine(dir.FullName, "Scrooge");
    }
    throw new DirectoryNotFoundException(
      $"Could not locate Scrooge/ above {AppContext.BaseDirectory}.");
  }

  private static string ReadSource(string relativePath)
    => File.ReadAllText(Path.Combine(PluginSourceDir(), relativePath));

  private static string ReadConfigWindowSources()
  {
    var windowsDir = Path.Combine(PluginSourceDir(), "Windows");
    var files = Directory.EnumerateFiles(windowsDir, "ConfigWindow*.cs", SearchOption.TopDirectoryOnly)
      .OrderBy(path => string.Equals(Path.GetFileName(path), "ConfigWindow.cs", StringComparison.Ordinal) ? 0 : 1)
      .ThenBy(Path.GetFileName, StringComparer.Ordinal);
    return string.Join("\n", files.Select(File.ReadAllText));
  }

  /// <summary>
  /// Discovers every <c>Configuration</c> property read by <c>LivePricingSettings.Read</c>
  /// (directly via <c>cfg.Prop</c> or indirectly via <c>LaneHalfLife.Resolve</c>).
  /// </summary>
  private static HashSet<string> LivePricingConfigProperties()
  {
    var props = new HashSet<string>(StringComparer.Ordinal);

    var livePricing = ReadSource("LivePricingSettings.cs");
    foreach (Match m in Regex.Matches(livePricing, @"\bcfg\.([A-Z]\w*)\b"))
      props.Add(m.Groups[1].Value);

    var halfLife = ReadSource("LaneHalfLife.cs");
    foreach (Match m in Regex.Matches(halfLife, @"\bPlugin\.Configuration\.([A-Z]\w*)\b"))
      props.Add(m.Groups[1].Value);

    return props;
  }

  /// <summary>
  /// Finds the innermost enclosing brace block around <paramref name="index"/> that contains
  /// a persistence call (<c>SavePricing()</c> or <c>Plugin.Configuration.Save()</c>).
  /// </summary>
  private static string EnclosingSaveBlock(string source, int index)
  {
    var searchFrom = index;
    while (true)
    {
      var open = FindEnclosingOpenBrace(source, searchFrom);
      if (open < 0) return string.Empty;
      var close = FindMatchingCloseBrace(source, open);
      if (close < 0) return string.Empty;

      var block = source[open..(close + 1)];
      if (block.Contains("SavePricing();", StringComparison.Ordinal)
          || block.Contains("Plugin.Configuration.Save();", StringComparison.Ordinal))
        return block;

      searchFrom = open;
    }
  }

  private static int FindEnclosingOpenBrace(string source, int index)
  {
    var depth = 0;
    for (var i = index - 1; i >= 0; i--)
    {
      if (source[i] == '}') depth++;
      else if (source[i] == '{')
      {
        if (depth == 0) return i;
        depth--;
      }
    }
    return -1;
  }

  private static int FindMatchingCloseBrace(string source, int openBraceIndex)
  {
    var depth = 0;
    for (var i = openBraceIndex; i < source.Length; i++)
    {
      if (source[i] == '{') depth++;
      else if (source[i] == '}')
      {
        depth--;
        if (depth == 0) return i;
      }
    }
    return -1;
  }

  private static void AssertEverySetterCallsSavePricing(string source, string propertyName)
  {
    var matches = Regex.Matches(
      source,
      $@"Plugin\.Configuration\.{Regex.Escape(propertyName)}\s*=(?!=)");

    Assert.True(matches.Count > 0,
      $"Expected ConfigWindow sources to expose and assign Plugin.Configuration.{propertyName}.");

    foreach (Match match in matches)
    {
      var block = EnclosingSaveBlock(source, match.Index);
      Assert.True(block.Contains("SavePricing();", StringComparison.Ordinal),
        $"Assignment to Plugin.Configuration.{propertyName} must call SavePricing() to invalidate cached prices.");
      Assert.False(block.Contains("Plugin.Configuration.Save();", StringComparison.Ordinal),
        $"Assignment to Plugin.Configuration.{propertyName} must not call plain Plugin.Configuration.Save().");
    }
  }

  [Fact]
  public void EveryExposedLivePricingKnob_InvokesSavePricing()
  {
    var pricingProps = LivePricingConfigProperties();
    Assert.NotEmpty(pricingProps);
    Assert.True(pricingProps.Remove("UndercutSelf"),
      "UndercutSelf is expected in LivePricingSettings until board feed cleanup, and stays omitted from ConfigWindow UI.");

    var configWindow = ReadConfigWindowSources();
    foreach (var prop in pricingProps.OrderBy(p => p, StringComparer.Ordinal))
      AssertEverySetterCallsSavePricing(configWindow, prop);
  }

  [Fact]
  public void UniversalisPricingKnobs_InvokeSavePricing()
  {
    var configWindow = ReadConfigWindowSources();

    AssertEverySetterCallsSavePricing(configWindow, "EnableUniversalis");
    AssertEverySetterCallsSavePricing(configWindow, "UniversalisTrustDays");
    AssertEverySetterCallsSavePricing(configWindow, "UniversalisCacheTtlHours");
  }

  [Fact]
  public void UndercutSelf_IsAbsentFromConfigWindow()
  {
    var configWindow = ReadConfigWindowSources();

    Assert.DoesNotContain("Undercut Self", configWindow, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("UndercutSelf", configWindow, StringComparison.Ordinal);
  }

  [Fact]
  public void ConfigWindow_HasFourTabs_AndCollapsedAdvancedSection()
  {
    var configWindow = ReadConfigWindowSources();

    var tabs = Regex.Matches(configWindow, @"ImGui\.BeginTabItem\(\s*""([^""]+)""\s*\)")
      .Select(m => m.Groups[1].Value)
      .ToList();

    Assert.Equal(
      ["Pricing & Routing", "Rounds & Retainers", "Item Rules", "General"],
      tabs);

    Assert.Contains("ImGui.CollapsingHeader(\"Advanced\")", configWindow, StringComparison.Ordinal);
    Assert.DoesNotContain("DefaultOpen", configWindow, StringComparison.Ordinal);
    Assert.Contains("SealRateDisplay.Describe", configWindow, StringComparison.Ordinal);
  }

  [Fact]
  public void ResetDatabase_InvalidatesVentureReturnsCache()
  {
    var configWindow = ReadConfigWindowSources();
    var resetMatch = Regex.Match(configWindow, @"GilStorage\.ResetDatabase\(\);");
    Assert.True(resetMatch.Success);

    var open = FindEnclosingOpenBrace(configWindow, resetMatch.Index);
    var close = FindMatchingCloseBrace(configWindow, open);
    var block = configWindow[open..(close + 1)];

    Assert.Contains("VentureReturns.InvalidateCache();", block, StringComparison.Ordinal);
  }
}
