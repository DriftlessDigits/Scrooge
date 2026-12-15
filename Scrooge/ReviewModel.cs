using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scrooge;

/// <summary>Sections on the single-screen Principle B Review board.</summary>
internal enum ReviewSection
{
  /// <summary>Close calls within the review band plus flagged/blocked standing listings, floated to the top in amber.</summary>
  NeedsEye,
  /// <summary>Auto-routed bag items going to retainers for market listing.</summary>
  List,
  /// <summary>Auto-routed bag items going to Desynth.</summary>
  Desynth,
  /// <summary>Auto-routed bag items going to GC Expert Delivery.</summary>
  Gc,
  /// <summary>Auto-routed bag items going to Vendor.</summary>
  Vendor,
}

/// <summary>Why a row landed in <see cref="ReviewSection.NeedsEye"/>.</summary>
internal enum NeedsEyeKind
{
  None,
  CloseCall,
  Unpriced,
  BlockedStanding,
  CrasherStanding,
  MeltBeatsAskStanding,
}

/// <summary>Read-only historical override from a past Round, never auto-applied over today's numbers.</summary>
internal readonly record struct PastRuling(RoutingExit Exit, long CreatedAtUnix)
{
  /// <summary>Formats dated context such as "You chose Desynth on Aug 12".</summary>
  internal string FormatContext(TimeSpan utcOffset)
  {
    var local = DateTimeOffset.FromUnixTimeSeconds(CreatedAtUnix).ToOffset(utcOffset);
    var date = local.ToString("MMM d", CultureInfo.InvariantCulture);
    return $"You chose {ReviewExits.ShortName(Exit)} on {date}";
  }
}

/// <summary>Canonical exit column order and plain labels for Review and front-door callers.</summary>
internal static class ReviewExits
{
  /// <summary>The four clickable exit columns, in display order.</summary>
  internal static readonly RoutingExit[] Columns =
  [
    RoutingExit.List,
    RoutingExit.Desynth,
    RoutingExit.Gc,
    RoutingExit.Vendor,
  ];

  /// <summary>Column header label for <paramref name="exit"/>.</summary>
  internal static string ColumnLabel(RoutingExit exit) => exit switch
  {
    RoutingExit.List => "List",
    RoutingExit.Desynth => "Desynth",
    RoutingExit.Gc => "GC",
    RoutingExit.Vendor => "Vendor",
    _ => exit.ToString(),
  };

  /// <summary>Plain-English exit name for pills, group chips, and context notes.</summary>
  internal static string ShortName(RoutingExit exit) => ColumnLabel(exit);

  /// <summary>Zero-based column index inside <see cref="Columns"/>.</summary>
  internal static int IndexOf(RoutingExit exit) => Array.IndexOf(Columns, exit);

  /// <summary>Reads the score for <paramref name="exit"/> from <paramref name="scores"/>.</summary>
  internal static long? ScoreOf(RoutingScores? scores, RoutingExit exit)
    => scores is not { } s ? null : exit switch
    {
      RoutingExit.List => s.List,
      RoutingExit.Desynth => s.Melt,
      RoutingExit.Gc => s.Gc,
      RoutingExit.Vendor => s.Vendor,
      _ => null,
    };

  /// <summary>Maps an exit click on a standing listing to the corresponding retainer/exit action.</summary>
  internal static StandingAction StandingActionOf(RoutingExit exit) => exit switch
  {
    RoutingExit.List => StandingAction.Reprice,
    RoutingExit.Desynth => StandingAction.Melt,
    RoutingExit.Gc => StandingAction.Gc,
    RoutingExit.Vendor => StandingAction.Vendor,
    _ => StandingAction.None,
  };

  /// <summary>Maps a staged standing action back to its exit column, or null for Pull-to-Bags / Keep-Listed.</summary>
  internal static RoutingExit? ExitOfStandingAction(StandingAction action) => action switch
  {
    StandingAction.Reprice => RoutingExit.List,
    StandingAction.Melt => RoutingExit.Desynth,
    StandingAction.Gc => RoutingExit.Gc,
    StandingAction.Vendor => RoutingExit.Vendor,
    _ => null,
  };
}

/// <summary>One score cell's rendered state inside Review.</summary>
internal readonly record struct ReviewScoreCell(
  RoutingExit Exit,
  long? Score,
  MeltGrade MeltGrade,
  DesynthSkillupColor? SkillupColor,
  bool DoorOpen,
  bool IsActive,
  bool IsStandingAsk,
  bool IsOverrideAmber,
  string Text,
  string Tooltip);

/// <summary>One labeled plain-English fact in the side-by-side detail panel.</summary>
internal readonly record struct ReviewFact(string Label, string Value);

/// <summary>One standing verb button offered in the detail panel.</summary>
internal readonly record struct StandingVerbOption(string Label, StandingAction Action, bool IsDismiss);

/// <summary>Dreamer-free board and recent-sale summary for Review detail market facts.</summary>
internal readonly record struct ReviewMarketInfo(
  long? CheapestCompetitiveAsk,
  int CompetitiveAskCount,
  long? GoingRate,
  int SaleCount);

