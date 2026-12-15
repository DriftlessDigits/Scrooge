using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Scrooge.Windows;

namespace Scrooge;

/// <summary>A high-value new listing surfaced in the Round Summary's Worth a look section.</summary>
internal sealed record BigTicketListing(string ItemName, long Price, uint ItemId = 0, bool IsHq = false);

/// <summary>A crasher-stepped or empty-board item surfaced in the Round Summary's Worth a look section.</summary>
internal sealed record UnusualBoardItem(string ItemName, long Price, string Detail, uint ItemId = 0, bool IsHq = false);

/// <summary>
/// Pure end-of-Round digest summarizing market volume/gil, cash/materials/seals,
/// and notable exceptions ("Worth a look") for both Run Log and Rounds.
/// </summary>
internal sealed record RoundSummaryData(
  int ListedCount,
  long ListedGil,
  int RepricedCount,
  int HeldCount,
  int KeptCount,
  long CheckedGil,
  int VendorCount,
  long VendorGil,
  int DesynthCount,
  long DesynthMatsGil,
  int CofferCount,
  int GcCount,
  long GcSeals,
  IReadOnlyList<string> RollupLines,
  IReadOnlyList<BigTicketListing> BigTickets,
  IReadOnlyList<string> KeptBelowFloor,
  IReadOnlyList<UnusualBoardItem> UnusualBoards,
  string? UnusualBoardNote,
  IReadOnlyList<string> CofferPulls)
{
  /// <summary>True when at least one Worth a look highlight is present.</summary>
  internal bool HasWorthALook =>
    BigTickets.Count > 0
    || UnusualBoards.Count > 0
    || !string.IsNullOrEmpty(UnusualBoardNote)
    || CofferPulls.Count > 0;

  /// <summary>True when either the rollup or Worth a look has anything to display.</summary>
  internal bool HasContent => RollupLines.Count > 0 || HasWorthALook;
}

/// <summary>
/// Builds a compact <see cref="RoundSummaryData"/> digest from a Run Log transcript.
/// Pure and Dalamud-free (linked into the test project).
/// </summary>
internal static partial class RoundSummary
{
  internal const long BigTicketThreshold = 10_000;
  internal const int MaxBigTickets = 5;

  private enum ChapterKind
  {
    None,
    Listings,
    RetainerListings,
    Coffers,
    Desynth,
    RetainerUpdates,
    GcTurnIn,
  }

  [GeneratedRegex(@"^(?<gil>[\d,]+)\s+gil\s+put\s+on\s+market\s+this\s+run$", RegexOptions.CultureInvariant)]
  private static partial Regex PutOnMarketGil();

  [GeneratedRegex(@"^(?<gil>[\d,]+)\s+gil\s+on\s+market\s+\(checked\)$", RegexOptions.CultureInvariant)]
  private static partial Regex CheckedMarketGil();

  [GeneratedRegex(@"^(?<n>\d+)\s+vendor-sold\s+for\s+(?<gil>[\d,]+)\s+gil$", RegexOptions.CultureInvariant)]
  private static partial Regex VendorSoldSummary();

  [GeneratedRegex(@"^Vendor:\s+Sold\s+\d+\s+for\s+(?<gil>[\d,]+)\b", RegexOptions.CultureInvariant)]
  private static partial Regex VendorSoldRow();

  [GeneratedRegex(@"^(?<n>\d+)\s+desynthed$", RegexOptions.CultureInvariant)]
  private static partial Regex DesynthedHeadline();

  [GeneratedRegex(@"^~?(?<gil>[\d,]+)\s+gil\s+in\s+materials\b", RegexOptions.CultureInvariant)]
  private static partial Regex MaterialsValueSummary();

  [GeneratedRegex(@"^(?<n>\d+)\s+coffers?\s+opened$", RegexOptions.CultureInvariant)]
  private static partial Regex CoffersOpenedHeadline();

  [GeneratedRegex(@"^(?<n>\d+)\s+coffers?\s*(?:->|\u2192)", RegexOptions.CultureInvariant)]
  private static partial Regex CoffersArrowSummary();

