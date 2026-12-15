using System;
using System.Collections.Generic;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using ECommons.DalamudServices;
using Scrooge.Rounds;

namespace Scrooge.Windows
{
  /// <summary>
  /// Thin Run Log transcript window: renders cached <see cref="RunLogSession"/> state
  /// and forwards run log writes and Round carry commands without owning lifecycle side effects.
  /// </summary>
  internal class RunLogWindow : Window
  {
    private static readonly string[] FilterLabels = ["All", "Changes", "Warnings", "Skipped"];

    private bool _autoScroll = true;
    private string _searchFilter = "";
    private int _outcomeFilter;

    private readonly RunLogSession _logSession = new(Plugin.Clock, BankLines);
    private RunData? _lastRunData;
    private bool _hasPillCache;
    private RunLogCounts _cachedPillCounts;
    private readonly List<(string Label, System.Numerics.Vector4 Tint)> _cachedPills = [];

    private RunData? Run => Plugin.CurrentRun ?? _lastRunData;

    /// <summary>Live and carried transcript entries visible for the current run or Round.</summary>
    internal IEnumerable<ILogItem> VisibleLogEntries() => _logSession.GetVisibleEntries();

    /// <summary>Cached end-of-Round summary digest computed from visible transcript entries.</summary>
    internal RoundSummaryData GetRoundSummary() => _logSession.GetRoundSummary();

    /// <summary>Begins carrying and optional banking of chapters for a new Round.</summary>
    public void HoldForRound(long runId = 0)
    {
      _lastRunData = null;
      _logSession.HoldForRound(runId);
    }

    /// <summary>Restores a persisted Round's banked transcript lines and resumes holding.</summary>
    public void RehydrateForRound(long runId, IReadOnlyList<RoundLogLine> banked)
    {
      _lastRunData = null;
      _logSession.RehydrateForRound(runId, banked);
    }

    /// <summary>Stops Round carry and banking while leaving the finished Round's book visible.</summary>
    public void ReleaseRoundHold() => _logSession.ReleaseRoundHold();

    /// <summary>Shows the most recent ended Round's banked book when nothing is on screen.</summary>
    public void ShowEndedBook(IReadOnlyList<RoundLogLine> banked)
    {
      if (Plugin.CurrentRun != null || _lastRunData != null)
        return;

      _logSession.ShowEndedBook(banked);
    }

    /// <summary>Appends a one-line Round note under <paramref name="stage"/> when holding.</summary>
    public void AddRoundNote(RoundStage stage, string note)
      => _logSession.AddRoundNote(stage, note, Plugin.Configuration.EnableLedger);

    /// <summary>Begins Run Log tracking for <paramref name="run"/> when ledger logging is enabled.</summary>
    public void BeginRun(RunData run)
    {
      var enableLedger = Plugin.Configuration.EnableLedger;
      _logSession.StartRun(run.Log, enableLedger);
      if (!enableLedger)
      {
        _lastRunData = null;
        return;
      }

      _lastRunData = run;
      WindowName = _logSession.IsHolding ? "Scrooge - Run Log (this Round)" : RunLogSession.TitleOf(run.Log);
      IsOpen = true;
    }

    /// <summary>Updates the active retainer context even when transcript logging is disabled so pricing/standing keys stay accurate.</summary>
    public void SetCurrentRetainer(string retainerName)
    {
      if (Plugin.CurrentRun is { } current)
      {
        current.CurrentRetainer = retainerName;
        return;
      }

      if (Plugin.Configuration.EnableLedger)
        _logSession.SetCurrentRetainer(retainerName);
    }

    /// <summary>Adds an item entry to the log when ledger logging is enabled.</summary>
    public void AddEntry(ItemOutcome outcome, string itemName, string message, string? hover = null, uint itemId = 0, bool isHq = false)
    {
      if (!Plugin.Configuration.EnableLedger)
        return;

      if (Run is { } run)
        run.AddLogEntry(outcome, itemName, message, hover, itemId, isHq);
      else
        _logSession.AddEntry(outcome, itemName, message, hover, itemId, isHq, enableLedger: true);
    }

    /// <summary>Adds a voice-composed item entry to the log when ledger logging is enabled.</summary>
    public void AddEntry(ItemOutcome outcome, string itemName, VoiceLine voice)
      => AddEntry(outcome, itemName, voice.Line, voice.Hover);