/// <summary>Input snapshot for one bag gear item entering <see cref="ReviewModel"/>.</summary>
internal sealed record ReviewBagInput
{
  public required string Key { get; init; }
  public uint ItemId { get; init; }
  public required string Name { get; init; }
  public bool IsHq { get; init; }
  public int Ilvl { get; init; }
  public int Quantity { get; init; } = 1;
  public RoutingVerdict Verdict { get; init; }
  public ExitDoors Doors { get; init; } = ExitDoors.AllOpen;
  public RoutingExit CurrentExit { get; init; }
  public bool PlayerOverrode { get; init; }
  public PastRuling? PastRuling { get; init; }
  public int LastSalePrice { get; init; }
  public int? LastSaleAgeDays { get; init; }
  public long? CheapestCompetitiveAsk { get; init; }
  public int CompetitiveAskCount { get; init; }
  public long? GoingRate { get; init; }
  public int SaleCount { get; init; }
  public long CommunityMedian { get; init; }
  public int CommunitySampleCount { get; init; }
  public double? MarketVelocity { get; init; }
  public int MeltAttempts { get; init; }
  public long MeltAverage { get; init; }
  public int? SealValue { get; init; }
  public DesynthSkillupColor? SkillupColor { get; init; }
}

/// <summary>Input snapshot for one flagged standing listing entering <see cref="ReviewModel"/>.</summary>
internal sealed record ReviewStandingInput
{
  public required string Key { get; init; }
  public uint ItemId { get; init; }
  public required string Name { get; init; }
  public bool IsHq { get; init; }
  public string RetainerName { get; init; } = "";
  public int Quantity { get; init; } = 1;
  public PricingResult PricingResult { get; init; }
  public long? CurrentAsk { get; init; }
  public long? RelistPreview { get; init; }
  public string FlagReason { get; init; } = "";
  public long? FlaggedPrice { get; init; }
  public long? RejectedPrice { get; init; }
  public int VendorPrice { get; init; }
  public long? FloorPrice { get; init; }
  public string FloorBindingLabel { get; init; } = "";
  public RoutingScores? Scores { get; init; }
  public ExitDoors Doors { get; init; } = ExitDoors.AllOpen;
  public StandingAction StagedAction { get; init; }
  public bool KeepListedStaged { get; init; }
  public string ReAskNote { get; init; } = "";
  public int LastSalePrice { get; init; }
  public int? LastSaleAgeDays { get; init; }
  public long? CheapestCompetitiveAsk { get; init; }
  public int CompetitiveAskCount { get; init; }
  public long? GoingRate { get; init; }
  public int SaleCount { get; init; }
  public DesynthSkillupColor? SkillupColor { get; init; }
}

/// <summary>One pre-built row ready for Review table rendering and detail inspection.</summary>
internal sealed class ReviewRow
{
  public required string Key { get; init; }
  public bool IsStanding { get; init; }
  public uint ItemId { get; init; }
  public required string Name { get; init; }
  public bool IsHq { get; init; }
  public int Ilvl { get; init; }
  public int Quantity { get; init; }
  public string Qualifier { get; init; } = "";
  public ReviewSection Section { get; init; }
  public NeedsEyeKind NeedsEyeKind { get; init; }
  public string NeedsEyeSummary { get; init; } = "";
  public RoutingExit PrePickExit { get; init; }
  public RoutingExit CurrentExit { get; init; }
  public bool IsPlayerOverride { get; init; }
  public bool HighlightAmber { get; init; }
  public bool BoardSpeaks { get; init; }
  public long? CurrentAsk { get; init; }
  public string PastRulingNote { get; init; } = "";
  public StandingAction StagedAction { get; init; }
  public bool KeepListedStaged { get; init; }
  public string StatusBadge { get; init; } = "";
  public required ReviewScoreCell[] Cells { get; init; }
  public required IReadOnlyList<ReviewFact> Facts { get; init; }
  public required IReadOnlyList<StandingVerbOption> StandingVerbs { get; init; }

  /// <summary>Returns the cell for <paramref name="exit"/>.</summary>
  internal ReviewScoreCell CellFor(RoutingExit exit)
    => Cells[ReviewExits.IndexOf(exit)];
}

/// <summary>Complete Principle B Review view model: non-blocking, pre-picked, grouped with live counts.</summary>
internal sealed class ReviewBoard
{
  private static readonly ReviewSection[] ExitGroupsOrder =
  [
    ReviewSection.List,
    ReviewSection.Desynth,
    ReviewSection.Gc,
    ReviewSection.Vendor,
  ];

  private readonly Dictionary<ReviewSection, List<ReviewRow>> _sections;

  /// <summary>Initializes a new <see cref="ReviewBoard"/> view model.</summary>
  internal ReviewBoard(
    List<ReviewRow> allRows,
    Dictionary<ReviewSection, List<ReviewRow>> sections,
    int queuedListCount,
    string? sellSlotWarning)
  {
    AllRows = allRows;
    _sections = sections;
    QueuedListCount = queuedListCount;
    SellSlotWarning = sellSlotWarning;
  }

  /// <summary>All visible Review rows (both Needs Eye and auto-routed exit groups).</summary>
  internal IReadOnlyList<ReviewRow> AllRows { get; }

  /// <summary>Rows needing quick confirmation (close calls + blocked/flagged standing listings).</summary>
  internal IReadOnlyList<ReviewRow> NeedsEyeRows => RowsInSection(ReviewSection.NeedsEye);

