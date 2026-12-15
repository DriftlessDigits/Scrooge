using System;
using System.Collections.Generic;
using System.Globalization;
using Scrooge.Windows;

namespace Scrooge;

/// <summary>
/// Pure per-run transcript buffer, counters, and mutation version for a single run.
/// </summary>
internal sealed class RunLogRun
{
  private readonly IClock _clock;
  private readonly List<ILogItem> _entries = [];
  private string _lastRetainerHeader = "";
  private RunMode _mode;
  private bool _isStandingRun;
  private string _currentRetainer = "";
  private int _itemsAdjusted;
  private int _itemsHeld;
  private long _totalListingGil;
  private int _vendorSoldCount;
  private long _vendorSoldGil;
  private long _materialsValueGil;
  private bool _isComplete;
  private int _version;

  /// <summary>Creates a run transcript backed by <paramref name="clock"/>.</summary>
  internal RunLogRun(IClock clock)
  {
    _clock = clock ?? throw new ArgumentNullException(nameof(clock));
  }

  /// <summary>What kind of run this is.</summary>
  public RunMode Mode
  {
    get => _mode;
    set
    {
      if (_mode == value) return;
      _mode = value;
      _version++;
    }
  }

  /// <summary>True when this run executes standing Review actions.</summary>
  public bool IsStandingRun
  {
    get => _isStandingRun;
    set
    {
      if (_isStandingRun == value) return;
      _isStandingRun = value;
      _version++;
    }
  }

  /// <summary>Name of the retainer currently being processed.</summary>
  public string CurrentRetainer
  {
    get => _currentRetainer;
    set
    {
      var next = value ?? "";
      if (string.Equals(_currentRetainer, next, StringComparison.Ordinal)) return;
      _currentRetainer = next;
      _version++;
    }
  }

  /// <summary>Items whose price moved or that were freshly listed.</summary>
  public int ItemsAdjusted
  {
    get => _itemsAdjusted;
    set
    {
      if (_itemsAdjusted == value) return;
      _itemsAdjusted = value;
      _version++;
    }
  }

  /// <summary>Items evaluated and left standing at their ask.</summary>
  public int ItemsHeld
  {
    get => _itemsHeld;
    set
    {
      if (_itemsHeld == value) return;
      _itemsHeld = value;
      _version++;
    }
  }

  /// <summary>Running total of gil value across all processed listings.</summary>
  public long TotalListingGil
  {
    get => _totalListingGil;
    set
    {
      if (_totalListingGil == value) return;
      _totalListingGil = value;
      _version++;
    }
  }

  /// <summary>Number of items vendor-sold during the run.</summary>
  public int VendorSoldCount
  {
    get => _vendorSoldCount;
    set
    {
      if (_vendorSoldCount == value) return;
      _vendorSoldCount = value;
      _version++;
    }
  }

  /// <summary>Total gil earned from vendor sales during the run.</summary>
  public long VendorSoldGil
  {
    get => _vendorSoldGil;
    set
    {
      if (_vendorSoldGil == value) return;
      _vendorSoldGil = value;
      _version++;
    }
  }

  /// <summary>Running total of desynth material value this run.</summary>
  public long MaterialsValueGil
  {
    get => _materialsValueGil;
    set
    {
      if (_materialsValueGil == value) return;
      _materialsValueGil = value;
      _version++;
    }
  }

  /// <summary>True once the run has reached a terminal state.</summary>
  public bool IsComplete => _isComplete;

  /// <summary>All log entries written for this run in insertion order.</summary>
  public IReadOnlyList<ILogItem> Entries => _entries;

  /// <summary>Monotonic mutation counter used by <see cref="RunLogSession"/> to invalidate cached views.</summary>
  internal int Version => _version;

  /// <summary>Number of items skipped due to rule violations.</summary>
  public int SkippedCount => CountOutcome(ItemOutcome.Skipped);

  /// <summary>Number of items with no market board data.</summary>
  public int NoDataCount => CountOutcome(ItemOutcome.NoData);

  /// <summary>Counts log entries matching <paramref name="outcome"/>.</summary>
  public int CountOutcome(ItemOutcome outcome)
  {
    var count = 0;
    foreach (var item in _entries)
    {
      if (item is LogEntry entry && entry.Outcome == outcome)
        count++;
    }
    return count;
  }

