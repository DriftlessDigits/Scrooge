using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Scrooge.Windows;

/// <summary>
/// What happened to one item across all run types (pinch, hawk, recon, desynth, turn-in, coffer).
/// </summary>
public enum ItemOutcome
{
  // Red: rule blocked and nothing was posted or changed.
  Skipped,      // red - rule blocked, no price set
  NoData,       // yellow - the board answered with nothing; the player prices it or leaves it
  VendorSold,   // green - vendor-sold through retainer
  TurnedIn,     // green - GC Expert Delivery turn-in, paid in seals not gil
  Banned,       // blue - on ban list, observed but not changed
  Desynthed,    // grey - item destroyed via desynthesis, no price math
  Unlocked,     // green - item unlocked from a Venture Coffer by the coffer rider
  // Lane pricing outcomes - each named for its evidence. Plain undercut uses standard outcomes.
  CrazySkipped, // info - stepped over a lone lowball, cut in front of the cluster behind it
  EmptyBoard,   // green - nobody in the queue, listed at the top of demonstrated clearing
  // Yellow: the lane would not write a price, and the row states which evidence ran out
  // (PricingVoice.HeldReason: thin tape or unresponsive board).
  LaneHeld,
  PremiumFromNq,// green - no HQ tape and no queue, priced off its own NQ tape plus the premium
  // Info: recon read the board, banked the decision, and cancelled the panel without listing.
  Reconned,
  // Green: real listing posted from a cached recon decision without re-reading the board;
  // line text includes the decision age so provenance stays clear.
  PostedFromRecon,
  // Alarm-red press-time guard warning waiting on player confirmation (distinct from Skipped).
  Warned,
  // Applied reprice whose climb was limited to one step by the max-increase cap.
  // Appended at the end so persisted round_log outcome names remain stable.
  RepriceCapped,
  // New item listed onto the board during RunMode.Hawk (live undercut, price-cache
  // hit, or own-sales fallback) when no specialized lane outcome row was emitted.
  // Appended at the end so stored round_log outcome names never shift.
  Listed,
}

/// <summary>Run-level event type for lifecycle markers and summary lines.</summary>
public enum RunEvent
{
  Start,
  End,
  Summary
}

/// <summary>
/// Shared interface for all log items, enabling insertion-order rendering across row kinds.
///
/// <para><b>Timestamped at write time.</b> Every row stamps <see cref="WrittenAt"/> at
/// construction rather than at banking time so per-stage durations derived from
/// <c>round_log</c> row timestamps stay accurate.</para>
/// </summary>
public interface ILogItem
{
  /// <summary>
  /// When this row was written. Every implementer declares it <c>required</c>, so a
  /// caller cannot forget it (a missing stamp is a compile error, never a silent zero)
  /// and a row cannot exist without one. The live writers stamp it off the one clock
  /// (<c>RunData</c>, <c>Plugin.Clock</c>); the rehydrate restores the stamp the bank
  /// already holds rather than re-dating a line to the moment it was read back.
  /// </summary>
  DateTimeOffset WrittenAt { get; }
}

/// <summary>A single entry in the pinch run log.</summary>
public record LogEntry(ItemOutcome Outcome, string RetainerName, string ItemName, string Message) : ILogItem
{
  public required DateTimeOffset WrittenAt { get; init; }

  /// <summary>
  /// Evidence layer (seller census, ceiling counts, sales range, pace) shown on hover
  /// rather than inline. Null on rows without a board census (e.g. GC turn-in).
  /// </summary>
  public string? Hover { get; init; }

  /// <summary>Optional Lumina item id when known at write time for direct Board Mirror links.</summary>
  public uint ItemId { get; init; }

  /// <summary>Optional high-quality flag when known at write time.</summary>
  public bool IsHq { get; init; }
}

/// <summary>A run-level entry (start/end markers, summary stats).</summary>
public record RunEntry(RunEvent EventType, string Message) : ILogItem
{
  public required DateTimeOffset WrittenAt { get; init; }
}

/// <summary>Retainer section header. Inserted lazily on first entry for each retainer.</summary>
public record RetainerHeader(string RetainerName) : ILogItem
{
  public required DateTimeOffset WrittenAt { get; init; }
}