  /// <summary>Ordered auto-routed bag exit sections (`List`, `Desynth`, `GC Turn-in`, `Vendor`).</summary>
  internal IReadOnlyList<ReviewSection> ExitSections => ExitGroupsOrder;

  /// <summary>Total bag items currently queued for market listing across Needs Eye and List.</summary>
  internal int QueuedListCount { get; }

  /// <summary>Capacity warning banner text when queued listings exceed free sell slots, otherwise null.</summary>
  internal string? SellSlotWarning { get; }

  /// <summary>Principle B never blocks Continue behind a ruling gate.</summary>
  internal bool CanContinue => true;

  /// <summary>Returns the rows currently grouped inside <paramref name="section"/>.</summary>
  internal IReadOnlyList<ReviewRow> RowsInSection(ReviewSection section)
    => _sections.TryGetValue(section, out var list) ? list : Array.Empty<ReviewRow>();
}

/// <summary>Pure Principle B Review classifier, grouper, formatter, and fact builder (Dalamud-free, test-linked).</summary>
internal static class ReviewModel
{
  /// <summary>Builds a complete Principle B <see cref="ReviewBoard"/> from bag and standing inputs.</summary>
  internal static ReviewBoard Build(
    IEnumerable<ReviewBagInput> bagInputs,
    IEnumerable<ReviewStandingInput> standingInputs,
    int? freeSellSlots,
    int reviewBandPct = RoutingDefaults.ReviewBandPct,
    TimeSpan? utcOffset = null,
    RoundMode mode = RoundMode.FullRound)
  {
    var offset = utcOffset ?? TimeSpan.Zero;
    var sections = new Dictionary<ReviewSection, List<ReviewRow>>
    {
      [ReviewSection.NeedsEye] = [],
      [ReviewSection.List] = [],
      [ReviewSection.Desynth] = [],
      [ReviewSection.Gc] = [],
      [ReviewSection.Vendor] = [],
    };
    var all = new List<ReviewRow>();
    var queuedListCount = 0;
    var seenStandingKeys = new HashSet<string>(StringComparer.Ordinal);

    foreach (var s in standingInputs)
    {
      if (!seenStandingKeys.Add(s.Key))
        continue;
      var row = BuildStandingRow(s);
      sections[ReviewSection.NeedsEye].Add(row);
      all.Add(row);
    }

    if (mode != RoundMode.RepriceListings)
    {
      foreach (var b in bagInputs)
      {
        if (b.Verdict.IsExcluded || b.Verdict.Exit is RoutingExit.Ban or RoutingExit.Hold)
          continue;

        var row = BuildBagRow(b, reviewBandPct, offset);
        sections[row.Section].Add(row);
        all.Add(row);
        if (row.CurrentExit == RoutingExit.List)
          queuedListCount++;
      }
    }

    string? slotWarning = freeSellSlots is int free && free >= 0 && queuedListCount > free
      ? $"{queuedListCount} items queued to list - {free} free retainer slots"
      : null;

    return new ReviewBoard(all, sections, queuedListCount, slotWarning);
  }

  /// <summary>Returns whether the Review search box should render for <paramref name="mode"/> and <paramref name="rowCount"/>.</summary>
  internal static bool ShowSearchFilter(RoundMode mode, int rowCount)
    => mode != RoundMode.RepriceListings || rowCount > 5;

  /// <summary>Formats a Review group header with live count (e.g. "List (13)", "GC Turn-in (2)").</summary>
  internal static string GroupHeader(ReviewSection section, int count) => section switch
  {
    ReviewSection.NeedsEye => $"Needs Eye ({count})",
    ReviewSection.List => $"List ({count})",
    ReviewSection.Desynth => $"Desynth ({count})",
    ReviewSection.Gc => $"GC Turn-in ({count})",
    ReviewSection.Vendor => $"Vendor ({count})",
    _ => section.ToString(),
  };

  /// <summary>Restores a prior player override only if its destination exit door is still legal.</summary>
  internal static (RoutingExit Pile, bool PlayerOverrode) ApplySavedOverride(
    RoutingExit? savedOverride, RoutingExit prePick, ExitDoors doors)
  {
    if (savedOverride is { } saved && doors.Has(saved))
      return (saved, saved != prePick);
    return (prePick, false);
  }

  /// <summary>Returns Scrooge's pre-picked highest legal exit for a bag item.</summary>
  internal static RoutingExit PrePickBagExit(RoutingVerdict verdict, ExitDoors doors)
  {
    if (verdict.Exit is not (RoutingExit.Ban or RoutingExit.Hold) && doors.Has(verdict.Exit))
      return verdict.Exit;

    var legal = LegalScoredExits(verdict.Scores, doors);
    if (legal.Count > 0) return legal[0].Exit;
    if (doors.List) return RoutingExit.List;
    if (doors.Desynth) return RoutingExit.Desynth;
    if (doors.Gc) return RoutingExit.Gc;
    return RoutingExit.Vendor;
  }

