using Dalamud.Bindings.ImGui;
using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Scrooge.Board;
using Scrooge.Rounds;

namespace Scrooge.Windows;

/// <summary>
/// Live Round and idle/report view orchestration inside <see cref="AccountantWindow"/>.
/// Shares one <see cref="RoundPlan.Offer"/> result per frame between the top stepper, active
/// pane, and bottom verb bar so displayed stage state and available actions always agree.
/// </summary>
internal sealed partial class AccountantWindow
{
  /// <summary>
  /// Routes the Rounds window between the idle Hawk Wares checklist, active multi-step Wizard,
  /// and post-Round Summary report via <see cref="AccountantPlan.ScreenFor"/>.
  /// </summary>
  private void DrawRoundScreen(List<InboxRow> standingRows, DeckState? deck, bool nothingHere)
  {
    if (!_conductor.Plan.Active && !_conductor.RoundEnded && ColdStartCard.ShouldShow(_cache.HasRetainerScan))
      GilWindow.DrawColdStartCardPanel("##roundsColdStart");

    // The empty page is for an empty BOARD with no errand over it. A live Round or a
    // just-finished Round showing its completion report keeps its surface even when the Round
    // cleared every bag item and standing flag.
    if (nothingHere && !_conductor.Plan.Active && !_conductor.RoundEnded)
    {
      ImGui.TextDisabled("Nothing on the board - no routable gear in your bags and no open flags.");
      if (ImGui.Button("Refresh")) RefreshAll();
      return;
    }

    switch (AccountantPlan.ScreenFor(_conductor.Plan.Active, _conductor.RoundEnded))
    {
      case RoundScreen.Wizard:
        DrawWizard(standingRows, deck!.Value);
        return;
      case RoundScreen.Report:
        var waiting = deck is { } state ? WaitingWork(state) : WaitingTally.Clean;
        DrawCompletionReport(waiting, inline: true);
        return;
      default:
        DrawLaunchPreview(deck!.Value, standingRows.Count);
        return;
    }
  }

  /// <summary>
  /// THE WIZARD. Three vertically stacked regions across the full window width, each
  /// answering one question mid-errand:
  /// <list type="bullet">
  ///   <item><b>Top stepper</b> - where does the whole Round stand? Compact horizontal
  ///     stage chips with live or frozen counts, hover tooltips, clocks, and the overall
  ///     ETA / retainer return strip.</item>
  ///   <item><b>Main pane</b> - what am I looking at right now? Full-width Review with
  ///     side-by-side decision details, Desynth preview, or the active live progress card
  ///     and scrolling feed.</item>
  ///   <item><b>Bottom bar</b> - what can I press? The current step's verbs plus Round
  ///     utilities (Re-scan, Pause here, End round here).</item>
  /// </list>
  ///
  /// <para>The stepper and the pane never disagree because both read the same
  /// <see cref="RoundPlan.Offer"/> result computed once per frame here.</para>
  /// </summary>
  private void DrawWizard(List<InboxRow> standingRows, DeckState deck)
  {
    var offer = _conductor.Plan.Offer(deck.HasWork, RoundConductor.LocationSatisfied);
    var current = _conductor.CurrentDisplayStage(offer);
    var pane = AccountantPlan.PaneFor(_conductor.Plan.Halted, current);
    var step = _conductor.Plan.HaltStage ?? current;

    var rows = BuildRailRows(deck, current);
    var overallRemainingMs = StageRail.RemainingMs(rows);

    DrawTopStepper(pane, deck, rows, overallRemainingMs);
    ImGui.Spacing();

    var hasTopActionBar = pane is StepPane.Board or StepPane.Halt;
    if (hasTopActionBar)
    {
      DrawTopActionBar(pane, deck);
      ImGui.Spacing();
    }

    var anyBusy = RoundConductor.AnyRunBusy();
    var showsWalkCard = pane == StepPane.Run && step is { } runStep && !anyBusy
      && !(_conductor.MeltStaged && runStep == RoundStage.Desynth)
      && FlowPlan.Advance(_conductor.Plan.Active, _conductor.Plan.Halted, anyBusy,
           runStep, RoundConductor.LocationSatisfied(runStep)) == FlowAdvance.NameWalk;

    var barHeight = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y * 2f;
    if (showsWalkCard) barHeight += ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y * 3f;
    if (pane == StepPane.Run && offer is { Opportunistic: true } && !showsWalkCard)
      barHeight += ImGui.GetTextLineHeightWithSpacing() * 1.6f;

    var body = Math.Max(120f, ImGui.GetContentRegionAvail().Y - barHeight);

    if (ImGui.BeginChild("##accPane", new Vector2(0, body), false))
      DrawStepPane(pane, step, standingRows, deck);
    ImGui.EndChild();

    ImGui.Separator();
    DrawVerbBar(pane, step, deck, offer);
  }