    /// <summary>Records a live desynth yield sub-row when ledger logging is enabled.</summary>
    public void OnYieldCaptured(DesynthYield yield)
    {
      if (!Plugin.Configuration.EnableLedger)
        return;

      var run = Run;
      if (run == null || run.Mode != RunMode.Desynth || run.IsComplete)
        return;

      var value = (long)(GilStorage.GetLastSalePrice(yield.YieldItemId, yield.YieldIsHq) ?? 0) * yield.YieldQty;
      run.AddYieldEntry(GilTracker.GetItemName(yield.YieldItemId), yield.YieldQty, yield.YieldIsHq, value);
    }

    /// <summary>Increments the adjusted counter when ledger logging is enabled.</summary>
    public void IncrementAdjusted()
    {
      if (!Plugin.Configuration.EnableLedger)
        return;

      Run?.Log.IncrementAdjusted();
    }

    /// <summary>Increments the held counter when ledger logging is enabled.</summary>
    public void IncrementHeld()
    {
      if (!Plugin.Configuration.EnableLedger)
        return;

      Run?.Log.IncrementHeld();
    }

    /// <summary>Adds to the running total of listed gil when ledger logging is enabled.</summary>
    public void AddListingValue(long gil)
    {
      if (!Plugin.Configuration.EnableLedger)
        return;

      Run?.Log.AddListingValue(gil);
    }

    /// <summary>Tracks a vendor sale for the run summary when ledger logging is enabled.</summary>
    public void AddVendorSale(long gil)
    {
      if (!Plugin.Configuration.EnableLedger)
        return;

      Run?.Log.AddVendorSale(gil);
    }

    /// <summary>Completes transcript tracking and adopts the finished chapter when ledger logging is enabled.</summary>
    public void CompleteRun(RunData? run = null)
    {
      var target = run ?? Run;
      if (target == null)
        return;

      var enableLedger = Plugin.Configuration.EnableLedger;
      if (enableLedger)
        _lastRunData = target;
      else if (ReferenceEquals(_lastRunData, target))
        _lastRunData = null;
      _logSession.CompleteRun(target.Log, target.ItemsProcessed, enableLedger);
    }

    /// <summary>Sets the total expected item count for the run.</summary>
    public void SetTotalItems(int total)
    {
      if (Run is { } run)
        run.TotalItems = total;
    }

    /// <summary>Marks one item as processed.</summary>
    public void IncrementProcessed() => Run?.Beat();

    /// <summary>Cancels transcript tracking and adopts the partial chapter when ledger logging is enabled.</summary>
    public void CancelRun(RunData? run = null)
    {
      var target = run ?? Run;
      if (target == null)
        return;

      var enableLedger = Plugin.Configuration.EnableLedger;
      if (enableLedger)
        _lastRunData = target;
      else if (ReferenceEquals(_lastRunData, target))
        _lastRunData = null;
      _logSession.CancelRun(target.Log, enableLedger);
    }

    /// <summary>Initializes the Run Log window shell.</summary>
    public RunLogWindow() : base("Scrooge - Run Log")
    {
      SizeConstraints = new WindowSizeConstraints
      {
        MinimumSize = new(440, 280),
        MaximumSize = new(1400, 1000)
      };
      Size = new System.Numerics.Vector2(620, 480);
      SizeCondition = ImGuiCond.FirstUseEver;
      IsOpen = false;
    }