  /// <summary>Adds an item entry, inserting a retainer header first when the active retainer changes.</summary>
  public void AddLogEntry(
    ItemOutcome outcome, string itemName, string message,
    string? hover = null, uint itemId = 0, bool isHq = false)
  {
    if (_currentRetainer != _lastRetainerHeader && !string.IsNullOrEmpty(_currentRetainer))
    {
      _entries.Add(new RetainerHeader(_currentRetainer) { WrittenAt = _clock.UtcNow });
      _lastRetainerHeader = _currentRetainer;
    }

    _entries.Add(new LogEntry(outcome, _currentRetainer, itemName, message)
    {
      WrittenAt = _clock.UtcNow,
      Hover = hover,
      ItemId = itemId,
      IsHq = isHq,
    });
    _version++;
  }

  /// <summary>Adds a run-level event entry when <paramref name="enableLedger"/> is true.</summary>
  public void AddRunEntry(RunEvent eventType, string message, bool enableLedger = true)
  {
    if (!enableLedger)
      return;

    _entries.Add(new RunEntry(eventType, message) { WrittenAt = _clock.UtcNow });
    _version++;
  }

  /// <summary>Adds a desynth yield sub-row and accumulates its cached material value.</summary>
  public void AddYieldEntry(string yieldName, int qty, bool isHq, long value)
  {
    _entries.Add(new YieldEntry(yieldName, qty, isHq, value) { WrittenAt = _clock.UtcNow });
    _materialsValueGil += value;
    _version++;
  }

  /// <summary>Increments <see cref="ItemsAdjusted"/>.</summary>
  public void IncrementAdjusted()
  {
    _itemsAdjusted++;
    _version++;
  }

  /// <summary>Increments <see cref="ItemsHeld"/>.</summary>
  public void IncrementHeld()
  {
    _itemsHeld++;
    _version++;
  }

  /// <summary>Adds <paramref name="gil"/> to <see cref="TotalListingGil"/>.</summary>
  public void AddListingValue(long gil)
  {
    _totalListingGil += gil;
    _version++;
  }

  /// <summary>Records one vendor sale and accumulates <paramref name="gil"/>.</summary>
  public void AddVendorSale(long gil)
  {
    _vendorSoldCount++;
    _vendorSoldGil += gil;
    _version++;
  }

  /// <summary>Marks this run complete for transcript summary calculations.</summary>
  public void MarkComplete()
  {
    if (_isComplete)
      return;

    _isComplete = true;
    _version++;
  }
}

/// <summary>One pre-filtered collapsible stage chapter ready for steady-frame Run Log rendering.</summary>
internal sealed record RunLogRenderedSection(
  string Key,
  string Title,
  int HeaderCount,
  IReadOnlyList<ILogItem> Entries,
  string HeaderLabel);

/// <summary>
/// Pure Run Log session model owning active/carried transcript state, stage banking,
/// Round carry lifecycle, and O(1) cached derivations for steady-frame UI rendering.
/// </summary>
internal sealed class RunLogSession
{
  private readonly IClock _clock;
  private readonly Action<long, IReadOnlyList<RoundLogLine>>? _bankLines;
  private readonly RunLogCarry<ILogItem> _carry = new();

  private RunLogRun? _activeRun;
  private RunLogRun? _lastRun;
  private RunLogRun? _carriedRun;
  private long _runId;
  private string _bankStage = "";
  private int _sessionRevision;

  // Cached visible snapshot (invalidated on sessionRevision, currentRunVersion, or carried match).
  private IReadOnlyList<ILogItem>? _cachedVisibleEntries;
  private int _cachedLogEntryCount;
  private int _cachedSessionRevision = -1;
  private int _cachedRunVersion = -1;
  private bool _cachedSameAsCarried;
  private int _cacheRevision;

  // Cached filtered sections (invalidated on cacheRevision, trimmedQuery, outcomeFilter).
  private IReadOnlyList<RunLogRenderedSection>? _cachedSections;
  private int _cachedSectionsRevision = -1;
  private string _cachedSectionsQuery = "";
  private int _cachedSectionsOutcomeFilter = -1;

  // Cached summary badge counts (invalidated on cacheRevision and live counters).
  private bool _hasCachedSummaryCounts;
  private RunLogCounts _cachedSummaryCounts;
  private int _cachedCountsRevision = -1;
  private int _cachedLiveAdjusted = -1;
  private int _cachedLiveHeld = -1;
  private int _cachedLiveListed = -1;

