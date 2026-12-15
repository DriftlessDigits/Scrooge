using System;
using System.Collections.Generic;
using Scrooge.Windows;

namespace Scrooge;

/// <summary>
/// Holds all per-run business state: the current item, run statistics, price cache,
/// log entries, and triage data. Owned by the run executors, read by RunLogWindow for
/// display. Replaces scattered state across RunLogWindow, ItemPricingPipeline,
/// and Communicator.
///
/// Lifecycle: created at run start, populated during the run, read after run ends.
/// A new RunData is created for each run - no reset needed.
/// </summary>
internal class RunData
{
  /// <summary>Pure transcript, counter, and version owner backing RunLogSession caches.</summary>
  internal RunLogRun Log { get; } = new(Plugin.Clock);

  // --- Run identity ---

  /// <summary>What kind of run this is.</summary>
  public RunMode Mode { get => Log.Mode; init => Log.Mode = value; }

  /// <summary>
  /// This is the TRIAGE executor's run - pulls, vendors and reprices off the
  /// Ledger's listed rows (the header's Go button, or the round's reprice stage).
  ///
  /// <para>It is deliberately NOT a RunMode value. <see cref="Mode"/> is the
  /// PRICING PIPELINE's concept, and a triage reprice must keep reading as
  /// <see cref="RunMode.Pinch"/> there - that is what routes it through the pinch
  /// price path (<see cref="PricingPass.Decide"/> asks for Pinch). This flag changes only how the
  /// run narrates.</para>
  /// </summary>
  public bool IsStandingRun { get => Log.IsStandingRun; init => Log.IsStandingRun = value; }

  /// <summary>The item currently being evaluated. Set before each item enters the pipeline.</summary>
  public PricingItem? CurrentItem { get; set; }

  /// <summary>Name of the retainer currently being processed.</summary>
  public string CurrentRetainer { get => Log.CurrentRetainer; set => Log.CurrentRetainer = value; }

  // --- Run statistics ---

  /// <summary>Items whose price actually MOVED (or were freshly listed, on a hawk).</summary>
  public int ItemsAdjusted { get => Log.ItemsAdjusted; set => Log.ItemsAdjusted = value; }

  /// <summary>Items evaluated and left standing at their ask.</summary>
  public int ItemsHeld { get => Log.ItemsHeld; set => Log.ItemsHeld = value; }

  /// <summary>Running total of gil value across all processed listings.</summary>
  public long TotalListingGil { get => Log.TotalListingGil; set => Log.TotalListingGil = value; }

  /// <summary>Number of items vendor-sold during the run.</summary>
  public int VendorSoldCount { get => Log.VendorSoldCount; set => Log.VendorSoldCount = value; }

  /// <summary>Total gil earned from vendor sales during the run.</summary>
  public long VendorSoldGil { get => Log.VendorSoldGil; set => Log.VendorSoldGil = value; }

  // --- Lifecycle ---
  // RunLifecycle owns run state, item counts, and ETA; properties below delegate
  // so no counter exists twice. 60s stall bound accommodates the MB retry ladder.

  /// <summary>The run-host lifecycle this run rides (state, progress, ETA, summary).</summary>
  internal RunLifecycle Lifecycle { get; } = new(TimeSpan.FromSeconds(60));

  /// <summary>Total items expected in this run (from pre-scan). Setter starts the lifecycle when idle.</summary>
  public int TotalItems
  {
    get => Lifecycle.Total;
    set => Lifecycle.SetTotal(value, RunValueUnit.Gil, Plugin.Clock.UtcDateTime(),
      seededMsPerItem: Plugin.Configuration?.AvgMsPerItem ?? 0);
  }

  /// <summary>Items processed so far (success or skip). Advance with <see cref="Beat"/>.</summary>
  public int ItemsProcessed => Lifecycle.Done;

  /// <summary>Whether the run has ended (complete or cancelled). Set via <see cref="MarkComplete"/>/<see cref="MarkCancelled"/>.</summary>
  public bool IsComplete => Lifecycle.IsTerminal;

  /// <summary>One item processed. Starts the lifecycle if the path never declared a total (desynth).</summary>
  public void Beat()
  {
    var now = Plugin.Clock.UtcDateTime();
    Lifecycle.EnsureRunning(RunValueUnit.Gil, now);
    Lifecycle.RecordProgress(1, 0, now);
  }

  // --- Bell run registers ---
  // Both registers live on the run rendered by the progress readout, formatted as
  // "N listed, ~gil asked · M vendored" with each clause shown when non-zero.