/// <summary>
/// A desynth yield sub-row - one material obtained, rendered indented under
/// the desynthed item's entry. Value is the cached last-sale price (0 = unknown).
/// </summary>
public record YieldEntry(string YieldName, int Qty, bool IsHq, long Value) : ILogItem
{
  public required DateTimeOffset WrittenAt { get; init; }
}

/// <summary>
/// THE TRANSCRIPT'S TWO TRANSLATIONS: a drawn row flattened to the banked shape, and
/// a banked row drawn back into the shape it was written as.
///
/// <para>Pure, and living here rather than in the Ledger window, because neither
/// direction touches ImGui and both are exactly the kind of mapping that is worth
/// pinning: a stamp read off the wrong clock, or an outcome name a later build cannot
/// parse, is a silent loss the drawing code can never surface.</para>
/// </summary>
internal static class RoundLogEntry
{
  /// <summary>
  /// Unit separator packing a spoken line and its hover evidence into <c>detail</c>
  /// without adding a schema column. Rows lacking a separator restore with no hover.
  /// </summary>
  internal const char HoverSeparator = '\u001F';

  /// <summary>
  /// One log row, flattened to the banked shape, stamped with its OWN write time.
  ///
  /// <para>The yield sub-row is the only one that does not fit the columns as they
  /// stand - it carries a quantity and a gil value as well as a name - so its two
  /// numbers ride the detail column as <c>qty|value</c>. That is a format inside a
  /// text column and it is worth naming as such: the alternative was three more
  /// columns serving one of four row shapes, and the round's transcript is a thing
  /// people READ, not a thing anything queries by quantity.</para>
  /// </summary>
  internal static RoundLogLine? Flatten(ILogItem item, string stage)
  {
    var ts = item.WrittenAt.ToUnixTimeSeconds();
    return item switch
    {
      LogEntry e => new RoundLogLine(0, ts, stage, RoundLogKind.Entry,
        e.Outcome.ToString(), e.ItemName, Pack(e.Message, e.Hover)),
      RunEntry r => new RoundLogLine(0, ts, stage, RoundLogKind.Run,
        r.EventType.ToString(), "", r.Message),
      RetainerHeader h => new RoundLogLine(0, ts, stage, RoundLogKind.RetainerHeader,
        "", h.RetainerName, ""),
      YieldEntry y => new RoundLogLine(0, ts, stage, RoundLogKind.Yield,
        y.IsHq ? "HQ" : "NQ", y.YieldName, $"{y.Qty}|{y.Value}"),
      _ => null,
    };
  }

  /// <summary>
  /// One banked row, drawn back into the row shape it was written as. Fail-soft in
  /// both directions: an outcome name this build no longer knows renders as the
  /// generic entry, and an unparseable yield keeps its words and loses its numbers.
  /// A transcript is for reading - losing a line entirely would be worse than
  /// losing its styling.
  ///
  /// <para>Preserves the banked <c>WrittenAt</c> timestamp so restored rows never
  /// re-date historical transcripts to reload time.</para>
  /// </summary>
  internal static ILogItem Restore(RoundLogLine line)
  {
    var at = DateTimeOffset.FromUnixTimeSeconds(line.Ts);
    return line.Kind switch
    {
      RoundLogKind.Entry => RestoreEntry(line, at),
      RoundLogKind.RetainerHeader => new RetainerHeader(line.ItemName) { WrittenAt = at },
      RoundLogKind.Yield => RestoreYield(line, at),
      _ => new RunEntry(
        Enum.TryParse<RunEvent>(line.Outcome, out var ev) ? ev : RunEvent.Summary, line.Detail)
        { WrittenAt = at },
    };
  }

  /// <summary>The spoken line and its evidence layer, one column. Empty hover packs nothing.</summary>
  internal static string Pack(string message, string? hover)
    => string.IsNullOrWhiteSpace(hover) ? message : $"{message}{HoverSeparator}{hover}";

  /// <summary>
  /// The pack, undone. Everything past the FIRST separator is the hover, so a
  /// multi-line evidence layer round-trips whole.
  /// </summary>
  internal static (string Message, string? Hover) Unpack(string detail)
  {
    var cut = detail.IndexOf(HoverSeparator);
    return cut < 0 ? (detail, null) : (detail[..cut], detail[(cut + 1)..]);
  }