    public override void Draw()
    {
      Plugin.Accountant.EnsureRoundRestored();
      var run = Run;
      var visible = _logSession.GetVisibleEntries();
      var logEntryCount = _logSession.LogEntryCount;
      var conductor = Plugin.Accountant.Conductor;
      var roundActive = conductor.RoundLive;
      var deck = conductor.Deck;
      var atReview = deck is { } d
        ? roundActive && conductor.CurrentDisplayStage(conductor.Plan.Offer(d.HasWork, RoundConductor.LocationSatisfied)) == RoundStage.Triage
        : roundActive
          && !conductor.Plan.IsDone(RoundStage.Triage)
          && !RoundConductor.AnyRunBusy()
          && !conductor.Plan.Halted
          && (conductor.Plan.Mode == RoundMode.RepriceListings
            ? conductor.Plan.IsDone(RoundStage.Pinch) && (run?.StandingItems.Count ?? 0) > 0
            : conductor.Plan.IsDone(RoundStage.Recon));
      var reviewCount = roundActive
        ? (deck is { } ds
          ? (ds.NeedsEyeCount > 0 ? ds.NeedsEyeCount : ds.FlaggedStandingCount)
          : (run?.StandingItems.Count ?? 0))
        : (run?.StandingItems.Count ?? 0);
      var reviewState = RunLogReviewState.Resolve(new RunLogReviewInputs(
        RoundLive: roundActive,
        RoundEnded: conductor.RoundEnded,
        TriageDone: conductor.Plan.IsDone(RoundStage.Triage),
        AtReview: atReview,
        ReviewItemCount: reviewCount,
        RunComplete: run is { IsComplete: true }));

      // Compact Counting House top header card
      if (CountingHouseUi.BeginAutoCard("##runLogHeader", 88f))
      {
        var modeBadge = roundActive
          ? (conductor.Plan.Mode == RoundMode.RepriceListings ? "Reprice Listings" : "Full Round")
          : (run is not null ? RunLogSession.LabelOf(run.Log) : "Run Log");
        var badgeColor = roundActive ? ScroogeColors.Header : ScroogeColors.Muted;

        var isWalletHalt = roundActive
          && conductor.Plan.Halted
          && WalletHalt.IsWalletHalt(conductor.Plan.HaltStage, conductor.Plan.CurrentHalt?.Message);
        var hasVisibleSections = visible.Count > 0 && _logSession.GetVisibleSections("", 0).Count > 0;
        var (statusKind, statusText) = RunLogStatus.Resolve(new RunLogStatusInputs(
          RoundLive: roundActive,
          RoundHalted: conductor.Plan.Halted,
          IsWalletHalt: isWalletHalt,
          HasRun: run is not null,
          RunComplete: run is { IsComplete: true },
          RunState: run?.Lifecycle.State ?? RunState.Idle,
          RunRunning: run is { RunStopwatch.IsRunning: true },
          NeedsReviewBadge: reviewState.NeedsReviewBadge,
          HasVisibleEntries: hasVisibleSections));
        var statusColor = statusKind switch
        {
          RunLogStatusKind.Cancelled or RunLogStatusKind.Stalled => ScroogeColors.Spent,
          RunLogStatusKind.Running or RunLogStatusKind.Paused or RunLogStatusKind.NeedsReview => ScroogeColors.Amber,
          RunLogStatusKind.Complete => ScroogeColors.Earned,
          _ => ScroogeColors.Muted,
        };

        CountingHouseUi.DrawBadge(modeBadge, badgeColor);
        ImGui.SameLine();
        CountingHouseUi.DrawBadge(statusText, statusColor);

        ImGui.SameLine();
        ImGui.TextDisabled($"{logEntryCount} {(logEntryCount == 1 ? "entry" : "entries")}");

        if (run is { TotalItems: > 0 })
        {
          ImGui.SameLine();
          ImGui.TextDisabled($"|  {run.ItemsProcessed}/{run.TotalItems}");
        }

        if (run is { IsComplete: true })
        {
          var elapsedStr = Durations.Clock(run.RunStopwatch.Elapsed);
          ImGui.SameLine();
          ImGui.TextDisabled($"|  {elapsedStr}");
        }
        else if (run is { TotalItems: > 0 } && run.RunStopwatch.IsRunning)
        {
          var eta = run.Lifecycle.Eta(Plugin.Clock.UtcDateTime());
          var etaStr = eta is { } t ? $"~{Durations.Clock(t)}" : "calculating...";
          ImGui.SameLine();
          ImGui.TextDisabled($"|  ETA {etaStr}");
        }

        var summary = _logSession.GetSummaryCounts();
        if (summary.HasAny)
        {
          ImGui.Spacing();
          DrawSummaryCountPills(summary);
        }

        if (reviewState.ShowBanner)
        {
          ImGui.Spacing();
          if (CountingHouseUi.BeginInsetBox("##runLogNeedsReview", height: 0f, estimatedHeight: 34f, borderOverride: ScroogeColors.Amber))
          {
            ImGui.AlignTextToFramePadding();
            var reviewText = reviewState.PendingCount > 0
              ? $"{reviewState.PendingCount} {(reviewState.PendingCount == 1 ? "item needs" : "items need")} Review"
              : "Ready for Review";
            ImGui.TextColored(ScroogeColors.Amber, reviewText);
            ImGui.SameLine();
            if (ImGui.SmallButton("Open Rounds###runLogOpenRounds"))
              Plugin.OpenRoundDoor();
          }
          CountingHouseUi.EndInsetBox();
        }

        ImGui.Spacing();
        var availW = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemWidth(Math.Clamp(availW * 0.42f, 140f, 260f));
        ImGui.InputTextWithHint("##runLogSearch", "Filter items or notes...", ref _searchFilter, 64);
        ImGui.SameLine();
        CountingHouseUi.DrawPillBar("runLogFilter", FilterLabels, ref _outcomeFilter);
      }
      CountingHouseUi.EndAutoCard();

      ImGui.Spacing();

      var footerHeight = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y + 6f;
      var scrollHeight = Math.Max(90f, ImGui.GetContentRegionAvail().Y - footerHeight);

      if (CountingHouseUi.BeginScrollInsetBox("##runLogTranscript", scrollHeight))
      {
        if (visible.Count == 0 && run == null)
        {
          ImGui.TextDisabled("No run transcript yet.");
        }
        else if (visible.Count == 0)
        {
          ImGui.TextDisabled("No activity logged yet.");
        }
        else
        {
          var sections = _logSession.GetVisibleSections(_searchFilter, _outcomeFilter);
          if (sections.Count == 0)
          {
            ImGui.TextDisabled("No log entries match your filter.");
          }
          else
          {
            foreach (var section in sections)
            {
              if (ImGui.CollapsingHeader(section.HeaderLabel, ImGuiTreeNodeFlags.DefaultOpen))
              {
                DrawFeedEntries(section.Entries, "");
              }
            }
          }

          if (_autoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 20f)
            ImGui.SetScrollHereY(1.0f);
        }
      }
      CountingHouseUi.EndScrollInsetBox();

      // Footer
      ImGui.Separator();
      ImGui.Checkbox("Auto-scroll", ref _autoScroll);
      ImGui.SameLine();
      ImGui.BeginDisabled(Plugin.CurrentRun != null);
      if (ImGui.Button("Clear"))
      {
        _lastRunData = null;
        _logSession.Clear();
      }
      if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        ImGui.SetTooltip("Clears this window view. Saved history in the database stays intact.");
      ImGui.EndDisabled();

      var buttonsW = CountingHouseUi.ButtonWidth("Gil Dashboard")
        + ImGui.GetStyle().ItemSpacing.X
        + CountingHouseUi.ButtonWidth("Copy All");
      CountingHouseUi.AlignRightOnLine(buttonsW, minGap: 12f, wrapIfTight: false);

      if (ImGui.Button("Gil Dashboard"))
        Plugin.GilDashboard.IsOpen = true;

      ImGui.SameLine();
      if (ImGui.Button("Copy All"))
        ImGui.SetClipboardText(CopyAllText());
    }