  [GeneratedRegex(@"^(?<n>\d+)\s+turned\s+in$", RegexOptions.CultureInvariant)]
  private static partial Regex TurnedInHeadline();

  [GeneratedRegex(@"^(?<n>[\d,]+)\s+seals(?:\s+earned)?$", RegexOptions.CultureInvariant)]
  private static partial Regex SealsSummary();

  [GeneratedRegex(@"(?:^\+|turned\s+in\s+for\s+)(?<n>[\d,]+)\s+seals\b", RegexOptions.CultureInvariant)]
  private static partial Regex TurnedInSealsRow();

  [GeneratedRegex(@"^List:\s+Posted\s+at\s+(?<price>[\d,]+)\b", RegexOptions.CultureInvariant)]
  private static partial Regex ListPostedPrice();

  [GeneratedRegex(@"^Reprice:\s+From\s+[\d,]+\s+to\s+(?<price>[\d,]+)\b", RegexOptions.CultureInvariant)]
  private static partial Regex RepriceToPrice();

  [GeneratedRegex(@"^Held:\s+(?<price>[\d,]+)\s+stands\b", RegexOptions.CultureInvariant)]
  private static partial Regex HeldStandsPrice();

  [GeneratedRegex(@"\bFront\s+(?<n>\d+)\s+are\s+low\s+balls?\b", RegexOptions.CultureInvariant)]
  private static partial Regex FrontLowBalls();

  [GeneratedRegex(@"\bThe\s+one\s+in\s+front\s+is\s+a\s+low\s+ball\b", RegexOptions.CultureInvariant)]
  private static partial Regex SingleFrontLowBall();

  [GeneratedRegex(@"^(?<n>\d+)\s+items?\s+stepped\s+past\s+crashers$", RegexOptions.CultureInvariant)]
  private static partial Regex CrashersSummary();

  [GeneratedRegex(@"^(?<n>\d+)\s+empty\s+boards?\s+repriced$", RegexOptions.CultureInvariant)]
  private static partial Regex EmptyBoardsRepricedSummary();

  [GeneratedRegex(@"^(?<n>\d+)\s+empty\s+boards?\s+listed$", RegexOptions.CultureInvariant)]
  private static partial Regex EmptyBoardsListedSummary();