  /// <summary>Determines whether a bag item is a close call within <paramref name="reviewBandPct"/> or unpriced.</summary>
  internal static (NeedsEyeKind Kind, string Summary) ClassifyBagEye(
    RoutingVerdict verdict, ExitDoors doors, RoutingExit prePick, int reviewBandPct)
  {
    var meltGrade = verdict.Scores?.MeltGrade ?? MeltGrade.None;
    if (!(prePick == RoutingExit.Desynth && meltGrade == MeltGrade.Skillup))
    {
      var legal = LegalScoredExits(verdict.Scores, doors);
      if (meltGrade == MeltGrade.Skillup)
        legal.RemoveAll(x => x.Exit == RoutingExit.Desynth);

      if (legal.Count >= 2)
      {
        var (e1, s1) = legal[0];
        var (e2, s2) = legal[1];
        var pct = Math.Clamp(reviewBandPct, 0, 100);
        if (s1 > 0 && Math.Abs(s1 - s2) <= s1 * pct / 100.0)
        {
          var gap = s1 > 0 ? Math.Round((double)(s1 - s2) / s1 * 100.0) : 0;
          return (NeedsEyeKind.CloseCall,
            $"Close call: {ReviewExits.ShortName(e1)} vs {ReviewExits.ShortName(e2)} (~{gap:0}% apart)");
        }
      }
    }

    if (prePick == RoutingExit.List && (verdict.Scores?.List is null || verdict.Scores.Value.List <= 0))
      return (NeedsEyeKind.Unpriced, "No board price on record");

    return (NeedsEyeKind.None, "");
  }

  private static List<(RoutingExit Exit, long Score)> LegalScoredExits(RoutingScores? scores, ExitDoors doors)
  {
    var list = new List<(RoutingExit Exit, long Score)>(4);
    if (scores is not { } sc) return list;
    foreach (var exit in ReviewExits.Columns)
    {
      if (!doors.Has(exit)) continue;
      if (ReviewExits.ScoreOf(sc, exit) is long val && val > 0)
        list.Add((exit, val));
    }
    list.Sort((a, b) => b.Score.CompareTo(a.Score));
    return list;
  }

  private static ReviewRow BuildBagRow(ReviewBagInput b, int reviewBandPct, TimeSpan utcOffset)
  {
    var prePick = PrePickBagExit(b.Verdict, b.Doors);
    var currentExit = b.Doors.Has(b.CurrentExit) ? b.CurrentExit : prePick;
    var overrode = b.PlayerOverrode && currentExit != prePick;
    var (eyeKind, eyeSummary) = ClassifyBagEye(b.Verdict, b.Doors, prePick, reviewBandPct);

    var section = eyeKind != NeedsEyeKind.None
      ? ReviewSection.NeedsEye
      : SectionForExit(currentExit);

    var highlightAmber = eyeKind != NeedsEyeKind.None || overrode;
    var pastNote = b.PastRuling is { } past ? past.FormatContext(utcOffset) : "";

    var meltGrade = b.Verdict.Scores?.MeltGrade ?? MeltGrade.None;
    var cells = new ReviewScoreCell[ReviewExits.Columns.Length];
    for (var i = 0; i < ReviewExits.Columns.Length; i++)
    {
      var exit = ReviewExits.Columns[i];
      var score = ReviewExits.ScoreOf(b.Verdict.Scores, exit);
      var open = b.Doors.Has(exit);
      var active = currentExit == exit;
      var overrideCell = overrode && active;
      cells[i] = BuildBagCell(exit, score, meltGrade, b.SkillupColor, open, active, prePick == exit, overrideCell);
    }

    var badge = overrode
      ? $"your call -> {ReviewExits.ShortName(currentExit)}"
      : eyeKind switch
      {
        NeedsEyeKind.CloseCall => "close call",
        NeedsEyeKind.Unpriced => "no price",
        _ => "",
      };

    return new ReviewRow
    {
      Key = b.Key,
      IsStanding = false,
      ItemId = b.ItemId,
      Name = b.Name,
      IsHq = b.IsHq,
      Ilvl = b.Ilvl,
      Quantity = b.Quantity,
      Qualifier = b.Ilvl > 0 ? $"ilvl {b.Ilvl}" : "",
      Section = section,
      NeedsEyeKind = eyeKind,
      NeedsEyeSummary = eyeSummary,
      PrePickExit = prePick,
      CurrentExit = currentExit,
      IsPlayerOverride = overrode,
      HighlightAmber = highlightAmber,
      BoardSpeaks = b.Doors.List,
      PastRulingNote = pastNote,
      StatusBadge = badge,
      Cells = cells,
      Facts = BuildBagFacts(b, prePick, currentExit, overrode, eyeKind, eyeSummary),
      StandingVerbs = Array.Empty<StandingVerbOption>(),
    };
  }