    private static void BankLines(long runId, IReadOnlyList<RoundLogLine> lines)
    {
      var store = Plugin.RoundLogStore;
      if (store == null || runId <= 0 || lines.Count == 0)
        return;

      try
      {
        store.Append(runId, lines);
      }
      catch (Exception ex)
      {
        Svc.Log.Warning($"[Round] Failed to bank a transcript chapter: {ex.Message}");
      }
    }

    private void DrawSummaryCountPills(RunLogCounts summary)
    {
      if (!_hasPillCache || _cachedPillCounts != summary)
      {
        _cachedPills.Clear();
        if (summary.Repriced > 0) _cachedPills.Add(($"{MoneyText.Gil(summary.Repriced)} Repriced", ScroogeColors.Earned));
        if (summary.Held > 0) _cachedPills.Add(($"{MoneyText.Gil(summary.Held)} Held", ScroogeColors.Amber));
        if (summary.Listed > 0) _cachedPills.Add(($"{MoneyText.Gil(summary.Listed)} Listed", ScroogeColors.Earned));
        if (summary.Vendored > 0) _cachedPills.Add(($"{MoneyText.Gil(summary.Vendored)} Vendored", ScroogeColors.Earned));
        if (summary.Desynthed > 0) _cachedPills.Add(($"{MoneyText.Gil(summary.Desynthed)} Desynthed", ScroogeColors.Muted));
        if (summary.Gc > 0) _cachedPills.Add(($"{MoneyText.Gil(summary.Gc)} GC", ScroogeColors.Earned));
        _cachedPillCounts = summary;
        _hasPillCache = true;
      }

      for (var i = 0; i < _cachedPills.Count; i++)
      {
        if (i > 0) ImGui.SameLine();
        var (pillText, tint) = _cachedPills[i];
        CountingHouseUi.DrawBadge(pillText, tint);
      }
    }