  /// <summary>
  /// Top action bar rendered right beneath the stepper during Review and Halt so the
  /// primary Continue/Resume CTA sits at eye level right above the detail panel instead
  /// of hiding in the bottom-left corner of a wide 2-pane window.
  /// </summary>
  private void DrawTopActionBar(StepPane pane, DeckState deck)
  {
    var border = pane == StepPane.Halt ? ScroogeColors.Spent : ScroogeColors.CardActiveBorder;
    if (CountingHouseUi.BeginInsetBox("##accTopActionBar", height: 0f, estimatedHeight: 36f, borderOverride: border))
    {
      var statusText = _conductor.LookDoneAt is DateTimeOffset lookDone
        ? RoundResume.Line(lookDone.ToLocalTime(), Plugin.Clock.UtcNow.ToLocalTime(),
            _conductor.CachedDecisionsThisRun, deck.NeedsEyeCount)
        : (pane == StepPane.Halt ? "Round paused - press Resume to continue." : "Review your plan, then press Continue.");

      var padX = ImGui.GetStyle().FramePadding.X;
      var spacingX = ImGui.GetStyle().ItemSpacing.X;
      var rescanW = CountingHouseUi.ButtonWidth("Re-scan");
      var primaryLabel = pane == StepPane.Halt ? "Resume" : "Continue ->";
      var primaryPadX = Math.Max(14f, padX * 2f);
      var primaryW = ImGui.CalcTextSize(primaryLabel).X + primaryPadX * 2f;
      var buttonsW = rescanW + spacingX + primaryW;

      var availW = ImGui.GetContentRegionAvail().X;
      var textW = ImGui.CalcTextSize(statusText).X;

      ImGui.AlignTextToFramePadding();
      if (textW + spacingX * 2f + buttonsW <= availW)
      {
        ImGui.TextColored(ScroogeColors.Info, statusText);
        CountingHouseUi.AlignRightOnLine(buttonsW, spacingX * 2f);
      }
      else
      {
        ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Info);
        ImGui.TextWrapped(statusText);
        ImGui.PopStyleColor();
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), ImGui.GetContentRegionMax().X - buttonsW));
      }

      DrawReLookButton("Re-scan###roundReLookTop", small: false);

      ImGui.SameLine();
      ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(primaryPadX, ImGui.GetStyle().FramePadding.Y));
      if (pane == StepPane.Halt)
      {
        ImGui.PushStyleColor(ImGuiCol.Button, ScroogeColors.PillActiveBg);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ScroogeColors.CardActiveBorder);
        ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.TextPrimary);
        if (ImGui.Button("Resume###roundResume"))
          _choices.Make(new PlayerChoice.ResumeRound());
        ImGui.PopStyleColor(3);
      }
      else
      {
        DrawContinueVerb();
      }
      ImGui.PopStyleVar();
    }
    CountingHouseUi.EndInsetBox();
  }

  private List<RailRow> BuildRailRows(DeckState deck, RoundStage? current)
    => StageRail.Build(deck.CountOf, deck.HasWork, _conductor.Plan.IsDone,
      current, _conductor.Plan.HaltStage, RoundConductor.RateFor,
      RoundConductor.LiveRunEtaMs(), deck.PinchAsks,
      mode: _conductor.Plan.Mode,
      doneCountOf: s => _conductor.StageTally.GetValueOrDefault(s));

  private void DrawTopStepper(StepPane pane, DeckState deck,
    IReadOnlyList<RailRow> rows, long? overallRemainingMs)
  {
    if (CountingHouseUi.BeginAutoCard("##accStepper", estimatedHeight: 54f))
    {
      var maxLineRightX = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
      var spacingX = ImGui.GetStyle().ItemSpacing.X;
      var sepW = ImGui.CalcTextSize(">").X + spacingX * 2f;

      for (var i = 0; i < rows.Count; i++)
      {
        var row = rows[i];
        var doneCount = _conductor.StageTally.GetValueOrDefault(row.Stage);
        var noun = RoundPlan.StageName(row.Stage);
        var chipText = AccountantPlan.StepperChipText(row, noun, doneCount);
        var chipW = ImGui.CalcTextSize(chipText).X + 16f;

        if (i > 0)
        {
          var nextX = ImGui.GetItemRectMax().X + spacingX;
          if (nextX + sepW + chipW <= maxLineRightX)
          {
            ImGui.SameLine();
            ImGui.TextDisabled(">");
            ImGui.SameLine();
          }
        }

        DrawStepperChip(row, chipText, noun, doneCount, deck);
      }

      ImGui.Separator();
      DrawStepperMetaStrip(pane, deck, overallRemainingMs);
    }
    CountingHouseUi.EndAutoCard();
  }

  private void DrawStepperChip(RailRow row, string chipText, string noun, int doneCount, DeckState deck)
  {
    var (textCol, bgCol, borderCol) = row.State switch
    {
      RailState.Halted => (ScroogeColors.Spent, ScroogeColors.BanStripe, ScroogeColors.Spent),
      RailState.Done => (ScroogeColors.Earned, ScroogeColors.CurveFullTint, ScroogeColors.Earned),
      RailState.Current => (ScroogeColors.Amber, ScroogeColors.AmberOverlay, ScroogeColors.Amber),
      RailState.Empty => (new Vector4(ScroogeColors.Muted.X, ScroogeColors.Muted.Y, ScroogeColors.Muted.Z, ScroogeColors.Muted.W * 0.45f),
        ScroogeColors.PillInactiveBg, ScroogeColors.CardBorder),
      _ => (ScroogeColors.Muted, ScroogeColors.PillInactiveBg, ScroogeColors.CardBorder),
    };

    var textSize = ImGui.CalcTextSize(chipText);
    var size = new Vector2(textSize.X + 16f, textSize.Y + 6f);
    var p = ImGui.GetCursorScreenPos();
    var dl = ImGui.GetWindowDrawList();
    var borderTint = new Vector4(borderCol.X, borderCol.Y, borderCol.Z, row.State == RailState.Current ? 0.90f : 0.45f);

    dl.AddRectFilled(p, p + size, ImGui.ColorConvertFloat4ToU32(bgCol), 4f);
    dl.AddRect(p, p + size, ImGui.ColorConvertFloat4ToU32(borderTint), 4f);
    dl.AddText(new Vector2(p.X + 8f, p.Y + 3f), ImGui.ColorConvertFloat4ToU32(textCol), chipText);

    ImGui.Dummy(size);
    if (ImGui.IsItemHovered())
    {
      var tally = AccountantPlan.DoneTally(row.State, row.Stage, doneCount);
      var railDetail = AccountantPlan.RailLine(row, noun, tally).TrimStart();
      var tip = StageTooltip(row.Stage, deck);
      ImGui.SetTooltip(tip.Length > 0 ? $"{railDetail}\n{tip}" : railDetail);
    }
  }

  private void DrawStepperMetaStrip(StepPane pane, DeckState deck, long? overallRemainingMs)
  {
    var maxLineRightX = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
    var clocksLine = $"Prices as of last read ({RipenessSensors.HeaderClocks(_cache.LastFullScanAt, Plugin.Clock.UnixSeconds(), _cache.ReconLastBankedAt, _cache.ReconBankedCount)})";

    if (pane is StepPane.Board or StepPane.Halt)
    {
      ImGui.TextDisabled(clocksLine);
      ImGui.SameLine();
      if (ImGui.SmallButton("Refresh###hingeRefresh"))
        RefreshAll();
    }
    else
    {
      ImGui.TextColored(ScroogeColors.Header, StageRail.ModeHeaderText(deck.Mode, overallRemainingMs));
    }

    var returnSecs = Plugin.Game.SoonestVentureReturnSeconds(Plugin.Clock.UnixSeconds());
    var rightText = returnSecs is long secs
      ? StageRail.ReturnOnlyClockLine(secs)
      : (pane is StepPane.Board or StepPane.Halt && overallRemainingMs is long remMs
        ? StageRail.ModeHeaderText(deck.Mode, remMs)
        : null);

    if (rightText is null) return;

    var nextX = ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X * 2f;
    var rightW = ImGui.CalcTextSize(rightText).X;
    if (nextX + rightW <= maxLineRightX)
    {
      ImGui.SameLine();
      CountingHouseUi.RightAligned(rightText, disabled: true);
    }
    else
    {
      ImGui.TextDisabled(rightText);
    }

    if (returnSecs.HasValue && ImGui.IsItemHovered())
      ImGui.SetTooltip("Soonest venture return across your retainers.");
  }

  private void DrawStepPane(StepPane pane, RoundStage? step,
    List<InboxRow> standingRows, DeckState deck)
  {
    switch (pane)
    {
      case StepPane.Halt:
        DrawHaltPane(step, standingRows);
        break;
      case StepPane.Completion:
        DrawCompletionReport(WaitingWork(deck), inline: false);
        break;
      case StepPane.Board:
        DrawHingePane(standingRows);
        break;
      default:
        DrawRunPane(step!.Value, deck);
        break;
    }
  }

  private void DrawHaltPane(RoundStage? step, List<InboxRow> standingRows)
  {
    if (_conductor.Plan.CurrentHalt is not RoundHalt halt) return;

    ImGui.TextColored(ScroogeColors.Spent, $"{RoundPlan.StageName(halt.Stage)} - halted");
    ImGui.Separator();
    ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Spent);
    ImGui.TextWrapped(halt.Message);
    ImGui.PopStyleColor();

    if (step == RoundStage.Triage)
    {
      ImGui.Spacing();
      DrawHingePane(standingRows);
    }
  }

  /// <summary>
  /// Renders the Round completion summary (either inline <see cref="DrawRoundSummaryCard"/>
  /// with Done dismissal or fallback banner text), showing remaining unworked counts honestly
  /// without linking back into stale pre-scan Review queues.
  /// </summary>
  private void DrawCompletionReport(WaitingTally waiting, bool inline)
  {
    var summary = Plugin.RunLog.GetRoundSummary();
    if (inline && summary.HasContent)
    {
      DrawRoundSummaryCard(summary, waiting);
    }
    else
    {
      ImGui.PushStyleColor(ImGuiCol.Text,
        waiting.BookIsClean ? ScroogeColors.Earned : ScroogeColors.Amber);
      ImGui.TextWrapped(RoundBanner.Lead(waiting));
      ImGui.PopStyleColor();

      if (!waiting.BookIsClean)
      {
        ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Info);
        ImGui.TextWrapped(RoundBanner.Count(waiting));
        ImGui.PopStyleColor();
        var breakdown = RoundBanner.Breakdown(waiting);
        if (breakdown.Length > 0)
          ImGui.TextDisabled(breakdown);
      }

      if (!inline && !waiting.BookIsClean)
      {
        ImGui.Spacing();
        ImGui.TextWrapped("These remain for your next Round - Bag Scan will re-read them before you review.");
      }
    }

    if (!inline) return;

    ImGui.Spacing();
    ImGui.PushStyleColor(ImGuiCol.Button, ScroogeColors.PillActiveBg);
    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ScroogeColors.CardActiveBorder);
    ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.TextPrimary);
    if (ImGui.Button("Done###roundClose"))
    {
      _choices.Make(new PlayerChoice.DismissReport());
      IsOpen = false;
    }
    ImGui.PopStyleColor(3);
  }

  /// <summary>Renders the single-screen Principle B Review workspace.</summary>
  private void DrawHingePane(List<InboxRow> standingRows)
  {
    DrawReview(standingRows);
  }

  /// <summary>
  /// Renders the active stage card, <see cref="RunHostRender"/> live progress bar, hosted
  /// <see cref="DesynthPreviewWindow"/> body during Desynth, and scrolling activity feed.
  /// Press-time fit checks stay on <see cref="DrawLaunchPreview"/> while the top stepper owns live ETAs.
  /// </summary>
  private void DrawRunPane(RoundStage step, DeckState deck)
  {
    var riderCoffers = deck.Mode == RoundMode.FullRound && Plugin.Configuration.OpenVentureCoffers
      ? _cache.CofferCount
      : 0;
    var stepName = RoundPlan.StageName(step);

    var running = RoundConductor.AnyRunBusy();
    if (CountingHouseUi.BeginAutoCard($"##runCard_{step}", 104f, running ? ScroogeColors.CardActiveBorder : null))
    {
      CountingHouseUi.DrawCardHeader(stepName);

      ImGui.TextWrapped(StageLabel(step, deck.CountOf(step),
        step == RoundStage.Desynth ? riderCoffers : 0, deck.Bell));
      ImGui.Spacing();

      var progress = 0f;
      if (Plugin.GcTurnIn.IsRunning)
      {
        var gc = Plugin.GcTurnIn.Run;
        progress = gc.Total > 0 ? (float)gc.Done / gc.Total : 0f;
        RunHostRender.Progress(gc, "Turning in");
      }
      else if (Plugin.CurrentRun is { IsComplete: false } live)
      {
        progress = live.Lifecycle.Total > 0 ? (float)live.Lifecycle.Done / live.Lifecycle.Total : 0f;
        RunHostRender.ProgressWithRegisters(live.Lifecycle, stepName, live.ListedCount, live.GilAsked);
      }
      else
      {
        var waitingText = RoundConductor.LocationSatisfied(step)
          ? "Ready to begin..."
          : RoundPlan.PlaceOf(step) == RoundPlace.Bell
            ? "Waiting for a summoning bell..."
            : RoundPlan.PlaceOf(step) == RoundPlace.ExpertDelivery
              ? "Waiting at Grand Company Expert Delivery..."
              : "Waiting...";
        ImGui.TextDisabled(waitingText);
      }

      CountingHouseUi.DrawHorizontalBar(progress,
        running ? ScroogeColors.Earned : ScroogeColors.BarTrack);
    }
    CountingHouseUi.EndAutoCard();

    if (step == RoundStage.Desynth)
    {
      if (_conductor.MeltStaged)
      {
        ImGui.TextDisabled("Desynthing an item cannot be undone.");
      }
      ImGui.Spacing();
      Plugin.DesynthPreview.DrawHosted();
    }

    if (step is RoundStage.Pinch or RoundStage.Recon or RoundStage.BellRun or RoundStage.TurnIn)
    {
      ImGui.Spacing();
      ImGui.TextColored(ScroogeColors.Header, "Live Activity");
      CountingHouseUi.AlignRightOnLine(CountingHouseUi.ButtonWidth("Copy Log"), minGap: 16f, wrapIfTight: true);
      if (ImGui.SmallButton("Copy Log###wizardCopyLog"))
        ImGui.SetClipboardText(Plugin.RunLog.CopyAllText());
      if (ImGui.IsItemHovered())
        ImGui.SetTooltip("Copy the Round transcript to your clipboard.");

      var feedHeight = Math.Max(100f, ImGui.GetContentRegionAvail().Y);
      if (CountingHouseUi.BeginScrollInsetBox("##wizardLiveFeed", feedHeight))
        RunLogWindow.DrawFeedEntries(Plugin.RunLog.VisibleLogEntries(), "Waiting for activity...");
      CountingHouseUi.EndScrollInsetBox();
    }
  }

  /// <summary>
  /// Draws the bottom utility bar: step fire/walk control (for run stages), Re-scan, Pause here,
  /// and End round here, or Done on completion. Primary Continue/Resume controls sit in
  /// <see cref="DrawTopActionBar"/>. Queries <see cref="FlowPlan.Advance"/> so button availability
  /// matches tick-driven auto-fire.
  /// </summary>
  private void DrawVerbBar(StepPane pane, RoundStage? step, DeckState deck, RoundOffer? offer)
  {
    switch (pane)
    {
      case StepPane.Completion:
        if (ImGui.Button("Done###roundDone"))
          _choices.Make(new PlayerChoice.DismissReport());
        return; // a finished round has nothing left to pause or re-look

      case StepPane.Halt:
      case StepPane.Board:
        // Primary Continue/Resume + Re-scan live in the top action bar right under the stepper.
        break;

      default:
        DrawFireVerb(step!.Value, deck, offer);
        DrawReLookButton("Re-scan###roundReLook", small: true);
        ImGui.SameLine();
        break;
    }

    var alreadyHeld = _conductor.Plan.Halted;
    var runBusy = RoundConductor.AnyRunBusy();
    ImGui.BeginDisabled(alreadyHeld || runBusy);
    if (ImGui.SmallButton("Pause here###roundPause")) _choices.Make(new PlayerChoice.PauseRound());
    ImGui.EndDisabled();
    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
      ImGui.SetTooltip(alreadyHeld
        ? "Already paused - press Resume when you are ready."
        : runBusy
          ? "Wait for the active step to finish, then pause."
          : "Pauses the Round here on disk so you can Resume later.");

    ImGui.SameLine();
    if (ImGui.SmallButton("End round here###roundAbandon")) _choices.Make(new PlayerChoice.EndRound());
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip("Ends the Round now and discards staged decisions - the next Round starts fresh.");

    if (pane == StepPane.Board)
    {
      const string hint = "Decisions save when you click Continue above.";
      var hintW = ImGui.CalcTextSize(hint).X;
      if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X * 2f + hintW <= ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X)
      {
        ImGui.SameLine();
        CountingHouseUi.RightAligned(hint, disabled: true);
      }
    }
  }

  private void DrawReLookButton(string label, bool small)
  {
    var canReLook = _conductor.CanReLook();
    ImGui.BeginDisabled(!canReLook);
    var pressed = small ? ImGui.SmallButton(label) : ImGui.Button(label);
    ImGui.EndDisabled();
    if (pressed)
      _choices.Make(new PlayerChoice.ReLook());
    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
      ImGui.SetTooltip(canReLook
        ? "Read all listable boards again during Bag Scan, ignoring freshness age."
        : ReLookDisabledTooltip());
  }

  private string ReLookDisabledTooltip()
    => _conductor.MeltStaged
      ? "Finish or end the staged Desynth step before re-scanning."
      : "Wait for the active step to finish, then re-scan.";

  /// <summary>
  /// Commits Review choices via <see cref="PlayerChoice.CommitHinge"/>, which is the only path
  /// that marks <see cref="RoundStage.Triage"/> done and unlocks downstream action stages.
  /// </summary>
  private void DrawContinueVerb()
  {
    ImGui.PushStyleColor(ImGuiCol.Button, ScroogeColors.PillActiveBg);
    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ScroogeColors.CardActiveBorder);
    ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.TextPrimary);
    if (ImGui.Button("Continue ->###hingeContinue"))
      _choices.Make(new PlayerChoice.CommitHinge());
    ImGui.PopStyleColor(3);
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip("Commits your reviewed plan: Desynth, Retainers, and GC Turn-in in order.");
  }

  /// <summary>
  /// Renders the manual fire verb, running indicator, or walk/travel card for the offered stage
  /// using the same <see cref="RoundConductor.FireRoundStage"/> path as tick auto-fire.
  /// </summary>
  private void DrawFireVerb(RoundStage step, DeckState deck, RoundOffer? offer)
  {
    var anyBusy = RoundConductor.AnyRunBusy();
    var advance = FlowPlan.Advance(_conductor.Plan.Active, _conductor.Plan.Halted, anyBusy,
      step, RoundConductor.LocationSatisfied(step));

    if (anyBusy || (_conductor.MeltStaged && step == RoundStage.Desynth))
    {
      if (!(step == RoundStage.Desynth && _conductor.MeltStaged))
      {
        ImGui.TextDisabled($"{RoundPlan.StageName(step)} running...");
        ImGui.SameLine();
      }
      return;
    }

    if (advance == FlowAdvance.NameWalk)
    {
      if (RoundPlan.PlaceOf(step) == RoundPlace.Bell)
      {
        if (CountingHouseUi.BeginInsetBox("##bellWalkCard", height: 0f, estimatedHeight: 30f, borderOverride: ScroogeColors.CardActiveBorder))
          ImGui.TextColored(ScroogeColors.Info, "Walk to a summoning bell to continue");
        CountingHouseUi.EndInsetBox();
      }
      else if (step == RoundStage.Desynth)
      {
        if (CountingHouseUi.BeginInsetBox("##closeBellCard", height: 0f, estimatedHeight: 30f, borderOverride: ScroogeColors.Amber))
          ImGui.TextColored(ScroogeColors.Amber, "Close the retainer bell first - Desynth cannot open while occupied");
        CountingHouseUi.EndInsetBox();
      }
      else
      {
        if (CountingHouseUi.BeginInsetBox("##gcWalkCard", height: 0f, estimatedHeight: 30f, borderOverride: ScroogeColors.CardActiveBorder))
        {
          ImGui.TextColored(ScroogeColors.Info, "Walk to your Grand Company's Expert Delivery - it starts when you arrive");
          DrawPortOffer(_conductor.TurnInPort(), "wizardPort");
        }
        CountingHouseUi.EndInsetBox();
      }
      return;
    }

    var verb = AccountantPlan.FireVerbFor(
      step, deck.Mode, deck.Fit.RequiresConfirm, deck.EstRoundMs ?? 0, deck.VentureSecs ?? 0);

    if (verb.Kind == FireVerbKind.BellAutoStatus)
    {
      ImGui.TextDisabled(verb.Label);
    }
    else
    {
      if (ImGui.Button($"{verb.Label}###roundFire"))
        _choices.Make(new PlayerChoice.FireStage(step));
    }
    if (step == RoundStage.BellRun && ImGui.IsItemHovered())
      ImGui.SetTooltip(deck.Mode == RoundMode.RepriceListings
        ? "Runs queued standing listing changes at your retainers."
        : $"Updates retainers ({deck.Bell.Breakdown}): reprices/pulls first, then lists your queued bag items.");

    if (offer is { Opportunistic: true } && _conductor.Plan.Next(deck.HasWork) is RoundStage waiting)
    {
      ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Info);
      ImGui.TextWrapped(
        $"Taking {RoundPlan.StageName(step)} here now; {RoundPlan.StageName(waiting)} still waits its turn.");
      ImGui.PopStyleColor();
    }
    else
    {
      ImGui.SameLine();
    }
  }

  // ==========================================================================
  // Turn-in travel prompt shared with the Run Log stage rail
  // ==========================================================================

  /// <summary>
  /// Renders the Grand Company Teleport offer button, walk instruction, or refusal notice for
  /// <paramref name="decision"/>, dispatching <see cref="PlayerChoice.Travel"/> through
  /// <c>Plugin.Accountant.Choices</c>.
  /// </summary>
  internal static void DrawPortOffer(PortDecision decision, string id)
  {
    switch (decision.Verdict)
    {
      case PortVerdict.Offer:
        if (PortOrchestrator.Destination() is not { } dest) return;
        if (ImGui.Button($"{PortPlan.ButtonLabel(dest.Name)}###{id}"))
          Plugin.Accountant.Choices.Make(new PlayerChoice.Travel(CloseTheBell: false));
        if (ImGui.IsItemHovered())
          ImGui.SetTooltip("Casts Teleport - it costs gil and it moves you. Nothing else in the round does that, which is why this one asks. You still walk the last yards to the counter; arriving is what arms the turn-in.");
        break;

      case PortVerdict.OfferBellClose:
        if (PortOrchestrator.Destination() is not { } bellDest) return;
        if (ImGui.Button($"{PortPlan.BellCloseButtonLabel(bellDest.Name)}###{id}"))
          Plugin.Accountant.Choices.Make(new PlayerChoice.Travel(CloseTheBell: true));
        if (ImGui.IsItemHovered())
          ImGui.SetTooltip("Closes the retainer window, then teleports to your Grand Company.");
        break;

      case PortVerdict.WalkIsNearer:
      case PortVerdict.Settling:
        // Settling states (brief UI-close transition) render muted rather than as an error.
        ImGui.TextDisabled(decision.Message);
        break;

      case PortVerdict.Refuse:
        ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Spent);
        ImGui.TextWrapped(decision.Message);
        ImGui.PopStyleColor();
        break;
    }
  }

  // ==========================================================================
  // What a stage is called, and the two advisories every stage may owe
  // ==========================================================================

  /// <summary>
  /// Descriptive header label for the current stage, breaking out BellRun verbs
  /// so reprices, pulls, and new listings are visible together.
  /// </summary>
  private static string StageLabel(RoundStage s, int count, int coffers, BellTally bell) => s switch
  {
    RoundStage.Pinch => "Checking active market listings",
    RoundStage.BellRun => count > 0 ? $"Working retainers ({bell.Breakdown})" : "Working retainers (0)",
    RoundStage.Desynth => coffers > 0
      ? $"Desynth queue ({count} items + {coffers} coffer{(coffers == 1 ? "" : "s")} to open)"
      : $"Desynth queue ({count} items)",
    RoundStage.TurnIn => $"GC Turn-in ({count})",
    RoundStage.Recon => $"Scanning boards ({count} stale)",
    RoundStage.Triage => "Review items",
    _ => "?",
  };

  private static string StageTooltip(RoundStage stage, DeckState deck) => stage switch
  {
    RoundStage.Pinch => "Checks active listings and adjusts prices against current boards.",
    RoundStage.Recon => "Scans boards for stale listable bag items without posting anything.",
    RoundStage.Triage => "Review flagged listings and bag routing choices before acting.",
    RoundStage.Desynth => "Opens venture coffers (if enabled) and prepares queued items for Desynth.",
    RoundStage.BellRun => deck.Mode == RoundMode.RepriceListings
      ? $"Applies queued standing listing changes ({deck.Bell.Reprice + deck.Bell.Pull})."
      : $"Handles retainer tasks ({deck.Bell.Breakdown}): reprices, pulls, and new listings.",
    RoundStage.TurnIn => "Turns queued gear in to Grand Company Expert Delivery for seals.",
    _ => "",
  };

  /// <summary>Renders the idle launch fit-check verdict (amber if Round outlasts next venture return, green if it fits).</summary>
  private static void DrawFitLine(FitCheck fit)
  {
    ImGui.PushStyleColor(ImGuiCol.Text, fit.Verdict switch
    {
      FitVerdict.DoesntFit => ScroogeColors.Amber,
      FitVerdict.Fits => ScroogeColors.Earned,
      _ => ScroogeColors.Muted,
    });
    ImGui.TextWrapped(fit.Message);
    ImGui.PopStyleColor();
  }

  // ==========================================================================
  // Round Summary card and clickable Board Mirror highlights
  // ==========================================================================

  /// <summary>Normalized target metadata for a clickable Round Summary highlight link.</summary>
  private readonly record struct MirrorHighlightTarget(
    uint ItemId,
    bool IsHq,
    string BaseName,
    long Price,
    string Label);

  /// <summary>Resolves a Lumina item ID from a known ID or cached case-insensitive name lookup.</summary>
  private static uint ResolveItemId(uint knownId, string baseName)
  {
    if (knownId > 0) return knownId;
    return ItemCatalog.TryResolveItemId(baseName, out var itemId) ? itemId : 0u;
  }

  /// <summary>Draws a clearly clickable underlined link row that opens <see cref="BoardMirrorWindow"/> for an item highlight.</summary>
  private static void DrawMirrorLink(
    string id, string itemLabel, string detailSuffix, Vector4 linkColor,
    uint itemId, bool isHq, string baseName, long price)
  {
    var nameSize = ImGui.CalcTextSize(itemLabel);
    var detailSize = detailSuffix.Length > 0 ? ImGui.CalcTextSize(detailSuffix) : Vector2.Zero;
    var padX = 4f;
    var padY = 2f;
    var rowW = nameSize.X + detailSize.X + padX * 2f;
    var rowH = Math.Max(nameSize.Y, detailSize.Y) + padY * 2f;
    var pos = ImGui.GetCursorScreenPos();

    var clicked = ImGui.InvisibleButton($"##{id}", new Vector2(rowW, rowH));
    var hovered = ImGui.IsItemHovered();
    var active = ImGui.IsItemActive();

    var dl = ImGui.GetWindowDrawList();
    if (active)
      dl.AddRectFilled(pos, new Vector2(pos.X + rowW, pos.Y + rowH), ImGui.ColorConvertFloat4ToU32(ScroogeColors.RowSelectedTint), 3f);
    else if (hovered)
      dl.AddRectFilled(pos, new Vector2(pos.X + rowW, pos.Y + rowH), ImGui.ColorConvertFloat4ToU32(ScroogeColors.RowHoverTint), 3f);

    var textPos = new Vector2(pos.X + padX, pos.Y + padY);
    var linkU32 = ImGui.ColorConvertFloat4ToU32(linkColor);
    dl.AddText(textPos, linkU32, itemLabel);
    // Crisp link underline under the item name so rows read as clickable at a glance.
    var underY = textPos.Y + nameSize.Y - 1f;
    var underColor = hovered
      ? linkU32
      : ImGui.ColorConvertFloat4ToU32(new Vector4(linkColor.X, linkColor.Y, linkColor.Z, 0.55f));
    dl.AddLine(new Vector2(textPos.X, underY), new Vector2(textPos.X + nameSize.X, underY), underColor, 1f);

    if (detailSuffix.Length > 0)
    {
      dl.AddText(new Vector2(textPos.X + nameSize.X, textPos.Y),
        ImGui.ColorConvertFloat4ToU32(ScroogeColors.Muted), detailSuffix);
    }

    if (hovered)
    {
      ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
      ImGui.SetTooltip("Click to open Board Mirror");
    }

    if (clicked)
    {
      var resolvedId = ResolveItemId(itemId, baseName);
      if (resolvedId > 0)
        Plugin.BoardMirror.Open(resolvedId, isHq, baseName, price > 0 ? price : null);
      else
        Svc.Log.Warning($"[BoardMirror] Could not resolve item id for '{baseName}'.");
    }
  }

  /// <summary>Formats one Worth a look entry and draws its clickable Board Mirror link.</summary>
  private static void DrawMirrorHighlightItem(string id, MirrorHighlightTarget target, Vector4 textColor)
  {
    var (baseName, parsedHq) = RoundSummary.ParseVoiceName(target.BaseName);
    var isHq = target.IsHq || parsedHq;
    var displayName = Format.SanitizeDisplayText(RunLogVoice.Name(baseName, isHq));
    var detail = $" ({Format.SanitizeDisplayText(target.Label)})";
    DrawMirrorLink(id, displayName, detail, textColor, target.ItemId, isHq, baseName, target.Price);
  }

  /// <summary>
  /// Counting House card displaying the end-of-Round volume/value rollup and
  /// conditional "Worth a look" highlights with clickable Board Mirror links.
  /// </summary>
  private static void DrawRoundSummaryCard(RoundSummaryData summary, WaitingTally waiting)
  {
    if (!summary.HasContent)
      return;

    var hasWaiting = !waiting.BookIsClean;
    var worthLines = (summary.BigTickets.Count > 0 ? 1 + summary.BigTickets.Count : 0)
      + (summary.UnusualBoards.Count > 0
        ? 1 + summary.UnusualBoards.Count
        : (!string.IsNullOrEmpty(summary.UnusualBoardNote) ? 1 : 0))
      + (summary.CofferPulls.Count > 0 ? 1 : 0);
    var estimatedHeight = 56f
      + (hasWaiting ? 22f : 0f)
      + summary.RollupLines.Count * 20f
      + (worthLines > 0 ? 30f + worthLines * 22f : 0f);
    var border = waiting.BookIsClean ? ScroogeColors.CardActiveBorder : ScroogeColors.Amber;

    if (CountingHouseUi.BeginAutoCard("##roundSummaryRounds", estimatedHeight, border))
    {
      ImGui.TextColored(ScroogeColors.Header, "Round Summary");
      ImGui.Separator();

      if (hasWaiting)
      {
        var breakdown = RoundBanner.Breakdown(waiting);
        var note = breakdown.Length > 0
          ? $"{RoundBanner.Count(waiting)} {breakdown} - remaining for your next Round."
          : $"{RoundBanner.Count(waiting)} - remaining for your next Round.";
        ImGui.TextColored(ScroogeColors.Amber, Format.SanitizeDisplayText(note));
      }

      foreach (var line in summary.RollupLines)
        ImGui.TextWrapped(Format.SanitizeDisplayText(line));

      if (summary.HasWorthALook)
      {
        ImGui.Spacing();
        ImGui.TextColored(ScroogeColors.Gold, "Worth a look");
        if (summary.BigTickets.Count > 0 || summary.UnusualBoards.Count > 0)
        {
          ImGui.SameLine();
          ImGui.TextDisabled("(click an item to inspect its board)");
        }

        if (summary.BigTickets.Count > 0)
        {
          ImGui.TextDisabled("Big tickets");
          ImGui.Indent(10f);
          for (var i = 0; i < summary.BigTickets.Count; i++)
          {
            var t = summary.BigTickets[i];
            DrawMirrorHighlightItem(
              $"bigTicket_{i}",
              new MirrorHighlightTarget(t.ItemId, t.IsHq, t.ItemName, t.Price, $"{t.Price:N0}g"),
              ScroogeColors.Earned);
          }
          ImGui.Unindent(10f);
        }

        if (summary.UnusualBoards.Count > 0)
        {
          ImGui.TextDisabled("Unusual boards");
          ImGui.Indent(10f);
          for (var i = 0; i < summary.UnusualBoards.Count; i++)
          {
            var u = summary.UnusualBoards[i];
            var detail = u.Price > 0 ? $"{u.Price:N0}g, {u.Detail}" : u.Detail;
            DrawMirrorHighlightItem(
              $"unusualBoard_{i}",
              new MirrorHighlightTarget(u.ItemId, u.IsHq, u.ItemName, u.Price, detail),
              ScroogeColors.Info);
          }
          ImGui.Unindent(10f);
        }
        else if (!string.IsNullOrEmpty(summary.UnusualBoardNote))
        {
          ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Info);
          ImGui.TextWrapped($"Unusual boards: {Format.SanitizeDisplayText(summary.UnusualBoardNote)}");
          ImGui.PopStyleColor();
        }

        if (summary.CofferPulls.Count > 0)
        {
          var pulls = string.Join(", ", summary.CofferPulls.Select(Format.SanitizeDisplayText));
          ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Earned);
          ImGui.TextWrapped($"Coffer pulls: {pulls}");
          ImGui.PopStyleColor();
        }
      }
    }
    CountingHouseUi.EndAutoCard();
  }
}