  // Cached Round digest (invalidated on cacheRevision).
  private RoundSummaryData? _cachedRoundSummary;
  private int _cachedRoundSummaryRevision = -1;

  /// <summary>
  /// Creates a pure Run Log session using <paramref name="clock"/> for timestamps and optional
  /// <paramref name="bankLines"/> callback for persisting adopted Round chapters.
  /// </summary>
  internal RunLogSession(
    IClock clock,
    Action<long, IReadOnlyList<RoundLogLine>>? bankLines = null)
  {
    _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    _bankLines = bankLines;
  }

  /// <summary>True while accumulating chapters across a multi-stage Round.</summary>
  internal bool IsHolding => _carry.Holding;

  /// <summary>Total item <see cref="LogEntry"/> rows currently visible in the transcript.</summary>
  internal int LogEntryCount
  {
    get
    {
      EnsureVisibleCache(out _);
      return _cachedLogEntryCount;
    }
  }

  /// <summary>The active or most recently completed transcript run.</summary>
  internal RunLogRun? CurrentRun => _activeRun ?? _lastRun;

  /// <summary>Human-readable transcript label for <paramref name="run"/>.</summary>
  internal static string LabelOf(RunLogRun run) => run.IsStandingRun ? "Retainer Updates" : run.Mode switch
  {
    RunMode.Coffer => "Venture Coffers",
    RunMode.Gc => "GC Turn-in",
    RunMode.Desynth => "Desynth",
    RunMode.Hawk => "Retainer Listings",
    RunMode.Recon => "Bag Scan",
    _ => "Listings",
  };

  /// <summary>Run Log window title for <paramref name="run"/> when outside a Round.</summary>
  internal static string TitleOf(RunLogRun run) => run.IsStandingRun ? "Scrooge - Run Log (Retainers)" : run.Mode switch
  {
    RunMode.Coffer => "Scrooge - Run Log (Coffers)",
    RunMode.Gc => "Scrooge - Run Log (GC Turn-in)",
    RunMode.Desynth => "Scrooge - Run Log (Desynth)",
    RunMode.Hawk => "Scrooge - Run Log (Retainers)",
    RunMode.Recon => "Scrooge - Run Log (Bag Scan)",
    _ => "Scrooge - Run Log (Listings)",
  };

  /// <summary>Maps <paramref name="run"/> to the Round stage key used for pace banking, or null when unmapped.</summary>
  internal static RoundStage? StageForRate(RunLogRun run)
  {
    if (run.IsStandingRun) return RoundStage.BellRun;
    return run.Mode switch
    {
      RunMode.Pinch => RoundStage.Pinch,
      RunMode.Hawk => RoundStage.BellRun,
      RunMode.Desynth => RoundStage.Desynth,
      RunMode.Gc => RoundStage.TurnIn,
      RunMode.Recon => RoundStage.Recon,
      _ => null,
    };
  }

  /// <summary>Filters <paramref name="items"/> by search text and outcome pill while preserving owning retainer headers.</summary>
  internal static IReadOnlyList<ILogItem> FilterTranscript(
    IReadOnlyList<ILogItem> items, string search, int outcomeFilter)
  {
    var query = (search ?? "").Trim();
    if (query.Length == 0 && outcomeFilter == 0)
      return items;

    var result = new List<ILogItem>(items.Count);
    RetainerHeader? pendingHeader = null;
    var headerEmitted = false;

    foreach (var item in items)
    {
      switch (item)
      {
        case RunEntry re:
          if (re.EventType is RunEvent.Start or RunEvent.End or RunEvent.Summary
              && (query.Length == 0 || re.Message.Contains(query, StringComparison.OrdinalIgnoreCase))
              && outcomeFilter == 0)
          {
            result.Add(re);
          }
          pendingHeader = null;
          headerEmitted = false;
          break;

        case RetainerHeader rh:
          pendingHeader = rh;
          headerEmitted = false;
          break;

        case LogEntry le:
          if (!RunLogFilter.Matches(le, query, outcomeFilter)) break;
          if (pendingHeader is not null && !headerEmitted)
          {
            result.Add(pendingHeader);
            headerEmitted = true;
          }
          result.Add(le);
          break;

        case YieldEntry ye:
          if (outcomeFilter != 0) break;
          if (query.Length > 0 && !ye.YieldName.Contains(query, StringComparison.OrdinalIgnoreCase)) break;
          if (pendingHeader is not null && !headerEmitted)
          {
            result.Add(pendingHeader);
            headerEmitted = true;
          }
          result.Add(ye);
          break;
      }
    }

    return result;
  }