  [GeneratedRegex(@"^unlocked\s+(?:(?<q>\d+)x\s+)?from\s+a\s+Venture\s+Coffer\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
  private static partial Regex SingleCofferYield();

  [GeneratedRegex(@"^(?:(?<q>\d+)x\s+)?(?<name>.+)$", RegexOptions.CultureInvariant)]
  private static partial Regex MultiCofferToken();

  /// <summary>Splits a Run Log item name into its base Lumina name and whether it carried a trailing HQ marker.</summary>
  internal static (string BaseName, bool IsHq) ParseVoiceName(string voiceName)
  {
    var trimmed = (voiceName ?? "").Trim();
    if (trimmed.EndsWith(" HQ", StringComparison.Ordinal))
      return (trimmed[..^3].TrimEnd(), true);
    if (trimmed.EndsWith("\uE03C", StringComparison.Ordinal))
      return (trimmed[..^1].TrimEnd(), true);
    return (trimmed, false);
  }

  /// <summary>Computes the end-of-Round summary digest across <paramref name="entries"/>.</summary>
  internal static RoundSummaryData Build(IEnumerable<ILogItem> entries)
  {
    int listedCount = 0, repricedCount = 0, heldCount = 0;
    long listedGil = 0, checkedGil = 0;
    int vendorCount = 0, desynthCount = 0, cofferCount = 0, gcCount = 0;
    long vendorGil = 0, desynthMatsGil = 0, gcSeals = 0;
    int crashersStepped = 0, emptyRepriced = 0, emptyListed = 0;

    var bigTickets = new List<BigTicketListing>();
    var unusualBoards = new List<UnusualBoardItem>();
    var keptCandidates = new List<(string ItemName, string Retainer)>();
    var cofferPullOrder = new List<string>();
    var cofferPullQty = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    var sawYieldNotDetected = false;

    var chapter = ChapterKind.None;
    var activeRetainer = "";
    var justEnded = false;

    var sawListedHeadline = false;
    int chListedSum = 0, chListedRows = 0;
    int chVendorSumCount = 0, chVendorRowCount = 0;
    long chVendorSumGil = 0, chVendorRowGil = 0;
    int chDesynthSumCount = 0, chDesynthRowCount = 0;
    long chDesynthMatsGil = 0, chYieldValue = 0;
    int chCofferOpenedCount = 0, chCofferArrowCount = 0;
    int chGcSumCount = 0, chGcRowCount = 0;
    long chGcSumSeals = 0, chGcRowSeals = 0;
    int chCrasherSum = 0, chCrasherRows = 0;
    int chEmptyRepricedSum = 0, chEmptyListedSum = 0, chEmptyRows = 0;

    void FlushChapter()
    {
      listedCount += sawListedHeadline
        ? chListedSum
        : (chapter == ChapterKind.RetainerListings ? chListedRows : 0);

      if (chVendorSumCount > 0)
      {
        vendorCount += chVendorSumCount;
        vendorGil += chVendorSumGil;
      }
      else
      {
        vendorCount += chVendorRowCount;
        vendorGil += chVendorRowGil;
      }

      desynthCount += chDesynthSumCount > 0 ? chDesynthSumCount : chDesynthRowCount;
      desynthMatsGil += chDesynthMatsGil > 0 ? chDesynthMatsGil : chYieldValue;
      cofferCount += chCofferOpenedCount > 0 ? chCofferOpenedCount : chCofferArrowCount;
      gcCount += chGcSumCount > 0 ? chGcSumCount : chGcRowCount;
      gcSeals += chGcSumSeals > 0 ? chGcSumSeals : chGcRowSeals;
      crashersStepped += chCrasherSum > 0 ? chCrasherSum : chCrasherRows;

      if (chEmptyRepricedSum > 0 || chEmptyListedSum > 0)
      {
        emptyRepriced += chEmptyRepricedSum;
        emptyListed += chEmptyListedSum;
      }
      else if (chEmptyRows > 0)
      {
        if (chapter == ChapterKind.RetainerListings)
          emptyListed += chEmptyRows;
        else if (chapter == ChapterKind.Listings)
          emptyRepriced += chEmptyRows;
      }

      sawListedHeadline = false;
      chListedSum = 0;
      chListedRows = 0;
      chVendorSumCount = 0;
      chVendorRowCount = 0;
      chVendorSumGil = 0;
      chVendorRowGil = 0;
      chDesynthSumCount = 0;
      chDesynthRowCount = 0;
      chDesynthMatsGil = 0;
      chYieldValue = 0;
      chCofferOpenedCount = 0;
      chCofferArrowCount = 0;
      chGcSumCount = 0;
      chGcRowCount = 0;
      chGcSumSeals = 0;
      chGcRowSeals = 0;
      chCrasherSum = 0;
      chCrasherRows = 0;
      chEmptyRepricedSum = 0;
      chEmptyListedSum = 0;
      chEmptyRows = 0;
    }

    void AddCofferPull(string itemName, int qty)
    {
      var clean = itemName.Trim();
      if (clean.Length == 0) return;
      if (!cofferPullQty.TryGetValue(clean, out var existing))
      {
        cofferPullOrder.Add(clean);
        cofferPullQty[clean] = qty;
      }
      else
      {
        cofferPullQty[clean] = existing + qty;
      }
    }

    foreach (var item in entries)
    {
      switch (item)
      {
        case RunEntry re:
          if (re.EventType == RunEvent.Start)
          {
            FlushChapter();
            chapter = ClassifyChapter(re.Message);
            activeRetainer = "";
            justEnded = false;
          }
          else if (re.EventType == RunEvent.End)
          {
            if (chapter == ChapterKind.None)
              chapter = ClassifyChapter(re.Message);
            justEnded = true;
          }
          else if (re.EventType == RunEvent.Summary)
          {
            var msg = re.Message.Trim();
            var wasJustEnded = justEnded;
            justEnded = false;

            if (wasJustEnded && RunLogSummary.TryParseMarketHeadline(msg, out var rep, out var held, out var listed))
            {
              var isListedHeadline = msg.EndsWith("listed", StringComparison.OrdinalIgnoreCase);
              if (!isListedHeadline && chapter is ChapterKind.Listings or ChapterKind.None)
              {
                repricedCount += rep;
                heldCount += held;
                continue;
              }
              if (isListedHeadline && chapter is ChapterKind.RetainerListings or ChapterKind.None)
              {
                sawListedHeadline = true;
                chListedSum += listed;
                continue;
              }
            }

            if (CheckedMarketGil().Match(msg) is { Success: true } cm)
              checkedGil += ParseLong(cm.Groups["gil"].Value);
            else if (PutOnMarketGil().Match(msg) is { Success: true } pm)
            {
              var gil = ParseLong(pm.Groups["gil"].Value);
              if (chapter == ChapterKind.Listings)
                checkedGil += gil;
              else
                listedGil += gil;
            }
            else if (VendorSoldSummary().Match(msg) is { Success: true } vs)
            {
              chVendorSumCount += ParseInt(vs.Groups["n"].Value);
              chVendorSumGil += ParseLong(vs.Groups["gil"].Value);
            }
            else if (DesynthedHeadline().Match(msg) is { Success: true } dh)
              chDesynthSumCount += ParseInt(dh.Groups["n"].Value);
            else if (MaterialsValueSummary().Match(msg) is { Success: true } mv)
              chDesynthMatsGil += ParseLong(mv.Groups["gil"].Value);
            else if (CoffersOpenedHeadline().Match(msg) is { Success: true } co)
              chCofferOpenedCount += ParseInt(co.Groups["n"].Value);
            else if (CoffersArrowSummary().Match(msg) is { Success: true } ca)
              chCofferArrowCount += ParseInt(ca.Groups["n"].Value);
            else if (TurnedInHeadline().Match(msg) is { Success: true } th)
              chGcSumCount += ParseInt(th.Groups["n"].Value);
            else if (SealsSummary().Match(msg) is { Success: true } ss)
              chGcSumSeals += ParseLong(ss.Groups["n"].Value);
            else if (CrashersSummary().Match(msg) is { Success: true } cs)
              chCrasherSum += ParseInt(cs.Groups["n"].Value);
            else if (EmptyBoardsRepricedSummary().Match(msg) is { Success: true } er)
              chEmptyRepricedSum += ParseInt(er.Groups["n"].Value);
            else if (EmptyBoardsListedSummary().Match(msg) is { Success: true } el)
              chEmptyListedSum += ParseInt(el.Groups["n"].Value);
          }
          break;

        case RetainerHeader rh:
          justEnded = false;
          activeRetainer = rh.RetainerName;
          break;

        case YieldEntry ye:
          justEnded = false;
          if (ye.Value > 0)
            chYieldValue += ye.Value;
          break;

        case LogEntry le:
          justEnded = false;
          var retainer = !string.IsNullOrWhiteSpace(le.RetainerName) ? le.RetainerName : activeRetainer;

          switch (le.Outcome)
          {
            case ItemOutcome.LaneHeld:
              if (chapter is ChapterKind.Listings or ChapterKind.None)
                heldCount++;
              break;

            case ItemOutcome.CrazySkipped:
              chCrasherRows++;
              AddUnusualBoard(unusualBoards, le, ExtractCrasherDetail(le.Message));
              goto case ItemOutcome.Listed;

            case ItemOutcome.EmptyBoard:
              chEmptyRows++;
              AddUnusualBoard(unusualBoards, le, "empty board");
              goto case ItemOutcome.Listed;

            case ItemOutcome.Listed:
            case ItemOutcome.PostedFromRecon:
            case ItemOutcome.PremiumFromNq:
              if (chapter is ChapterKind.RetainerListings or ChapterKind.None
                  && ListPostedPrice().Match(le.Message) is { Success: true } lp)
              {
                chListedRows++;
                var price = ParseLong(lp.Groups["price"].Value);
                if (price >= BigTicketThreshold)
                {
                  var (ticketBaseName, ticketNameHq) = ParseVoiceName(le.ItemName);
                  bigTickets.Add(new BigTicketListing(ticketBaseName, price, le.ItemId, le.IsHq || ticketNameHq));
                }
              }
              break;

            case ItemOutcome.Skipped:
              if (le.Message.Contains("Left at ", StringComparison.Ordinal)
                  && le.Message.Contains("below", StringComparison.OrdinalIgnoreCase))
              {
                keptCandidates.Add((le.ItemName, retainer));
              }
              break;

            case ItemOutcome.VendorSold:
              chVendorRowCount++;
              if (VendorSoldRow().Match(le.Message) is { Success: true } vr)
                chVendorRowGil += ParseLong(vr.Groups["gil"].Value);

              if (chapter is ChapterKind.RetainerUpdates or ChapterKind.Listings
                  || le.Message.Contains(RunLogVoice.Reasons.PulledAndVendoredFromReview, StringComparison.OrdinalIgnoreCase))
                RemoveKeptCandidate(keptCandidates, le.ItemName, retainer);
              break;

            case ItemOutcome.Banned:
              if (le.Message.StartsWith("Pulled ", StringComparison.OrdinalIgnoreCase))
                RemoveKeptCandidate(keptCandidates, le.ItemName, retainer);
              break;

            case ItemOutcome.Desynthed:
              chDesynthRowCount++;
              break;

            case ItemOutcome.TurnedIn:
              chGcRowCount++;
              if (TurnedInSealsRow().Match(le.Message) is { Success: true } tr)
                chGcRowSeals += ParseLong(tr.Groups["n"].Value);
              break;

            case ItemOutcome.Unlocked:
              if (le.Message.Contains("yield not detected", StringComparison.OrdinalIgnoreCase))
              {
                sawYieldNotDetected = true;
              }
              else if (string.Equals(le.ItemName.Trim(), "Venture Coffer", StringComparison.OrdinalIgnoreCase)
                       && le.Message.StartsWith("unlocked ", StringComparison.OrdinalIgnoreCase))
              {
                var body = le.Message["unlocked ".Length..];
                foreach (var rawToken in body.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                  if (MultiCofferToken().Match(rawToken) is { Success: true } mt)
                  {
                    var qty = mt.Groups["q"].Success ? ParseInt(mt.Groups["q"].Value) : 1;
                    AddCofferPull(mt.Groups["name"].Value, Math.Max(1, qty));
                  }
                }
              }
              else if (SingleCofferYield().Match(le.Message) is { Success: true } sy)
              {
                var qty = sy.Groups["q"].Success ? ParseInt(sy.Groups["q"].Value) : 1;
                AddCofferPull(le.ItemName, Math.Max(1, qty));
              }
              else if (le.Message.StartsWith("unlocked", StringComparison.OrdinalIgnoreCase))
              {
                AddCofferPull(le.ItemName, 1);
              }
              break;
          }
          break;
      }
    }

    FlushChapter();

    var topBigTickets = bigTickets
      .OrderByDescending(b => b.Price)
      .Take(MaxBigTickets)
      .ToList();

    var keptList = keptCandidates
      .Select(c => string.IsNullOrWhiteSpace(c.Retainer) ? c.ItemName : $"{c.ItemName} @ {c.Retainer}")
      .Distinct(StringComparer.Ordinal)
      .ToList();
    var keptCount = keptList.Count;

    var rollupLines = BuildRollupLines(
      listedCount, listedGil, repricedCount, heldCount, keptCount, checkedGil,
      vendorCount, vendorGil, desynthCount, desynthMatsGil, cofferCount, gcCount, gcSeals);

    string? unusualNote = null;
    if (unusualBoards.Count == 0)
    {
      var unusualParts = new List<string>();
      if (crashersStepped > 0)
        unusualParts.Add($"{MoneyText.Gil(crashersStepped)} stepped past crashers");
      if (emptyRepriced > 0)
        unusualParts.Add($"{MoneyText.Gil(emptyRepriced)} {(emptyRepriced == 1 ? "empty board" : "empty boards")} repriced");
      if (emptyListed > 0)
        unusualParts.Add($"{MoneyText.Gil(emptyListed)} {(emptyListed == 1 ? "empty board" : "empty boards")} listed");
      unusualNote = unusualParts.Count > 0 ? string.Join(" · ", unusualParts) : null;
    }

    var cofferPulls = new List<string>(cofferPullOrder.Count);
    foreach (var name in cofferPullOrder)
    {
      var qty = cofferPullQty[name];
      cofferPulls.Add(qty > 1 ? $"{qty}x {name}" : name);
    }
    if (cofferPulls.Count == 0 && sawYieldNotDetected)
      cofferPulls.Add("Coffer opened (yield not detected)");

    return new RoundSummaryData(
      listedCount, listedGil,
      repricedCount, heldCount, keptCount, checkedGil,
      vendorCount, vendorGil,
      desynthCount, desynthMatsGil,
      cofferCount,
      gcCount, gcSeals,
      rollupLines,
      topBigTickets,
      keptList,
      unusualBoards,
      unusualNote,
      cofferPulls);
  }

  private static void AddUnusualBoard(List<UnusualBoardItem> unusualBoards, LogEntry le, string detail)
  {
    var (baseName, nameHq) = ParseVoiceName(le.ItemName);
    unusualBoards.Add(new UnusualBoardItem(
      baseName,
      ExtractActionPrice(le.Message),
      detail,
      le.ItemId,
      le.IsHq || nameHq));
  }

  private static long ExtractActionPrice(string message)
  {
    if (ListPostedPrice().Match(message) is { Success: true } lp)
      return ParseLong(lp.Groups["price"].Value);
    if (RepriceToPrice().Match(message) is { Success: true } rp)
      return ParseLong(rp.Groups["price"].Value);
    if (HeldStandsPrice().Match(message) is { Success: true } hp)
      return ParseLong(hp.Groups["price"].Value);
    return 0;
  }

  private static string ExtractCrasherDetail(string message)
  {
    if (FrontLowBalls().Match(message) is { Success: true } fn)
    {
      var n = ParseInt(fn.Groups["n"].Value);
      if (n > 0)
        return n == 1 ? "1 low ball" : $"{n} low balls";
    }
    if (SingleFrontLowBall().IsMatch(message))
      return "1 low ball";
    return "stepped past crashers";
  }

  private static IReadOnlyList<string> BuildRollupLines(
    int listedCount, long listedGil,
    int repricedCount, int heldCount, int keptCount, long checkedGil,
    int vendorCount, long vendorGil,
    int desynthCount, long desynthMatsGil,
    int cofferCount,
    int gcCount, long gcSeals)
  {
    var lines = new List<string>(2);

    var marketParts = new List<string>(2);
    if (listedCount > 0 || listedGil > 0)
      marketParts.Add(listedGil > 0 ? $"{MoneyText.Gil(listedCount)} listed · {MoneyText.Gil(listedGil)}g" : $"{MoneyText.Gil(listedCount)} listed");

    if (repricedCount > 0 || heldCount > 0 || keptCount > 0 || checkedGil > 0)
    {
      var standingParts = new List<string>(3);
      if (repricedCount > 0) standingParts.Add($"{MoneyText.Gil(repricedCount)} repriced");
      if (heldCount > 0) standingParts.Add($"{MoneyText.Gil(heldCount)} held");
      if (keptCount > 0) standingParts.Add($"{MoneyText.Gil(keptCount)} kept");
      var standingCount = string.Join(", ", standingParts);
      if (checkedGil > 0)
        marketParts.Add(standingCount.Length > 0 ? $"{standingCount} · {MoneyText.Gil(checkedGil)}g checked" : $"{MoneyText.Gil(checkedGil)}g checked");
      else if (standingCount.Length > 0)
        marketParts.Add(standingCount);
    }

    if (marketParts.Count > 0)
      lines.Add(string.Join("  |  ", marketParts));

    var cashParts = new List<string>(4);
    if (vendorCount > 0 || vendorGil > 0)
      cashParts.Add(vendorGil > 0 ? $"{MoneyText.Gil(vendorCount)} vendored · {MoneyText.Gil(vendorGil)}g" : $"{MoneyText.Gil(vendorCount)} vendored");
    if (desynthCount > 0 || desynthMatsGil > 0)
      cashParts.Add(desynthMatsGil > 0 ? $"{MoneyText.Gil(desynthCount)} desynthed · ~{MoneyText.Gil(desynthMatsGil)}g mats" : $"{MoneyText.Gil(desynthCount)} desynthed");
    if (cofferCount > 0)
      cashParts.Add($"{MoneyText.Gil(cofferCount)} {(cofferCount == 1 ? "coffer" : "coffers")}");
    if (gcCount > 0 || gcSeals > 0)
      cashParts.Add(gcSeals > 0 ? $"{MoneyText.Gil(gcCount)} turned in · {MoneyText.Gil(gcSeals)} seals" : $"{MoneyText.Gil(gcCount)} turned in");

    if (cashParts.Count > 0)
      lines.Add(string.Join("  |  ", cashParts));

    return lines;
  }

  private static void RemoveKeptCandidate(List<(string ItemName, string Retainer)> keptCandidates, string itemName, string retainer)
  {
    bool RetainerMatches(string candidateRetainer)
      => string.IsNullOrWhiteSpace(candidateRetainer)
         || string.IsNullOrWhiteSpace(retainer)
         || string.Equals(candidateRetainer, retainer, StringComparison.OrdinalIgnoreCase);

    if (keptCandidates.RemoveAll(c =>
          string.Equals(c.ItemName, itemName, StringComparison.OrdinalIgnoreCase)
          && RetainerMatches(c.Retainer)) > 0)
      return;

    var baseName = ParseVoiceName(itemName).BaseName;
    if (string.IsNullOrWhiteSpace(baseName))
      return;

    keptCandidates.RemoveAll(c =>
      string.Equals(ParseVoiceName(c.ItemName).BaseName, baseName, StringComparison.OrdinalIgnoreCase)
      && RetainerMatches(c.Retainer));
  }

  private static ChapterKind ClassifyChapter(string dividerMessage)
  {
    var title = RunLogStageSections.CleanTitle(dividerMessage);
    if (title.Equals("Retainer Listings", StringComparison.OrdinalIgnoreCase))
      return ChapterKind.RetainerListings;
    if (title.Equals("Listings", StringComparison.OrdinalIgnoreCase)
        || title.Equals("Pinch Run", StringComparison.OrdinalIgnoreCase))
      return ChapterKind.Listings;
    if (title.Equals("Venture Coffers", StringComparison.OrdinalIgnoreCase))
      return ChapterKind.Coffers;
    if (title.Equals("Desynth", StringComparison.OrdinalIgnoreCase))
      return ChapterKind.Desynth;
    if (title.Equals("Retainer Updates", StringComparison.OrdinalIgnoreCase))
      return ChapterKind.RetainerUpdates;
    if (title.Equals("GC Turn-in", StringComparison.OrdinalIgnoreCase))
      return ChapterKind.GcTurnIn;
    return ChapterKind.None;
  }

  private static int ParseInt(string value)
    => int.TryParse(value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var n) ? n : 0;

  private static long ParseLong(string value)
    => long.TryParse(value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var n) ? n : 0;
}