  private static ILogItem RestoreEntry(RoundLogLine line, DateTimeOffset at)
  {
    var (message, hover) = Unpack(line.Detail);
    return new LogEntry(
      // An outcome this build cannot name is not a lie about the item, it is an
      // absence of one - NoData is the row that already means exactly that.
      Enum.TryParse<ItemOutcome>(line.Outcome, out var outcome) ? outcome : ItemOutcome.NoData,
      "", line.ItemName, message) { WrittenAt = at, Hover = hover };
  }

  private static ILogItem RestoreYield(RoundLogLine line, DateTimeOffset at)
  {
    var parts = line.Detail.Split('|');
    var qty = parts.Length > 0 && int.TryParse(parts[0], out var q) ? q : 1;
    var value = parts.Length > 1 && long.TryParse(parts[1], out var v) ? v : 0;
    return new YieldEntry(line.ItemName, qty, line.Outcome == "HQ", value) { WrittenAt = at };
  }
}

/// <summary>Compact run-log summary outcome counts for nonzero header badges.</summary>
internal readonly record struct RunLogCounts(int Repriced, int Held, int Listed, int Vendored, int Desynthed, int Gc)
{
  /// <summary>True when at least one summary count is nonzero.</summary>
  internal bool HasAny => Repriced > 0 || Held > 0 || Listed > 0 || Vendored > 0 || Desynthed > 0 || Gc > 0;
}

/// <summary>
/// Derives compact outcome summary counts across visible transcript entries and any live
/// in-flight run counters without double-counting <see cref="ItemOutcome.LaneHeld"/> rows.
/// Pure and Dalamud-free (linked into the test project).
/// </summary>
internal static partial class RunLogSummary
{
  [GeneratedRegex(@"^(?<n>\d+)\s+repriced(?:,\s*(?<m>\d+)\s+held)?$", RegexOptions.CultureInvariant)]
  private static partial Regex RepricedHeadline();

  [GeneratedRegex(@"^(?<m>\d+)\s+held$", RegexOptions.CultureInvariant)]
  private static partial Regex HeldHeadline();

  [GeneratedRegex(@"^(?<n>\d+)\s+listed$", RegexOptions.CultureInvariant)]
  private static partial Regex ListedHeadline();