  /// <summary>Begins carrying and optionally banking chapters for a new Round.</summary>
  internal void HoldForRound(long runId = 0)
  {
    _runId = runId;
    _carry.WriteThrough = runId > 0 && _bankLines is not null ? BankEntries : null;
    _carry.Hold();
    _activeRun = null;
    _carriedRun = null;
    _lastRun = null;
    _sessionRevision++;
  }

  /// <summary>Restores a persisted Round's banked transcript lines and resumes holding without re-banking them.</summary>
  internal void RehydrateForRound(long runId, IReadOnlyList<RoundLogLine> banked)
  {
    _runId = runId;
    _carry.WriteThrough = runId > 0 && _bankLines is not null ? BankEntries : null;
    var restored = new List<ILogItem>(banked.Count);
    foreach (var line in banked)
      restored.Add(RoundLogEntry.Restore(line));
    _carry.Rehydrate(restored);
    _activeRun = null;
    _carriedRun = null;
    _lastRun = null;
    _sessionRevision++;
  }

  /// <summary>Ends Round carry and banking while leaving the finished Round's book readable.</summary>
  internal void ReleaseRoundHold()
  {
    _carry.Release();
    _carry.WriteThrough = null;
    _runId = 0;
    _sessionRevision++;
  }

  /// <summary>Displays the most recent ended Round's banked book when no run or carried transcript is present.</summary>
  internal void ShowEndedBook(IReadOnlyList<RoundLogLine> banked)
  {
    if (_carry.Entries.Count > 0 || _activeRun != null || _lastRun != null)
      return;

    var restored = new List<ILogItem>(banked.Count);
    foreach (var line in banked)
      restored.Add(RoundLogEntry.Restore(line));
    _carry.Rehydrate(restored);
    _carry.Release();
    _carry.WriteThrough = null;
    _runId = 0;
    _carriedRun = null;
    _sessionRevision++;
  }

  /// <summary>Appends a one-line Round note under <paramref name="stage"/> when holding and ledger logging is enabled.</summary>
  internal void AddRoundNote(RoundStage stage, string note, bool enableLedger = true)
  {
    if (!enableLedger || !_carry.Holding)
      return;

    _bankStage = stage.ToString();
    _carry.Adopt([new RunEntry(RunEvent.Summary, note) { WrittenAt = _clock.UtcNow }]);
    _sessionRevision++;
  }

  /// <summary>Starts a transcript session for <paramref name="run"/> when <paramref name="enableLedger"/> is true.</summary>
  internal void StartRun(RunLogRun run, bool enableLedger = true)
  {
    if (!enableLedger)
      return;

    // Backstop adoption if a prior mid-round run finished without calling CompleteRun/CancelRun.
    if (_lastRun is { } prior)
      AdoptChapter(prior);

    // Outside a Round, the next standalone run supersedes any prior standing book.
    if (!_carry.Holding)
    {
      _carry.Clear();
      _carriedRun = null;
    }

    _activeRun = run;
    _lastRun = run;
    run.AddRunEntry(RunEvent.Start, $"{LabelOf(run)} Started - {FormatClockTime(_clock.UtcNow)}", enableLedger: true);
    _sessionRevision++;
  }

  /// <summary>Creates and starts a <see cref="RunLogRun"/> for tests.</summary>
  internal RunLogRun StartRun(RunMode mode, bool isStandingRun = false, bool enableLedger = true)
  {
    var run = new RunLogRun(_clock)
    {
      Mode = mode,
      IsStandingRun = isStandingRun,
    };
    StartRun(run, enableLedger);
    return run;
  }

  /// <summary>Updates the active retainer name on the current transcript run.</summary>
  internal void SetCurrentRetainer(string retainerName)
  {
    if (CurrentRun is { } run)
      run.CurrentRetainer = retainerName;
  }

  /// <summary>Appends an item log row when <paramref name="enableLedger"/> is true.</summary>
  internal void AddEntry(
    ItemOutcome outcome, string itemName, string message,
    string? hover = null, uint itemId = 0, bool isHq = false, bool enableLedger = true)
  {
    if (!enableLedger || CurrentRun is not { } run)
      return;

    run.AddLogEntry(outcome, itemName, message, hover, itemId, isHq);
  }