  private static ReviewRow BuildStandingRow(ReviewStandingInput s)
  {
    var isCrasher = string.Equals(s.FlagReason, "crasher_seat", StringComparison.Ordinal);
    var eyeKind = s.PricingResult switch
    {
      PricingResult.MeltBeatsAsk => NeedsEyeKind.MeltBeatsAskStanding,
      _ when isCrasher => NeedsEyeKind.CrasherStanding,
      _ => NeedsEyeKind.BlockedStanding,
    };

    var eyeSummary = s.PricingResult switch
    {
      PricingResult.BelowFloor => s.FloorPrice is long fl
        ? $"Below floor (~{MoneyText.Gil(s.RejectedPrice ?? s.FlaggedPrice ?? 0)} < {MoneyText.Gil(fl)})"
        : "Below price floor",
      PricingResult.CapBlocked => $"Cap blocked ({MoneyText.Gil(s.CurrentAsk ?? 0)} -> {MoneyText.Gil(s.RejectedPrice ?? s.FlaggedPrice ?? 0)})",
      PricingResult.MeltBeatsAsk => "Desynth beats current ask",
      _ when isCrasher => "Cheapest listing sits well below going sales",
      PricingResult.LaneHeld => "Not enough sales to auto-price",
      PricingResult.NoData => "No competing board listings",
      _ => $"Needs attention ({s.PricingResult})",
    };

    var stagedExit = ReviewExits.ExitOfStandingAction(s.StagedAction);
    var suggestedExit = s.PricingResult switch
    {
      PricingResult.CapBlocked => RoutingExit.List,
      PricingResult.MeltBeatsAsk when s.Doors.Desynth => RoutingExit.Desynth,
      PricingResult.BelowFloor => BestNonListStandingExit(s.Scores, s.Doors),
      _ => RoutingExit.List,
    };

    var meltGrade = s.Scores?.MeltGrade ?? MeltGrade.None;
    var canReprice = s.PricingResult == PricingResult.CapBlocked
      || (s.RelistPreview is > 0 && s.PricingResult != PricingResult.BelowFloor);

    var cells = new ReviewScoreCell[ReviewExits.Columns.Length];
    for (var i = 0; i < ReviewExits.Columns.Length; i++)
    {
      var exit = ReviewExits.Columns[i];
      var score = ReviewExits.ScoreOf(s.Scores, exit);
      var open = s.Doors.Has(exit);
      var isAsk = exit == RoutingExit.List && open && s.CurrentAsk is > 0;
      var active = stagedExit == exit;
      var listRepriceBlocked = exit == RoutingExit.List && open && !canReprice;
      cells[i] = BuildStandingCell(
        exit, score, s.CurrentAsk, s.RelistPreview, meltGrade, s.SkillupColor,
        open, active, isAsk, listRepriceBlocked, s.FloorPrice);
    }

    var verbs = new List<StandingVerbOption>(5);
    if (canReprice)
      verbs.Add(new StandingVerbOption("Reprice", StandingAction.Reprice, IsDismiss: false));
    if (s.PricingResult == PricingResult.MeltBeatsAsk && s.Doors.Desynth)
      verbs.Add(new StandingVerbOption("Pull & Desynth", StandingAction.Melt, IsDismiss: false));
    verbs.Add(new StandingVerbOption("Keep Listed", StandingAction.None, IsDismiss: true));
    if (s.Doors.Vendor)
      verbs.Add(new StandingVerbOption("Pull & Vendor", StandingAction.Vendor, IsDismiss: false));
    verbs.Add(new StandingVerbOption("Pull to Bags", StandingAction.Pull, IsDismiss: false));

    var detailSummary = s.ReAskNote.Length > 0 ? $"{eyeSummary} - {s.ReAskNote}" : eyeSummary;

    var statusBadge = s.KeepListedStaged
      ? "-> Keep Listed"
      : s.StagedAction != StandingAction.None
        ? $"-> {StandingReAsk.Verb(s.StagedAction)}"
        : s.ReAskNote.Length > 0
          ? "re-asked"
          : eyeKind switch
          {
            NeedsEyeKind.MeltBeatsAskStanding => "desynth > ask",
            NeedsEyeKind.CrasherStanding => "crasher",
            _ => s.PricingResult switch
            {
              PricingResult.BelowFloor => "below floor",
              PricingResult.CapBlocked => "cap blocked",
              PricingResult.LaneHeld => "low sales",
              PricingResult.NoData => "no board",
              _ => "needs eye",
            },
          };

    return new ReviewRow
    {
      Key = s.Key,
      IsStanding = true,
      ItemId = s.ItemId,
      Name = s.Name,
      IsHq = s.IsHq,
      Ilvl = 0,
      Quantity = s.Quantity,
      Qualifier = s.RetainerName.Length > 0 ? $"@ {s.RetainerName}" : "",
      Section = ReviewSection.NeedsEye,
      NeedsEyeKind = eyeKind,
      NeedsEyeSummary = detailSummary,
      PrePickExit = suggestedExit,
      CurrentExit = stagedExit ?? suggestedExit,
      IsPlayerOverride = s.KeepListedStaged || s.StagedAction != StandingAction.None,
      HighlightAmber = true,
      BoardSpeaks = true,
      CurrentAsk = s.CurrentAsk,
      StagedAction = s.StagedAction,
      KeepListedStaged = s.KeepListedStaged,
      StatusBadge = statusBadge,
      Cells = cells,
      Facts = BuildStandingFacts(s),
      StandingVerbs = verbs,
    };
  }

  private static RoutingExit BestNonListStandingExit(RoutingScores? scores, ExitDoors doors)
  {
    var best = RoutingExit.Vendor;
    var bestScore = long.MinValue;
    foreach (var exit in new[] { RoutingExit.Desynth, RoutingExit.Gc, RoutingExit.Vendor })
    {
      if (!doors.Has(exit)) continue;
      if (ReviewExits.ScoreOf(scores, exit) is long val && val > bestScore)
      {
        bestScore = val;
        best = exit;
      }
    }
    return best;
  }

  private static ReviewSection SectionForExit(RoutingExit exit) => exit switch
  {
    RoutingExit.List => ReviewSection.List,
    RoutingExit.Desynth => ReviewSection.Desynth,
    RoutingExit.Gc => ReviewSection.Gc,
    _ => ReviewSection.Vendor,
  };