  /// <summary>How many rows this run has put on the board.</summary>
  public int ListedCount { get; private set; }

  /// <summary>The gil this run has ASKED across those listings (ask x stack) -
  /// a would-earn, never summed with earned gil (first law).</summary>
  public long GilAsked { get; private set; }

  /// <summary>One listing posted: count it and bank its ask.</summary>
  public void RecordListed(long unitAsk, int quantity)
  {
    ListedCount++;
    GilAsked += unitAsk * Math.Max(1, quantity);
  }

  /// <summary>Records vendor gil earned on this run's lifecycle so the progress gauge displays it.</summary>
  public void RecordVendored(long gil)
  {
    var now = Plugin.Clock.UtcDateTime();
    Lifecycle.EnsureRunning(RunValueUnit.Gil, now);
    Lifecycle.RecordProgress(0, gil, now);
  }

  /// <summary>The run finished its work. Safe on never-started paths (starts then completes).</summary>
  public void MarkComplete()
  {
    var now = Plugin.Clock.UtcDateTime();
    Lifecycle.EnsureRunning(RunValueUnit.Gil, now);
    Lifecycle.Complete(now);
    Log.MarkComplete();
  }

  /// <summary>The player cancelled. Safe on never-started paths.</summary>
  public void MarkCancelled()
  {
    var now = Plugin.Clock.UtcDateTime();
    Lifecycle.EnsureRunning(RunValueUnit.Gil, now);
    Lifecycle.Cancel(now);
    Log.MarkComplete();
  }

  /// <summary>
  /// FK into desynth_runs.id while a desynth run is in flight. Null for
  /// non-desynth runs and outside any run.
  /// </summary>
  public long? DesynthRunId { get; set; }

  // --- Timing ---

  /// <summary>Tracks total run duration (display + the AvgMsPerItem persistence blend), on the one clock's millisecond count.</summary>
  internal RunTimer RunStopwatch { get; } = new(Plugin.Clock);

  // --- Price cache (survives across items within a run) ---

  /// <summary>
  /// Cache of item name → calculated price. Allows skipping MB queries for
  /// items already priced in this run. Replaces _cachedPrices on ItemPricingPipeline.
  /// </summary>
  public Dictionary<string, int?> CachedPrices { get; } = [];

  // --- Log entries ---

  /// <summary>All log entries for the run (items, retainer headers, run events).</summary>
  public IReadOnlyList<ILogItem> LogEntries => Log.Entries;

  // --- Log methods ---

  /// <summary>Adds an item entry to the log, inserting a retainer header if needed.</summary>
  public void AddLogEntry(ItemOutcome outcome, string itemName, string message, string? hover = null, uint itemId = 0, bool isHq = false)
  {
    if (Plugin.Configuration is { EnableLedger: false })
      return;

    Log.AddLogEntry(outcome, itemName, message, hover, itemId, isHq);
  }

  /// <summary>Adds a run-level event entry (start, end, summary).</summary>
  public void AddRunEntry(RunEvent eventType, string message)
    => Log.AddRunEntry(eventType, message, Plugin.Configuration?.EnableLedger ?? true);

  /// <summary>Running total of desynth material value this run (cached last-sale prices).</summary>
  public long MaterialsValueGil { get => Log.MaterialsValueGil; set => Log.MaterialsValueGil = value; }

  /// <summary>Adds a desynth yield sub-row and accumulates its cached value.</summary>
  public void AddYieldEntry(string yieldName, int qty, bool isHq, long value)
  {
    if (Plugin.Configuration is { EnableLedger: false })
      return;

    Log.AddYieldEntry(yieldName, qty, isHq, value);
  }

  // --- Summary ---

  /// <summary>Number of items skipped due to rule violations.</summary>
  public int SkippedCount => Log.SkippedCount;

  /// <summary>Number of items with no MB data.</summary>
  public int NoDataCount => Log.NoDataCount;

  /// <summary>Count of log entries with the given outcome. Powers the per-type lane summary lines.</summary>
  public int CountOutcome(ItemOutcome outcome) => Log.CountOutcome(outcome);

  // --- Standing listings (Phase 2) ---

  /// <summary>Collected PricingItems for skipped/error results. Powers the post-run triage UI.</summary>
  public List<PricingItem> StandingItems { get; } = [];

  /// <summary>Checks if a PricingResult should be collected for triage review.</summary>
  public static bool IsStandingResult(PricingResult result) => result switch
  {
    PricingResult.BelowFloor => true,
    PricingResult.CapBlocked => true,
    PricingResult.LaneHeld => true,
    PricingResult.NoData => true,
    _ => false,
  };
}