  /// <summary>Appends a voice-composed item log row when <paramref name="enableLedger"/> is true.</summary>
  internal void AddEntry(ItemOutcome outcome, string itemName, VoiceLine voice, bool enableLedger = true)
    => AddEntry(outcome, itemName, voice.Line, voice.Hover, enableLedger: enableLedger);

  /// <summary>Appends a desynth yield sub-row while an active desynth run is open and ledger logging is enabled.</summary>
  internal void AddYield(string yieldName, int qty, bool isHq, long value, bool enableLedger = true)
  {
    if (!enableLedger)
      return;

    if (CurrentRun is not { } run || run.Mode != RunMode.Desynth || run.IsComplete)
      return;

    run.AddYieldEntry(yieldName, qty, isHq, value);
  }

  /// <summary>Increments the adjusted counter when <paramref name="enableLedger"/> is true.</summary>
  internal void IncrementAdjusted(bool enableLedger = true)
  {
    if (!enableLedger || CurrentRun is not { } run)
      return;

    run.IncrementAdjusted();
  }

  /// <summary>Increments the held counter when <paramref name="enableLedger"/> is true.</summary>
  internal void IncrementHeld(bool enableLedger = true)
  {
    if (!enableLedger || CurrentRun is not { } run)
      return;

    run.IncrementHeld();
  }

  /// <summary>Accumulates total listing gil when <paramref name="enableLedger"/> is true.</summary>
  internal void AddListingValue(long gil, bool enableLedger = true)
  {
    if (!enableLedger || CurrentRun is not { } run)
      return;

    run.AddListingValue(gil);
  }

  /// <summary>Accumulates a vendor sale count and gil total when <paramref name="enableLedger"/> is true.</summary>
  internal void AddVendorSale(long gil, bool enableLedger = true)
  {
    if (!enableLedger || CurrentRun is not { } run)
      return;

    run.AddVendorSale(gil);
  }

  /// <summary>Writes completion marker and mode summaries, then adopts the chapter when holding.</summary>
  internal void CompleteRun(RunLogRun? run, int itemsProcessed, bool enableLedger = true)
    => FinishRun(run, itemsProcessed, writeSummary: true, enableLedger);

  /// <summary>Marks <paramref name="run"/> complete and adopts its partial chapter when holding and ledger logging is enabled.</summary>
  internal void CancelRun(RunLogRun? run = null, bool enableLedger = true)
    => FinishRun(run, itemsProcessed: 0, writeSummary: false, enableLedger);

  private void FinishRun(RunLogRun? run, int itemsProcessed, bool writeSummary, bool enableLedger)
  {
    var target = run ?? _activeRun;
    if (target == null)
      return;

    target.MarkComplete();
    if (ReferenceEquals(_activeRun, target))
      _activeRun = null;

    if (!enableLedger)
    {
      // Drop any matching prior reference so toggling Keep Run Log off mid-run never retroactively banks later.
      if (ReferenceEquals(_lastRun, target))
        _lastRun = null;
      _sessionRevision++;
      return;
    }

    if (!writeSummary && !HasBodyEntries(target))
    {
      if (ReferenceEquals(_lastRun, target))
        _lastRun = null;
      _sessionRevision++;
      return;
    }

    _lastRun = target;
    if (writeSummary)
      WriteCompletionSummaries(target, itemsProcessed);
    AdoptChapter(target);
    _sessionRevision++;
  }

  /// <summary>Clears the visible transcript while preserving Round holding state.</summary>
  internal void Clear()
  {
    _activeRun = null;
    _lastRun = null;
    _carry.Clear();
    _carriedRun = null;
    _sessionRevision++;
  }

  /// <summary>Returns the cached visible transcript entries (carried book followed by any unadopted live run).</summary>
  internal IReadOnlyList<ILogItem> GetVisibleEntries() => EnsureVisibleCache(out _);