  private static ReviewScoreCell BuildBagCell(
    RoutingExit exit, long? score, MeltGrade meltGrade, DesynthSkillupColor? skillup,
    bool open, bool active, bool isPrePick, bool overrideAmber)
  {
    if (!open)
    {
      return new ReviewScoreCell(
        exit, null, MeltGrade.None, null, DoorOpen: false, IsActive: false,
        IsStandingAsk: false, IsOverrideAmber: false, "-",
        $"{ReviewExits.ShortName(exit)} is not available for this item.");
    }

    var text = FormatCellText(exit, score, meltGrade);
    var color = exit == RoutingExit.Desynth && meltGrade == MeltGrade.Skillup ? skillup : null;
    var tip = exit switch
    {
      RoutingExit.Desynth when meltGrade == MeltGrade.Skillup =>
        $"Skill-up desynth ({skillup?.ToString() ?? "eligible"})",
      RoutingExit.Desynth when meltGrade == MeltGrade.Prior && score is long ps =>
        $"Estimated desynth yield ~{MoneyText.Gil(ps)} gil",
      _ when score is long s => $"{ReviewExits.ShortName(exit)}: {(IsEstimatedScore(exit, meltGrade) ? "~" : "")}{MoneyText.Gil(s)} gil",
      _ => $"No {ReviewExits.ShortName(exit)} price on record",
    };
    if (active && isPrePick)
      tip += "\nScrooge's pre-pick. Click another cell to override.";
    else if (active && !isPrePick)
      tip += "\nYour override for this Round. Click the pre-pick cell to revert.";
    else
      tip += $"\nClick to switch to {ReviewExits.ShortName(exit)}.";

    return new ReviewScoreCell(
      exit, score, meltGrade, color, DoorOpen: true, IsActive: active,
      IsStandingAsk: false, IsOverrideAmber: overrideAmber, text, tip);
  }

  private static ReviewScoreCell BuildStandingCell(
    RoutingExit exit, long? score, long? currentAsk, long? relistPreview,
    MeltGrade meltGrade, DesynthSkillupColor? skillup, bool open, bool active, bool isStandingAsk,
    bool listRepriceBlocked = false, long? floorPrice = null)
  {
    if (!open)
    {
      return new ReviewScoreCell(
        exit, null, MeltGrade.None, null, DoorOpen: false, IsActive: false,
        IsStandingAsk: false, IsOverrideAmber: false, "-",
        $"{ReviewExits.ShortName(exit)} is not available for this item.");
    }

    if (isStandingAsk && currentAsk is long ask)
    {
      if (listRepriceBlocked)
      {
        var blockedTip = floorPrice is long fl
          ? $"Listed ask: {MoneyText.Gil(ask)} gil\nReprice unavailable (market price sits under your {MoneyText.Gil(fl)} gil floor). Choose Keep Listed or Pull."
          : $"Listed ask: {MoneyText.Gil(ask)} gil\nReprice unavailable - choose Keep Listed or a Pull action.";
        return new ReviewScoreCell(
          exit, ask, MeltGrade.None, null, DoorOpen: false, IsActive: active,
          IsStandingAsk: true, IsOverrideAmber: false, MoneyText.Gil(ask), blockedTip);
      }

      var tip = $"Listed ask: {MoneyText.Gil(ask)} gil";
      if (relistPreview is long relist && relist > 0)
        tip += $"\nRelist preview: ~{MoneyText.Gil(relist)} gil (click to stage Reprice)";
      else
        tip += "\nClick to stage Reprice";
      return new ReviewScoreCell(
        exit, ask, MeltGrade.None, null, DoorOpen: true, IsActive: active,
        IsStandingAsk: true, IsOverrideAmber: active, MoneyText.Gil(ask), tip);
    }

    var text = listRepriceBlocked ? "-" : FormatCellText(exit, score, meltGrade);
    var color = exit == RoutingExit.Desynth && meltGrade == MeltGrade.Skillup ? skillup : null;
    var actionLabel = exit == RoutingExit.List ? "Reprice" : $"Pull & {ReviewExits.ShortName(exit)}";
    var cellTip = listRepriceBlocked
      ? "Reprice unavailable - choose Keep Listed or a Pull action."
      : score is long sc
        ? $"{ReviewExits.ShortName(exit)}: {(IsEstimatedScore(exit, meltGrade) ? "~" : "")}{MoneyText.Gil(sc)} gil\nClick to stage {actionLabel}."
        : $"Click to stage {actionLabel}.";

    return new ReviewScoreCell(
      exit, score, meltGrade, color, DoorOpen: !listRepriceBlocked, IsActive: active,
      IsStandingAsk: false, IsOverrideAmber: active, text, cellTip);
  }

  private static string FormatCellText(RoutingExit exit, long? score, MeltGrade meltGrade)
  {
    if (exit == RoutingExit.Desynth && meltGrade == MeltGrade.Skillup)
      return "Skill-up";
    if (score is not long s)
      return "-";
    var formatted = MoneyText.Gil(s);
    return IsEstimatedScore(exit, meltGrade) ? "~" + formatted : formatted;
  }

