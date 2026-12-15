using System;

namespace Scrooge;

/// <summary>What the Round's own window is showing, keyed to the state of the errand.</summary>
internal enum RoundScreen
{
  /// <summary>No Round, nothing owed: the launch preview - the plan line, the fit advisory, and Make the Rounds.</summary>
  Preview,
  /// <summary>A Round exists - flowing or held: the wizard.</summary>
  Wizard,
  /// <summary>The last Round ended and still owes its report: the tally, over the preview for the next one.</summary>
  Report,
}

/// <summary>What the Accountant's right pane is showing this frame.</summary>
internal enum StepPane
{
  /// <summary>A run stage: the progress readout and whatever the stage is waiting on.</summary>
  Run,
  /// <summary>The hinge: the board, its detail pane, and the staged verbs.</summary>
  Board,
  /// <summary>The Round ran dry: the final tally.</summary>
  Completion,
  /// <summary>The Round is halted at an unfinished stage, naming the gap.</summary>
  Halt,
}

/// <summary>What the fire-verb bar renders for an active run stage when the player is at its place.</summary>
internal enum FireVerbKind
{
  /// <summary>Confirmation override button when a Full Round pinch exceeds the next venture return.</summary>
  OverrideButton,
  /// <summary>Calm secondary status text for bell-triggered stages that auto-start on arrival.</summary>
  BellAutoStatus,
  /// <summary>Explicit manual start button for non-bell stages.</summary>
  StartButton,
}

/// <summary>Resolved label and control kind for a stage's fire verb.</summary>
internal readonly record struct FireVerb(FireVerbKind Kind, string Label);

/// <summary>
/// Pure decision logic for the Rounds window: screen selection, fire-verb resolution,
/// pane selection, rail formatting, and finished-stage tallies.
/// Linked into the test project without Dalamud dependencies.
/// </summary>
internal static class AccountantPlan
{
  /// <summary>
  /// Selects what the Rounds window displays. A live or held Round (<paramref name="roundLive"/>)
  /// shows the wizard where Resume lives; an undismissed tally (<paramref name="reportOwed"/>)
  /// shows the report above the next launch preview; otherwise the idle preview is shown directly.
  /// </summary>
  internal static RoundScreen ScreenFor(bool roundLive, bool reportOwed)
    => roundLive ? RoundScreen.Wizard
      : reportOwed ? RoundScreen.Report
      : RoundScreen.Preview;

  /// <summary>
  /// Returns the gil dashboard button label for opening the Rounds window. Opening the
  /// window only surfaces state and never starts a Round directly.
  /// </summary>
  internal static string DoorLabel(bool roundLive)
    => roundLive ? "Open the Round" : "Open the Rounds";

  /// <summary>
  /// What the right pane draws. Order of precedence is the order the player can do
  /// something about it: a halt outranks everything (the round is frozen and the
  /// only live verb is Resume), the hinge outranks the ordinary run stages (it is
  /// the one stage whose executor is looking at the screen), and no offered stage
  /// at all means the errand is over.
  /// </summary>
  internal static StepPane PaneFor(bool halted, RoundStage? offered)
    => halted ? StepPane.Halt
      : offered is null ? StepPane.Completion
      : offered == RoundStage.Triage ? StepPane.Board
      : StepPane.Run;

  /// <summary>
  /// Resolves the fire-verb presentation for <paramref name="step"/> when location is
  /// satisfied: bell stages auto-start without a redundant Start button, except a Full
  /// Round Listings pass requiring venture-fit confirmation.
  /// </summary>
  internal static FireVerb FireVerbFor(
    RoundStage step, RoundMode mode, bool fitRequiresConfirm, long estRoundMs = 0, long ventureSecs = 0)
  {
    if (step == RoundStage.Pinch && mode != RoundMode.RepriceListings && fitRequiresConfirm)
      return new FireVerb(
        FireVerbKind.OverrideButton,
        $"Start anyway - {FitCheck.ShortDur(estRoundMs / 1000)} round vs {FitCheck.ShortDur(ventureSecs)} return");

    if (RoundPlan.PlaceOf(step) == RoundPlace.Bell)
      return new FireVerb(
        FireVerbKind.BellAutoStatus,
        $"{RoundPlan.StageName(step)} starts automatically at the bell");

    return new FireVerb(
      FireVerbKind.StartButton,
      $"Start: {RoundPlan.StageName(step)}");
  }

  /// <summary>
  /// Compact single-chip label rendered inside the wizard's top horizontal stage
  /// stepper: stage name and either the frozen completed count (when Done) or
  /// current load count when nonzero. Chip color and border carry state cleanly
  /// without leading ASCII glyphs.
  /// </summary>
  internal static string StepperChipText(in RailRow row, string noun, int doneCount)
  {
    var count = row.State == RailState.Done && doneCount > 0 ? doneCount : row.Count;
    var suffix = count > 0 ? $" ({count})" : "";
    return $"{noun}{suffix}";
  }

  /// <summary>
  /// Formats a rail row with its state glyph, stage noun, live tally or
  /// <see cref="StageRail.EmptyNote"/>, and measured ETA. Shares the body sentence
  /// with the idle preview so status wording stays uniform across surfaces.
  /// </summary>
  internal static string RailLine(in RailRow row, string noun, string tally)
    => $" {StageRail.Glyph(row.State)} {RailBody(row, noun, tally)}";

  /// <summary>
  /// Formats the rail sentence without a leading state glyph so callers with a custom
  /// prefix (such as the idle preview's enable checkbox) reuse the exact stage wording.
  /// </summary>
  internal static string RailBody(in RailRow row, string noun, string tally)
  {
    var count = row.Count > 0 && tally.Length == 0 ? $" ({row.Count})" : "";
    var eta = StageRail.EtaSuffix(row);
    var note = tally.Length > 0 ? $"  {tally}" : StageRail.EmptyNote(row.State, row.Stage);
    return $"{noun}{count}{eta}{note}";
  }

  /// <summary>
  /// A finished stage's TALLY - what its run actually did, in that stage's own units.
  /// The rail's job mid-round is to say where the errand stands, and a done stage that
  /// said only "x" would drop the one fact the player walked away to earn.
  ///
  /// <para><b>The number is the RUN's, not the pile's.</b> A stage's live count is what
  /// it has LEFT (see DeckState.CountOf) and drops to zero the moment the run drains
  /// it, so reading the pile for a finished stage would report "0 lanes banked" over a
  /// recon that banked eighty-seven. The caller hands in what the completed run
  /// reported processing; a stage with no reported run - the hinge, whose executor is a
  /// human press and processes nothing - gets no tally rather than a fabricated one.</para>
  ///
  /// <para>Only DONE stages get one. A pending stage's count is a forecast and is
  /// already rendered as one (count plus ETA); dressing a forecast in the past tense
  /// would be the rail claiming work nobody has done yet.</para>
  /// </summary>
  internal static string DoneTally(RailState state, RoundStage stage, int processed)
  {
    if (state != RailState.Done || processed <= 0) return "";
    return stage switch
    {
      RoundStage.Pinch => $"{processed} listing{(processed == 1 ? "" : "s")} checked",
      RoundStage.Recon => $"{processed} item{(processed == 1 ? "" : "s")} scanned",
      RoundStage.BellRun => $"{processed} worked at retainers",
      RoundStage.Desynth => $"{processed} desynthed",
      RoundStage.TurnIn => $"{processed} turned in",
      // Review has no run and processes nothing - its executor is a press.
      _ => "",
    };
  }
}