  /// <summary>Returns pre-filtered collapsible stage sections with <see cref="RunEvent.Start"/> stripped.</summary>
  internal IReadOnlyList<RunLogRenderedSection> GetVisibleSections(string searchFilter, int outcomeFilter)
  {
    var visible = EnsureVisibleCache(out var cacheRevision);
    var trimmedQuery = (searchFilter ?? "").Trim();

    if (_cachedSections is not null
        && _cachedSectionsRevision == cacheRevision
        && _cachedSectionsOutcomeFilter == outcomeFilter
        && string.Equals(_cachedSectionsQuery, trimmedQuery, StringComparison.Ordinal))
    {
      return _cachedSections;
    }

    if (visible.Count == 0)
    {
      _cachedSections = Array.Empty<RunLogRenderedSection>();
    }
    else
    {
      var rawSections = RunLogStageSections.Group(visible);
      var hasFilter = trimmedQuery.Length > 0 || outcomeFilter != 0;
      var rendered = new List<RunLogRenderedSection>(rawSections.Count);

      var hasLiveActive = _activeRun is { IsComplete: false };
      for (var i = 0; i < rawSections.Count; i++)
      {
        var section = rawSections[i];
        var childEntries = StripStartEntries(section.Entries);
        if (hasFilter)
        {
          var filtered = FilterTranscript(childEntries, trimmedQuery, outcomeFilter);
          if (filtered.Count == 0)
            continue;
          var headerCount = CountFilteredEntries(filtered);
          rendered.Add(new RunLogRenderedSection(
            section.Key,
            section.Title,
            headerCount,
            filtered,
            FormatSectionHeaderLabel(section.Key, section.Title, headerCount)));
        }
        else
        {
          // Skip empty Start-only chapters (e.g. an immediate cancel with zero logged entries)
          // unless they represent the currently active in-progress run at the tail.
          if (childEntries.Count == 0 && !(hasLiveActive && i == rawSections.Count - 1))
            continue;

          rendered.Add(new RunLogRenderedSection(
            section.Key,
            section.Title,
            section.Count,
            childEntries,
            FormatSectionHeaderLabel(section.Key, section.Title, section.Count)));
        }
      }

      _cachedSections = rendered.Count == 0
        ? Array.Empty<RunLogRenderedSection>()
        : rendered.ToArray();
    }

    _cachedSectionsRevision = cacheRevision;
    _cachedSectionsQuery = trimmedQuery;
    _cachedSectionsOutcomeFilter = outcomeFilter;
    return _cachedSections;
  }

  /// <summary>Returns cached summary pill counts across visible entries plus live in-progress counters.</summary>
  internal RunLogCounts GetSummaryCounts()
  {
    var visible = EnsureVisibleCache(out var cacheRevision);
    var run = CurrentRun;
    var livePinch = run is { IsComplete: false } && run.Mode == RunMode.Pinch && !run.IsStandingRun;
    var liveHawk = run is { IsComplete: false } && run.Mode == RunMode.Hawk;
    var liveAdjusted = livePinch ? run!.ItemsAdjusted : 0;
    var liveHeld = livePinch ? run!.ItemsHeld : 0;
    var liveListed = liveHawk ? run!.ItemsAdjusted : 0;

    if (_hasCachedSummaryCounts
        && _cachedCountsRevision == cacheRevision
        && _cachedLiveAdjusted == liveAdjusted
        && _cachedLiveHeld == liveHeld
        && _cachedLiveListed == liveListed)
    {
      return _cachedSummaryCounts;
    }

    _cachedSummaryCounts = RunLogSummary.Compute(visible, liveAdjusted, liveHeld, liveListed);
    _cachedCountsRevision = cacheRevision;
    _cachedLiveAdjusted = liveAdjusted;
    _cachedLiveHeld = liveHeld;
    _cachedLiveListed = liveListed;
    _hasCachedSummaryCounts = true;
    return _cachedSummaryCounts;
  }

  /// <summary>Returns cached end-of-Round summary digest computed from visible transcript entries.</summary>
  internal RoundSummaryData GetRoundSummary()
  {
    var visible = EnsureVisibleCache(out var cacheRevision);
    if (_cachedRoundSummary is not null && _cachedRoundSummaryRevision == cacheRevision)
      return _cachedRoundSummary;

    _cachedRoundSummary = RoundSummary.Build(visible);
    _cachedRoundSummaryRevision = cacheRevision;
    return _cachedRoundSummary;
  }

  /// <summary>Builds the full clipboard and capsule transcript text through <see cref="RunLogText.Build"/>.</summary>
  internal string BuildCopyText(IReadOnlyList<RailRow>? rail, RoundHalt? halt, int rulingsOwed)
    => RunLogText.Build(rail, halt, GetVisibleEntries(), rulingsOwed);