  private static List<ReviewFact> BuildBagFacts(
    ReviewBagInput b, RoutingExit prePick, RoutingExit currentExit,
    bool overrode, NeedsEyeKind eyeKind, string eyeSummary)
  {
    var facts = new List<ReviewFact>(5);
    var scores = b.Verdict.Scores;
    var preScore = ReviewExits.ScoreOf(scores, prePick);

    var callLine = overrode
      ? $"Overridden to {ReviewExits.ShortName(currentExit)} (Scrooge pre-picked {ReviewExits.ShortName(prePick)})"
      : eyeKind != NeedsEyeKind.None
        ? $"{eyeSummary}; pre-picked {ReviewExits.ShortName(prePick)}"
        : prePick == RoutingExit.Desynth && (scores?.MeltGrade ?? MeltGrade.None) == MeltGrade.Skillup
          ? $"Pre-picked Desynth for skill-up ({b.SkillupColor?.ToString() ?? "eligible"})"
          : preScore is long ps
            ? $"Pre-picked {ReviewExits.ShortName(prePick)} ({(IsEstimatedScore(prePick, scores?.MeltGrade ?? MeltGrade.None) ? "~" : "")}{MoneyText.Gil(ps)} gil, highest legal exit)"
            : $"Pre-picked {ReviewExits.ShortName(prePick)}";
    facts.Add(new ReviewFact("Decision", callLine));

    if (b.Doors.List)
    {
      var rate = b.GoingRate is > 0 ? b.GoingRate : b.CommunityMedian > 0 ? b.CommunityMedian : (long?)null;
      var rateCount = b.GoingRate is > 0 ? b.SaleCount : b.CommunitySampleCount;
      if (!AddMarketFacts(facts, b.CheapestCompetitiveAsk, b.CompetitiveAskCount, rate, rateCount, b.MarketVelocity))
        facts.Add(new ReviewFact("Market", "No recent board read"));
    }

    AddYourLastSaleFact(facts, b.LastSalePrice, b.LastSaleAgeDays);

    if (b.Doors.Desynth)
    {
      var meltLine = (scores?.MeltGrade ?? MeltGrade.None) switch
      {
        MeltGrade.Skillup => $"Skill-up eligible ({b.SkillupColor?.ToString() ?? "eligible"})",
        MeltGrade.Measured when b.MeltAttempts > 0 =>
          $"Avg {MoneyText.Gil(b.MeltAverage)} gil across {b.MeltAttempts} desynth{(b.MeltAttempts == 1 ? "" : "s")}",
        MeltGrade.Measured when scores?.Melt is long mv => $"{MoneyText.Gil(mv)} gil yield",
        MeltGrade.Prior when scores?.Melt is long est => $"~{MoneyText.Gil(est)} gil baseline estimate",
        _ when scores?.Melt is long mv => $"~{MoneyText.Gil(mv)} gil estimate",
        _ => "No desynth yield history",
      };
      facts.Add(new ReviewFact("Desynth", meltLine));
    }

    var floorParts = new List<string>(2);
    if (b.Doors.Gc && b.SealValue is int seals && seals > 0)
    {
      var gcGil = scores?.Gc is long gs ? $" (~{MoneyText.Gil(gs)} gil)" : "";
      floorParts.Add($"GC {MoneyText.Gil(seals)} seals{gcGil}");
    }
    if (b.Doors.Vendor && scores?.Vendor is long vend && vend > 0)
      floorParts.Add($"Vendor {MoneyText.Gil(vend)} gil");
    if (floorParts.Count > 0)
      facts.Add(new ReviewFact("Floor Exits", string.Join(" | ", floorParts)));

    return facts;
  }

  private static bool IsEstimatedScore(RoutingExit exit, MeltGrade meltGrade) => exit switch
  {
    RoutingExit.Vendor => false,
    RoutingExit.Desynth => meltGrade != MeltGrade.Measured,
    _ => true,
  };

  private static List<ReviewFact> BuildStandingFacts(ReviewStandingInput s)
  {
    var facts = new List<ReviewFact>(5);

    if (s.CurrentAsk is long ask && ask > 0)
    {
      var where = s.RetainerName.Length > 0 ? $" at {s.RetainerName}" : "";
      facts.Add(new ReviewFact("Listed", $"Asking {MoneyText.Gil(ask)} gil{where}"));
    }

    if (s.RelistPreview is long relist && relist > 0)
      facts.Add(new ReviewFact("Relist", $"Suggested relist ~{MoneyText.Gil(relist)} gil"));
    else if (s.FloorPrice is long fl && fl > 0 && s.FloorBindingLabel.Length > 0)
      facts.Add(new ReviewFact("Floor", $"{MoneyText.Gil(fl)} gil ({s.FloorBindingLabel})"));

    AddMarketFacts(facts, s.CheapestCompetitiveAsk, s.CompetitiveAskCount, s.GoingRate, s.SaleCount, velocity: null);
    AddYourLastSaleFact(facts, s.LastSalePrice, s.LastSaleAgeDays);

    var alts = new List<string>(3);
    if (s.Doors.Desynth && s.Scores?.Melt is long mv)
    {
      alts.Add((s.Scores.Value.MeltGrade) switch
      {
        MeltGrade.Skillup => "Desynth Skill-up",
        MeltGrade.Prior => $"Desynth ~{MoneyText.Gil(mv)}",
        _ => $"Desynth {MoneyText.Gil(mv)}",
      });
    }
    if (s.Doors.Gc && s.Scores?.Gc is long gv)
      alts.Add($"GC ~{MoneyText.Gil(gv)}");
    if (s.Doors.Vendor && s.VendorPrice > 0)
      alts.Add($"Vendor {MoneyText.Gil(s.VendorPrice)}");
    if (alts.Count > 0)
      facts.Add(new ReviewFact("Alternatives", string.Join(" | ", alts)));

    return facts;
  }

