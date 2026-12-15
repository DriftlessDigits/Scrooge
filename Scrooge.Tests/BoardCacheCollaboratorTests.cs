using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Scrooge.Tests;

public class BoardCacheCollaboratorTests
{
  private static string BoardDir()
    => Path.Combine(OrderRuleTests.PluginSourceDir(), "Board");

  [Fact]
  public void BoardCache_DelegatesToThreeCollaborators_AndPreservesFacadeSurface()
  {
    var dir = BoardDir();
    var facadePath = Path.Combine(dir, "BoardCache.cs");
    var bagPath = Path.Combine(dir, "BagRouterService.cs");
    var listedPath = Path.Combine(dir, "ListedLaneService.cs");
    var veilPath = Path.Combine(dir, "VeilIconCache.cs");

    Assert.True(File.Exists(bagPath), "Expected Scrooge/Board/BagRouterService.cs to exist.");
    Assert.True(File.Exists(listedPath), "Expected Scrooge/Board/ListedLaneService.cs to exist.");
    Assert.True(File.Exists(veilPath), "Expected Scrooge/Board/VeilIconCache.cs to exist.");

    var facade = File.ReadAllText(facadePath);
    var bag = File.ReadAllText(bagPath);
    var listed = File.ReadAllText(listedPath);
    var veil = File.ReadAllText(veilPath);

    Assert.Contains("namespace Scrooge.Board;", bag);
    Assert.Contains("internal sealed class BagRouterService", bag);
    Assert.Contains("namespace Scrooge.Board;", listed);
    Assert.Contains("internal sealed class ListedLaneService", listed);
    Assert.Contains("namespace Scrooge.Board;", veil);
    Assert.Contains("internal sealed class VeilIconCache", veil);

    // Facade preserves types, events, static methods, properties, and instance methods.
    string[] preserved =
    [
      "internal readonly record struct ListedFacts(",
      "internal sealed class FrontDoorRow",
      "internal readonly record struct BannedIconSets(",
      "internal event System.Action? Rescanned;",
      "internal event System.Action? ListingsRefreshed;",
      "internal event System.Action? HeldFlagsRefreshed;",
      "internal static BannedIconSets BannedIcons()",
      "EvaluateBanked(",
      "internal static int VendorPriceOf(",
      "internal static bool IsDesynthableEquipment(",
      "internal IReadOnlyList<RoutedItem> Items =>",
      "internal IReadOnlyList<ListedLine> Listed =>",
      "internal IReadOnlyList<ListableItem> BellGateRows =>",
      "internal IReadOnlyList<FrontDoorRow> FrontDoorRows =>",
      "internal IReadOnlyList<StandingFlag> HeldFlags =>",
      "internal IReadOnlySet<BellVariant> RouterJurisdiction =>",
      "internal IReadOnlyDictionary<(uint ItemId, bool IsHq), long> ReconBankTimes =>",
      "internal int CofferCount =>",
      "internal int? VentureStock =>",
      "internal SealRate SealRate =>",
      "internal bool SealRateMeasured =>",
      "internal int SkillupYellow =>",
      "internal int SkillupRed =>",
      "internal MeltPriorTable MeltPriors =>",
      "internal long LastFullScanAt =>",
      "internal bool HasRetainerScan =>",
      "internal long ReconLastBankedAt =>",
      "internal int ReconBankedCount =>",
      "internal int ListedNow =>",
      "internal int EvidenceStamp =>",
      "internal PastRuling? PastRulingFor(",
      "internal ReviewMarketInfo ReviewMarketSummary(",
      "internal (int Attempts, long Average) MeltRollupSummary(",
      "internal (HashSet<int> Included, HashSet<int> Vendor) InventoryVeilIcons(",
      "internal bool UniversalisLanded()",
      "internal (int Price, long Timestamp, int? SoldAfterDays)? LastSaleFor(",
      "internal ListedFacts? ListedFactsFor(",
      "internal DoubtBranch? ListedDoubtFor(",
      "internal long? RelistPreview(",
      "internal ExitDoors ListedDoors(",
      "internal MeltGrade ListedMeltGrade(",
      "internal long?[] ListedRowScores(",
      "internal void RefreshAll()",
      "internal void RefreshListings()",
      "internal void ApplyScopeFilter()",
      "internal void ClearPlayerOverrides()",
      "internal void ConsumePullIntent(",
      "internal void Refresh()",
      "internal void RefreshHeldFlags()",
    ];

    foreach (var member in preserved)
      Assert.Contains(member, facade);

    // Facade delegates instead of reading storage or scanning bags directly.
    Assert.DoesNotContain("GilStorage.", facade);
    Assert.DoesNotContain("BagRouting.", facade);
    Assert.DoesNotContain("RoutingInputService.", facade);
  }