  private IReadOnlyList<ILogItem> EnsureVisibleCache(out int cacheRevision)
  {
    var run = CurrentRun;
    var runVersion = run?.Version ?? 0;
    var sameAsCarried = run is not null && ReferenceEquals(run, _carriedRun);

    if (_cachedVisibleEntries is not null
        && _cachedSessionRevision == _sessionRevision
        && _cachedRunVersion == runVersion
        && _cachedSameAsCarried == sameAsCarried)
    {
      cacheRevision = _cacheRevision;
      return _cachedVisibleEntries;
    }

    IReadOnlyList<ILogItem> snapshot;
    if (run is null || sameAsCarried)
    {
      snapshot = CopyToArray(_carry.Entries);
    }
    else if (_carry.Entries.Count == 0)
    {
      snapshot = CopyToArray(run.Entries);
    }
    else
    {
      var combined = new ILogItem[_carry.Entries.Count + run.Entries.Count];
      for (var i = 0; i < _carry.Entries.Count; i++)
        combined[i] = _carry.Entries[i];
      for (var i = 0; i < run.Entries.Count; i++)
        combined[_carry.Entries.Count + i] = run.Entries[i];
      snapshot = combined;
    }

    var logCount = 0;
    foreach (var item in snapshot)
    {
      if (item is LogEntry)
        logCount++;
    }

    _cachedVisibleEntries = snapshot;
    _cachedLogEntryCount = logCount;
    _cachedSessionRevision = _sessionRevision;
    _cachedRunVersion = runVersion;
    _cachedSameAsCarried = sameAsCarried;
    _cacheRevision++;
    cacheRevision = _cacheRevision;
    return snapshot;
  }

  private void BankEntries(IReadOnlyList<ILogItem> entries)
  {
    if (_bankLines is null || _runId <= 0 || entries.Count == 0)
      return;

    var lines = new List<RoundLogLine>(entries.Count);
    foreach (var entry in entries)
    {
      if (RoundLogEntry.Flatten(entry, _bankStage) is { } line)
        lines.Add(line);
    }

    if (lines.Count > 0)
      _bankLines(_runId, lines);
  }

  private void AdoptChapter(RunLogRun run)
  {
    if (!_carry.Holding || ReferenceEquals(run, _carriedRun) || !HasBodyEntries(run))
      return;

    _bankStage = StageForRate(run)?.ToString() ?? "Round";
    _carry.Adopt(run.Entries);
    _carriedRun = run;
  }