  private static bool AddMarketFacts(
    List<ReviewFact> facts,
    long? cheapestAsk,
    int competitiveCount,
    long? goingRate,
    int saleCount,
    double? velocity)
  {
    var emitted = false;
    if (cheapestAsk is long ask && ask > 0)
    {
      var countSuffix = competitiveCount > 0 ? $" ({competitiveCount} competitive)" : "";
      facts.Add(new ReviewFact("Cheapest ask", $"{MoneyText.Gil(ask)} gil{countSuffix}"));
      emitted = true;
    }

    if (goingRate is long rate && rate > 0)
    {
      var saleSuffix = saleCount > 0 ? $" ({saleCount} {(saleCount == 1 ? "sale" : "sales")})" : "";
      var line = $"~{MoneyText.Gil(rate)} gil{saleSuffix}";
      if (velocity is double v && v > 0)
        line += $", ~{v.ToString("0.##", CultureInfo.InvariantCulture)}/day";
      facts.Add(new ReviewFact("Recent sales", line));
      emitted = true;
    }
    else if (velocity is double v && v > 0)
    {
      facts.Add(new ReviewFact("Recent sales", $"~{v.ToString("0.##", CultureInfo.InvariantCulture)}/day"));
      emitted = true;
    }

    return emitted;
  }

  private static void AddYourLastSaleFact(List<ReviewFact> facts, int lastSalePrice, int? lastSaleAgeDays)
  {
    if (lastSalePrice <= 0) return;
    var age = lastSaleAgeDays is int d ? $" ({Durations.DayAge(d)})" : "";
    facts.Add(new ReviewFact("Your last sale", $"{MoneyText.Gil(lastSalePrice)} gil{age}"));
  }

  /// <summary>
  /// Returns the next row key after <paramref name="decidedKey"/> inside <paramref name="visibleEyeKeys"/>,
  /// staying on <paramref name="decidedKey"/> when it is the last item, or null if not found.
  /// </summary>
  internal static string? NextEyeSelection(IReadOnlyList<string> visibleEyeKeys, string decidedKey)
  {
    var idx = IndexOfKey(visibleEyeKeys, decidedKey);
    if (idx < 0) return null;
    return idx + 1 < visibleEyeKeys.Count ? visibleEyeKeys[idx + 1] : visibleEyeKeys[idx];
  }

  /// <summary>
  /// Returns the next row key inside <paramref name="visibleEyeKeys"/> after removing
  /// <paramref name="removedKey"/> from <c>Needs Eye</c>, stepping back to the previous row when
  /// removing the last one, or null when not found or when it was the sole <c>Needs Eye</c> row.
  /// </summary>
  internal static string? NextEyeSelectionAfterRemoval(IReadOnlyList<string> visibleEyeKeys, string removedKey)
  {
    var idx = IndexOfKey(visibleEyeKeys, removedKey);
    if (idx < 0 || visibleEyeKeys.Count <= 1) return null;
    return idx + 1 < visibleEyeKeys.Count ? visibleEyeKeys[idx + 1] : visibleEyeKeys[idx - 1];
  }

  /// <summary>
  /// Keeps <paramref name="currentKey"/> if still present in <paramref name="currentVisibleKeys"/>;
  /// otherwise selects the row at the prior visible index (clamped), never resetting to row 0 unless empty or prior index was 0.
  /// </summary>
  internal static string? ResolveSelection(
    string? currentKey,
    IReadOnlyList<string> previousVisibleKeys,
    IReadOnlyList<string> currentVisibleKeys)
  {
    if (currentVisibleKeys.Count == 0) return null;
    if (currentKey is not null && IndexOfKey(currentVisibleKeys, currentKey) >= 0)
      return currentKey;

    var priorIdx = currentKey is not null ? IndexOfKey(previousVisibleKeys, currentKey) : -1;
    if (priorIdx < 0) return currentVisibleKeys[0];

    var clamped = Math.Clamp(priorIdx, 0, currentVisibleKeys.Count - 1);
    return currentVisibleKeys[clamped];
  }

  private static int IndexOfKey(IReadOnlyList<string> keys, string target)
  {
    for (var i = 0; i < keys.Count; i++)
      if (string.Equals(keys[i], target, StringComparison.Ordinal))
        return i;
    return -1;
  }

  /// <summary>
  /// Extracts dreamer-free cheapest competitive ask, competitive ask count, going rate, and
  /// sale count from <paramref name="census"/> for Review detail market facts.
  /// </summary>
  internal static ReviewMarketInfo MarketSummaryFromCensus(in LaneCensus census)
  {
    long? cheapest = census.Competitors > 0 && census.CompetitorFloor is long cf && cf > 0 ? cf : null;
    var compCount = cheapest.HasValue ? census.Competitors : 0;
    long? goingRate = census.Median is double m && m > 0 ? (long)Math.Round(m) : null;
    return new ReviewMarketInfo(cheapest, compCount, goingRate, census.SaleCount);
  }
}