  private static string ExtractMethodBody(string source, string signaturePattern)
  {
    var sigMatch = Regex.Match(source, signaturePattern);
    Assert.True(sigMatch.Success, $"Expected method matching '{signaturePattern}'.");

    var openBrace = source.IndexOf('{', sigMatch.Index + sigMatch.Length - 1);
    Assert.True(openBrace >= 0, $"Expected opening brace for '{signaturePattern}'.");

    var depth = 0;
    for (var i = openBrace; i < source.Length; i++)
    {
      var c = source[i];
      if (c == '{') depth++;
      else if (c == '}')
      {
        depth--;
        if (depth == 0)
          return source[(openBrace + 1)..i];
      }
    }

    throw new InvalidOperationException($"Unclosed brace for '{signaturePattern}'.");
  }

  [Fact]
  public void WarmReviewCaches_OnlyWarmsMeltRollupSummary_NeverCallsEvaluateBanked()
  {
    var listedPath = Path.Combine(BoardDir(), "ListedLaneService.cs");
    Assert.True(File.Exists(listedPath), "Expected Scrooge/Board/ListedLaneService.cs to exist.");
    var listed = File.ReadAllText(listedPath);

    var body = ExtractMethodBody(listed, @"internal\s+void\s+WarmReviewCaches\s*\([^)]*\)\s*\{");
    Assert.Contains("MeltRollupSummary(", body);
    Assert.DoesNotContain("EvaluateBanked", body);

    // Full-body scan ensures nested try blocks never truncate before trailing calls.
    var refreshListingsBody = ExtractMethodBody(listed, @"internal\s+void\s+RefreshListings\s*\([^)]*\)\s*\{");
    Assert.Contains("WarmReviewCaches(", refreshListingsBody);
    Assert.DoesNotContain("EvaluateBanked", refreshListingsBody);

    var refreshHeldBody = ExtractMethodBody(listed, @"internal\s+void\s+RefreshHeldFlags\s*\([^)]*\)\s*\{");
    Assert.Contains("WarmReviewCaches(", refreshHeldBody);
    Assert.DoesNotContain("EvaluateBanked", refreshHeldBody);
  }

  [Fact]
  public void BoardCache_PreservesExactEventSequencing_AndEvidenceStampOrder()
  {
    var facadePath = Path.Combine(BoardDir(), "BoardCache.cs");
    var facade = File.ReadAllText(facadePath);

    var refreshBody = ExtractMethodBody(facade, @"internal\s+void\s+Refresh\s*\(\s*\)\s*\{");
    var stampIdx = refreshBody.IndexOf("_evidenceStamp++;", StringComparison.Ordinal);
    var rescannedIdx = refreshBody.IndexOf("Rescanned?.Invoke();", StringComparison.Ordinal);
    var scanIdx = refreshBody.IndexOf("ScanAndRoute(", StringComparison.Ordinal);
    Assert.True(stampIdx >= 0, "Refresh() must increment _evidenceStamp.");
    Assert.True(rescannedIdx > stampIdx, "Refresh() must raise Rescanned after incrementing _evidenceStamp.");
    Assert.True(scanIdx > rescannedIdx, "Refresh() must raise Rescanned BEFORE scanning bags.");

    var listingsBody = ExtractMethodBody(facade, @"internal\s+void\s+RefreshListings\s*\(\s*\)\s*\{");
    Assert.EndsWith("ListingsRefreshed?.Invoke();", listingsBody.TrimEnd(), StringComparison.Ordinal);

    var heldBody = ExtractMethodBody(facade, @"internal\s+void\s+RefreshHeldFlags\s*\(\s*\)\s*\{");
    Assert.EndsWith("HeldFlagsRefreshed?.Invoke();", heldBody.TrimEnd(), StringComparison.Ordinal);
  }

  [Fact]
  public void VeilIconCache_ResolvesLiveAlwaysVendorConfig_AndSeparatesBannedCache()
  {
    var veilPath = Path.Combine(BoardDir(), "VeilIconCache.cs");
    var veil = File.ReadAllText(veilPath);

    var veilBody = ExtractMethodBody(veil, @"internal\s+\(HashSet<int>\s+Included,\s+HashSet<int>\s+Vendor\)\s+InventoryVeilIcons\s*\([^)]*\)\s*\{");
    Assert.Contains("vendorConfig.Contains(ItemVariant.Encode(row.ItemId, row.IsHq))", veilBody);
    Assert.DoesNotContain("row.IsAlwaysVendor", veilBody);
  }
}