  private void WriteCompletionSummaries(RunLogRun run, int itemsProcessed)
  {
    var isHawkRun = run.Mode == RunMode.Hawk;
    var isDesynthRun = run.Mode == RunMode.Desynth;
    var isGcRun = run.Mode == RunMode.Gc;
    var isCofferRun = run.Mode == RunMode.Coffer;
    var isReconRun = run.Mode == RunMode.Recon;
    var isStandingRun = run.IsStandingRun;

    run.AddRunEntry(RunEvent.End, $"{LabelOf(run)} Complete - {FormatClockTime(_clock.UtcNow)}");
    run.AddRunEntry(RunEvent.Summary, isCofferRun
      ? $"{itemsProcessed} coffer{(itemsProcessed == 1 ? "" : "s")} opened"
      : isGcRun
        ? $"{itemsProcessed} turned in"
        : isDesynthRun
          ? $"{itemsProcessed} desynthed"
          : isReconRun
            ? $"{run.CountOutcome(ItemOutcome.Reconned)} decision{(run.CountOutcome(ItemOutcome.Reconned) == 1 ? "" : "s")} banked"
          : isHawkRun
            ? $"{run.ItemsAdjusted} listed"
            : isStandingRun
              ? $"{itemsProcessed} worked"
              : run.ItemsAdjusted > 0 && run.ItemsHeld > 0
                ? $"{run.ItemsAdjusted} repriced, {run.ItemsHeld} held"
                : run.ItemsHeld > 0
                  ? $"{run.ItemsHeld} held"
                  : $"{run.ItemsAdjusted} repriced");

    if (isDesynthRun && run.MaterialsValueGil > 0)
      run.AddRunEntry(RunEvent.Summary, $"~{MoneyText.Gil(run.MaterialsValueGil)} gil in materials (cached prices)");

    if (isStandingRun && run.VendorSoldCount > 0)
      run.AddRunEntry(RunEvent.Summary, $"{run.VendorSoldCount} vendor-sold for {MoneyText.Gil(run.VendorSoldGil)} gil");

    if (!isDesynthRun && !isGcRun && !isCofferRun && !isStandingRun && !isReconRun)
    {
      if (run.SkippedCount > 0)
        run.AddRunEntry(RunEvent.Summary, $"{run.SkippedCount} skipped");
      if (run.NoDataCount > 0)
        run.AddRunEntry(RunEvent.Summary, $"{run.NoDataCount} no data");

      AddLaneSummary(run, ItemOutcome.CrazySkipped, "items stepped past crashers",
        "item stepped past crashers");
      if (RunLogVoice.EmptyBoardSummary(isHawkRun, run.CountOutcome(ItemOutcome.EmptyBoard)) is { } emptySummary)
        run.AddRunEntry(RunEvent.Summary, emptySummary);
      AddHeldSummary(run);
      AddLaneSummary(run, ItemOutcome.PremiumFromNq, "HQ priced off its NQ history");
      AddLaneSummary(run, ItemOutcome.Warned, "warnings waiting on you",
        "warning waiting on you");
      AddLaneSummary(run, ItemOutcome.RepriceCapped, "climbs capped to one step",
        "climb capped to one step");
      AddLaneSummary(run, ItemOutcome.PostedFromRecon, "posted from banked bag scan");

      if (run.VendorSoldCount > 0)
        run.AddRunEntry(RunEvent.Summary, $"{run.VendorSoldCount} vendor-sold for {MoneyText.Gil(run.VendorSoldGil)} gil");

      run.AddRunEntry(RunEvent.Summary, RunLogVoice.ListingTotalSummary(isHawkRun, run.TotalListingGil));
    }
  }

  private static void AddLaneSummary(
    RunLogRun run, ItemOutcome outcome, string label, string? singular = null)
  {
    var n = run.CountOutcome(outcome);
    if (n > 0)
      run.AddRunEntry(RunEvent.Summary, $"{n} {(n == 1 ? singular ?? label : label)}");
  }

  private static void AddHeldSummary(RunLogRun run)
  {
    var held = new List<string>();
    foreach (var item in run.Entries)
    {
      if (item is LogEntry { Outcome: ItemOutcome.LaneHeld } entry)
        held.Add(entry.Message);
    }
    if (held.Count == 0)
      return;

    run.AddRunEntry(RunEvent.Summary, RunLogVoice.HeldRollup(held));
  }

  private static IReadOnlyList<ILogItem> CopyToArray(IReadOnlyList<ILogItem> source)
  {
    if (source.Count == 0)
      return Array.Empty<ILogItem>();

    var copy = new ILogItem[source.Count];
    for (var i = 0; i < source.Count; i++)
      copy[i] = source[i];
    return copy;
  }

  private static bool HasBodyEntries(RunLogRun run)
  {
    foreach (var item in run.Entries)
    {
      if (item is not RunEntry { EventType: RunEvent.Start })
        return true;
    }
    return false;
  }

  private static IReadOnlyList<ILogItem> StripStartEntries(IReadOnlyList<ILogItem> entries)
  {
    var list = new List<ILogItem>(entries.Count);
    foreach (var item in entries)
    {
      if (item is not RunEntry { EventType: RunEvent.Start })
        list.Add(item);
    }
    return list.Count == 0 ? Array.Empty<ILogItem>() : list.ToArray();
  }

  private static int CountFilteredEntries(IReadOnlyList<ILogItem> filtered)
  {
    var logCount = 0;
    var fallbackCount = 0;
    foreach (var item in filtered)
    {
      if (item is LogEntry)
        logCount++;
      else if (item is YieldEntry or RunEntry)
        fallbackCount++;
    }
    return logCount > 0 ? logCount : fallbackCount;
  }

  private static string FormatSectionHeaderLabel(string key, string title, int count)
  {
    var sanitized = string.IsNullOrEmpty(title)
      ? title
      : title.Replace('\u2014', '-').Replace("\u2192", "->");
    return $"{sanitized} ({count})###{key}";
  }

  private static string FormatClockTime(DateTimeOffset utcNow)
    => utcNow.LocalDateTime.ToString("h:mm tt", CultureInfo.InvariantCulture);
}