  /// <summary>
  /// Parses a post-run market headline (<c>N repriced, M held</c>, <c>M held</c>, or <c>N listed</c>).
  /// Returns true when <paramref name="msg"/> matched one of the three headline forms.
  /// </summary>
  internal static bool TryParseMarketHeadline(string msg, out int repriced, out int held, out int listed)
  {
    repriced = 0;
    held = 0;
    listed = 0;

    if (RepricedHeadline().Match(msg) is { Success: true } rm)
    {
      if (int.TryParse(rm.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var r))
        repriced = r;
      if (rm.Groups["m"].Success
          && int.TryParse(rm.Groups["m"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var h))
        held = h;
      return true;
    }
    if (HeldHeadline().Match(msg) is { Success: true } hm
        && int.TryParse(hm.Groups["m"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hOnly))
    {
      held = hOnly;
      return true;
    }
    if (ListedHeadline().Match(msg) is { Success: true } lm
        && int.TryParse(lm.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var l))
    {
      listed = l;
      return true;
    }
    return false;
  }

  /// <summary>
  /// Tallies Repriced, Held, Listed, Vendored, Desynthed, and GC counts across <paramref name="entries"/>
  /// plus live in-progress counters (<paramref name="liveAdjusted"/>, <paramref name="liveHeld"/>, <paramref name="liveListed"/>).
  /// </summary>
  internal static RunLogCounts Compute(
    IEnumerable<ILogItem> entries, int liveAdjusted = 0, int liveHeld = 0, int liveListed = 0)
  {
    int repriced = 0, held = 0, listed = 0, vendored = 0, desynthed = 0, gc = 0;
    var justEnded = false;
    var chapterEnded = true;
    var isHawkChapter = false;
    var sawListedHeadline = false;
    var chListedSum = 0;
    var chListedRows = 0;

    void FlushChapter()
    {
      listed += sawListedHeadline ? chListedSum : chListedRows;
      sawListedHeadline = false;
      chListedSum = 0;
      chListedRows = 0;
    }

    foreach (var item in entries)
    {
      switch (item)
      {
        case RunEntry re:
          if (re.EventType == RunEvent.Start)
          {
            FlushChapter();
            chapterEnded = false;
            isHawkChapter = RunLogStageSections.CleanTitle(re.Message)
              .Equals("Retainer Listings", StringComparison.OrdinalIgnoreCase);
            justEnded = false;
          }
          else if (re.EventType == RunEvent.End)
          {
            chapterEnded = true;
            if (!isHawkChapter)
            {
              isHawkChapter = RunLogStageSections.CleanTitle(re.Message)
                .Equals("Retainer Listings", StringComparison.OrdinalIgnoreCase);
            }
            justEnded = true;
          }
          else if (re.EventType == RunEvent.Summary && justEnded)
          {
            justEnded = false;
            if (TryParseMarketHeadline(re.Message.Trim(), out var r, out var h, out var l))
            {
              repriced += r;
              held += h;
              if (l > 0 || isHawkChapter)
              {
                sawListedHeadline = true;
                chListedSum += l;
              }
            }
          }
          else
          {
            justEnded = false;
          }
          break;

        case LogEntry le:
          justEnded = false;
          switch (le.Outcome)
          {
            case ItemOutcome.LaneHeld: held++; break;
            case ItemOutcome.VendorSold: vendored++; break;
            case ItemOutcome.Desynthed: desynthed++; break;
            case ItemOutcome.TurnedIn: gc++; break;
            case ItemOutcome.Listed:
            case ItemOutcome.PostedFromRecon:
              chListedRows++;
              break;
            case ItemOutcome.EmptyBoard:
            case ItemOutcome.CrazySkipped:
            case ItemOutcome.PremiumFromNq:
              if (isHawkChapter)
                chListedRows++;
              break;
          }
          break;
      }
    }

    var liveListedClamped = Math.Max(0, liveListed);
    if (!chapterEnded && isHawkChapter && !sawListedHeadline)
    {
      // An in-progress Retainer Listings chapter logs every post as a row AND bumps
      // the live counter; take the max rather than summing so the badge never doubles.
      listed += Math.Max(chListedRows, liveListedClamped);
    }
    else
    {
      FlushChapter();
      listed += liveListedClamped;
    }

    repriced += Math.Max(0, liveAdjusted);
    held += Math.Max(0, liveHeld);
    return new RunLogCounts(repriced, held, listed, vendored, desynthed, gc);
  }
}

/// <summary>
/// Pure transcript row predicate for the Run Log search box and outcome filter pills
/// (<c>All</c>, <c>Changes</c>, <c>Warnings</c>, <c>Skipped</c>).
/// </summary>
internal static class RunLogFilter
{
  /// <summary>
  /// Returns true when <paramref name="entry"/> matches both <paramref name="outcomeFilter"/>
  /// (0 = All, 1 = Changes, 2 = Warnings, 3 = Skipped) and the case-insensitive search <paramref name="query"/>.
  /// </summary>
  internal static bool Matches(LogEntry entry, string query, int outcomeFilter)
  {
    var outcomeMatches = outcomeFilter switch
    {
      1 => entry.Outcome is ItemOutcome.Listed or ItemOutcome.PostedFromRecon
             or ItemOutcome.EmptyBoard or ItemOutcome.PremiumFromNq
             or ItemOutcome.VendorSold or ItemOutcome.TurnedIn or ItemOutcome.Desynthed
             or ItemOutcome.Unlocked or ItemOutcome.RepriceCapped
           || (entry.Outcome == ItemOutcome.CrazySkipped
               && !entry.Message.StartsWith("Held:", StringComparison.Ordinal)),
      2 => entry.Outcome is ItemOutcome.Warned or ItemOutcome.NoData or ItemOutcome.LaneHeld,
      3 => entry.Outcome is ItemOutcome.Skipped or ItemOutcome.Banned,
      _ => true,
    };
    if (!outcomeMatches)
      return false;

    var trimmed = (query ?? "").Trim();
    if (trimmed.Length == 0)
      return true;
    return entry.ItemName.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
      || entry.Message.Contains(trimmed, StringComparison.OrdinalIgnoreCase);
  }
}

/// <summary>One stage chapter in the Run Log transcript for collapsible rendering.</summary>
internal sealed record RunLogStageSection(
  string Key,
  string Title,
  int Count,
  IReadOnlyList<ILogItem> Entries);

/// <summary>
/// Groups a flat Run Log transcript into collapsible stage chapters (<c>Start</c> through
/// <c>End</c> plus trailing <c>Summary</c> lines), preserving any pre-header orphaned items.
/// Pure and Dalamud-free (linked into the test project).
/// </summary>
internal static partial class RunLogStageSections
{
  [GeneratedRegex(@"^(?:---\s*)?(?<title>.+?)(?:\s*---)?$", RegexOptions.CultureInvariant)]
  private static partial Regex DividerTrim();

  [GeneratedRegex(@"\s+(?:Started|Complete)\b.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
  private static partial Regex PhaseSuffix();

  [GeneratedRegex(@"^(?<n>\d+)\s+(?:desynthed|turned in|coffers?\s+opened|decisions?\s+banked|worked)$", RegexOptions.CultureInvariant)]
  private static partial Regex SingleCountHeadline();

  /// <summary>Splits <paramref name="entries"/> into ordered stage sections with stable <c>stage_{index}</c> keys.</summary>
  internal static List<RunLogStageSection> Group(IEnumerable<ILogItem> entries)
  {
    var sections = new List<RunLogStageSection>();
    var current = new List<ILogItem>();
    string? currentTitle = null;
    var seenEnd = false;

    void Flush()
    {
      if (current.Count == 0)
        return;

      var title = currentTitle ?? DeriveFallbackTitle(current);
      var key = $"stage_{sections.Count}";
      var count = CountSection(current);
      sections.Add(new RunLogStageSection(key, title, count, current.ToArray()));
      current.Clear();
      currentTitle = null;
      seenEnd = false;
    }

    foreach (var item in entries)
    {
      switch (item)
      {
        case RunEntry { EventType: RunEvent.Start } start:
          Flush();
          currentTitle = CleanTitle(start.Message);
          current.Add(start);
          break;

        case RunEntry { EventType: RunEvent.End } end:
          if (seenEnd && current.Count > 0)
            Flush();
          currentTitle ??= CleanTitle(end.Message);
          seenEnd = true;
          current.Add(end);
          break;

        default:
          current.Add(item);
          break;
      }
    }

    Flush();
    return sections;
  }

  /// <summary>Extracts a clean stage title from a run start or completion divider line.</summary>
  internal static string CleanTitle(string message)
  {
    var trimmed = (message ?? "").Trim();
    if (trimmed.Length == 0)
      return "Stage";

    var match = DividerTrim().Match(trimmed);
    var inner = match.Success ? match.Groups["title"].Value.Trim() : trimmed;
    var stripped = PhaseSuffix().Replace(inner, "").Trim().Trim('-', ' ').Trim();
    return stripped.Length > 0 ? stripped : "Stage";
  }

  private static string DeriveFallbackTitle(List<ILogItem> items)
  {
    foreach (var item in items)
      if (item is RunEntry { EventType: RunEvent.End } end)
        return CleanTitle(end.Message);
    return "Earlier";
  }

  private static int CountSection(List<ILogItem> items)
  {
    var logCount = 0;
    foreach (var item in items)
      if (item is LogEntry)
        logCount++;
    if (logCount > 0)
      return logCount;

    var justEnded = false;
    var headlineTotal = 0;
    var sawEnd = false;
    foreach (var item in items)
    {
      if (item is not RunEntry re) continue;
      if (re.EventType == RunEvent.End)
      {
        sawEnd = true;
        justEnded = true;
        continue;
      }
      if (re.EventType != RunEvent.Summary) continue;
      if (!justEnded && sawEnd && headlineTotal > 0) continue;
      justEnded = false;
      headlineTotal += ParseHeadlineCount(re.Message.Trim());
    }
    return headlineTotal;
  }

  private static int ParseHeadlineCount(string msg)
  {
    if (RunLogSummary.TryParseMarketHeadline(msg, out var r, out var h, out var l))
      return r + h + l;
    if (SingleCountHeadline().Match(msg) is { Success: true } sm
        && int.TryParse(sm.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var s))
      return s;
    return 0;
  }
}

/// <summary>Inputs governing whether <see cref="RunLogWindow"/> advertises pending Review items.</summary>
internal readonly record struct RunLogReviewInputs(
  bool RoundLive,
  bool RoundEnded,
  bool TriageDone,
  bool AtReview,
  int ReviewItemCount,
  bool RunComplete);

/// <summary>Resolved pending-Review banner and header badge state for <see cref="RunLogWindow"/>.</summary>
internal readonly record struct RunLogReviewState(bool ShowBanner, int PendingCount, bool NeedsReviewBadge)
{
  /// <summary>
  /// Computes whether the Run Log header badge and top banner should advertise pending Review items.
  /// Pure and Dalamud-free (linked into the test project).
  /// </summary>
  internal static RunLogReviewState Resolve(in RunLogReviewInputs input)
  {
    if (input.RoundLive && !input.RoundEnded)
    {
      if (!input.TriageDone && input.AtReview)
      {
        return new RunLogReviewState(
          ShowBanner: true,
          PendingCount: Math.Max(0, input.ReviewItemCount),
          NeedsReviewBadge: true);
      }
      return new RunLogReviewState(ShowBanner: false, PendingCount: 0, NeedsReviewBadge: false);
    }

    if (!input.RoundLive && !input.RoundEnded && input.RunComplete && input.ReviewItemCount > 0)
      return new RunLogReviewState(ShowBanner: true, PendingCount: input.ReviewItemCount, NeedsReviewBadge: true);

    return new RunLogReviewState(ShowBanner: false, PendingCount: 0, NeedsReviewBadge: false);
  }
}

/// <summary>Status badge variants rendered in the Run Log header.</summary>
internal enum RunLogStatusKind
{
  Idle,
  Running,
  Paused,
  NeedsReview,
  Complete,
  Cancelled,
  Stalled,
  SavedBook,
}

/// <summary>Inputs governing the Run Log header status badge.</summary>
internal readonly record struct RunLogStatusInputs(
  bool RoundLive,
  bool RoundHalted,
  bool IsWalletHalt,
  bool HasRun,
  bool RunComplete,
  RunState RunState,
  bool RunRunning,
  bool NeedsReviewBadge,
  bool HasVisibleEntries);

/// <summary>
/// Resolves the Run Log header status badge. A recoverable GC seal-wallet halt during an
/// active Round reports <see cref="RunLogStatusKind.Paused"/> rather than
/// <see cref="RunLogStatusKind.Cancelled"/>. Pure and Dalamud-free (linked into the test project).
/// </summary>
internal static class RunLogStatus
{
  /// <summary>Resolves the status badge kind and display label for <paramref name="input"/>.</summary>
  internal static (RunLogStatusKind Kind, string Label) Resolve(in RunLogStatusInputs input)
  {
    if (input.HasRun && input.RunRunning)
      return (RunLogStatusKind.Running, "Running");

    if (input.RoundLive && input.RoundHalted && input.IsWalletHalt)
      return (RunLogStatusKind.Paused, "Paused");

    if (input.HasRun && input.RunComplete)
    {
      if (input.RunState == RunState.Cancelled)
        return (RunLogStatusKind.Cancelled, "Cancelled");
      if (input.RunState == RunState.Stalled)
        return (RunLogStatusKind.Stalled, "Stalled");
      if (input.NeedsReviewBadge)
        return (RunLogStatusKind.NeedsReview, "Needs Review");
      return (RunLogStatusKind.Complete, "Complete");
    }

    if (input.NeedsReviewBadge)
      return (RunLogStatusKind.NeedsReview, "Needs Review");
    if (input.HasVisibleEntries)
      return (RunLogStatusKind.SavedBook, "Saved Book");
    return (RunLogStatusKind.Idle, "Idle");
  }
}