    /// <summary>
    /// Shared Counting House renderer for recent activity entries, used by both
    /// the slim <see cref="RunLogWindow"/> transcript well and the active Round
    /// pane's live activity feed.
    /// </summary>
    internal static void DrawFeedEntries(IEnumerable<ILogItem> entries, string emptyText)
    {
      var any = false;
      var inSummaryBlock = false;
      foreach (var item in entries)
      {
        any = true;
        switch (item)
        {
          case RunEntry runEntry:
            if (runEntry.EventType == RunEvent.Start)
            {
              inSummaryBlock = false;
              ImGui.Spacing();
              ImGui.TextColored(ScroogeColors.Muted, $"--- {Format.SanitizeDisplayText(runEntry.Message)} ---");
            }
            else if (runEntry.EventType == RunEvent.End)
            {
              if (!inSummaryBlock)
              {
                ImGui.Spacing();
                ImGui.Separator();
                inSummaryBlock = true;
              }
              ImGui.TextDisabled(Format.SanitizeDisplayText(runEntry.Message));
            }
            else if (runEntry.EventType == RunEvent.Summary)
            {
              if (!inSummaryBlock)
              {
                ImGui.Spacing();
                ImGui.Separator();
                inSummaryBlock = true;
              }
              ImGui.Indent(12f);
              ImGui.TextColored(ScroogeColors.Info, Format.SanitizeDisplayText(runEntry.Message));
              ImGui.Unindent(12f);
            }
            break;

          case RetainerHeader header:
            inSummaryBlock = false;
            ImGui.Spacing();
            ImGui.TextColored(ScroogeColors.Header, $"[{Format.SanitizeDisplayText(header.RetainerName)}]");
            break;

          case LogEntry entry:
          {
            inSummaryBlock = false;
            var color = entry.Outcome switch
            {
              ItemOutcome.Skipped => ScroogeColors.Spent,
              ItemOutcome.Warned => ScroogeColors.Protected,
              ItemOutcome.NoData => ScroogeColors.Amber,
              ItemOutcome.VendorSold => ScroogeColors.Earned,
              ItemOutcome.TurnedIn => ScroogeColors.Earned,
              ItemOutcome.Banned => ScroogeColors.Banned,
              ItemOutcome.Desynthed => ScroogeColors.Muted,
              ItemOutcome.Unlocked => ScroogeColors.Earned,
              ItemOutcome.CrazySkipped => ScroogeColors.Info,
              ItemOutcome.EmptyBoard => ScroogeColors.Earned,
              ItemOutcome.LaneHeld => ScroogeColors.Amber,
              ItemOutcome.PremiumFromNq => ScroogeColors.Earned,
              ItemOutcome.Reconned => ScroogeColors.Info,
              ItemOutcome.PostedFromRecon => ScroogeColors.Earned,
              ItemOutcome.Listed => ScroogeColors.Earned,
              ItemOutcome.RepriceCapped => ScroogeColors.Earned,
              _ => ScroogeColors.TextPrimary,
            };
            ImGui.PushStyleColor(ImGuiCol.Text, color);
            ImGui.TextWrapped($"{Format.SanitizeDisplayText(entry.ItemName)} - {Format.SanitizeDisplayText(entry.Message)}");
            ImGui.PopStyleColor();
            if (!string.IsNullOrWhiteSpace(entry.Hover))
              CountingHouseUi.WrappedTooltipIfHovered(Format.SanitizeDisplayText(entry.Hover));
            break;
          }

          case YieldEntry yield:
          {
            var label = Format.Hq(yield.YieldName, yield.IsHq);
            var qty = yield.Qty > 1 ? $"{yield.Qty}x " : "";
            var value = yield.Value > 0 ? $"  (~{MoneyText.Gil(yield.Value)}g)" : "";
            ImGui.Indent(12f);
            ImGui.TextColored(ScroogeColors.Muted, $"-> {qty}{label}{value}");
            ImGui.Unindent(12f);
            break;
          }
        }
      }

      if (!any && !string.IsNullOrEmpty(emptyText))
        ImGui.TextDisabled(emptyText);
    }

    /// <summary>
    /// Builds the full clipboard and transcript export text through <see cref="RunLogText.Build"/>
    /// (also invoked via reflection by Bench; keep signature stable).
    /// </summary>
    internal string CopyAllText()
    {
      var run = Run;
      var rail = Plugin.Accountant.Conductor.RoundRail();
      return _logSession.BuildCopyText(
        rail?.Rows,
        rail?.Halt,
        run is { IsComplete: true } ? run.StandingItems.Count : 0);
    }
  }
}
