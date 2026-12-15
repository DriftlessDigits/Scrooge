using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Value-typed representation of every player UI choice made during a Round, dispatched
/// through <see cref="ChoicePoint"/> so recorded capsules can replay decisions in order.
///
/// <para>Each record carries plain operands while <c>AccountantWindow.Choices</c> executes
/// the action. Records referencing live <see cref="PricingItem"/> objects serialize as board
/// keys (<c>Recording.ChoiceRecorder</c>); <see cref="RunMelt"/> defensively copies its item list.</para>
///
/// <para>The set is closed: the constructor is private, so only the records nested here can
/// be a choice. <c>ChoicePointTests</c> pins three things, and no more: every kind is a
/// sealed record nested here and has a sample; every sample made through a
/// <see cref="ChoicePoint"/> reaches that point's applier, after its listener, in order (a
/// test applier - the real one is the window's and is not test-linked); and the real
/// applier's source (<c>Windows/AccountantWindow.Choices.cs</c>) holds a
/// <c>case PlayerChoice.&lt;Name&gt;</c> arm for every kind - a source scan, which proves the
/// arm exists, not what it runs.</para>
/// </summary>
internal abstract record PlayerChoice
{
  private PlayerChoice() { }

  /// <summary>Launch a Round (Full Round or Reprice Listings).</summary>
  /// <param name="Mode">Which Round launch mode to run.</param>
  internal sealed record StartRound(RoundMode Mode = RoundMode.FullRound) : PlayerChoice;

  /// <summary>The player's go on a waiting stage - the bottom bar's Start (or "Start anyway").</summary>
  /// <param name="Stage">The stage the button fires.</param>
  internal sealed record FireStage(RoundStage Stage) : PlayerChoice;

  /// <summary>Continue at the hinge: the holds are recorded, the act half is committed, the walk is spent.</summary>
  internal sealed record CommitHinge : PlayerChoice;

  /// <summary>"Pause here": hold the Round on the step it is standing on.</summary>
  internal sealed record PauseRound : PlayerChoice;

  /// <summary>Resume a held Round - the wizard's button or the run log's.</summary>
  internal sealed record ResumeRound : PlayerChoice;

  /// <summary>"Re-Look": read every board again and return the Round to the Look half.</summary>
  internal sealed record ReLook : PlayerChoice;

  /// <summary>"End round here": end the Round now and bank its tally.</summary>
  internal sealed record EndRound : PlayerChoice;

  /// <summary>"done" / "Done" on the completion report.</summary>
  internal sealed record DismissReport : PlayerChoice;

  /// <summary>The port offer's button: cast the turn-in teleport, or close the bell first and then cast it.</summary>
  /// <param name="CloseTheBell">True for the close-the-bell-then-port button, false for the plain port.</param>
  internal sealed record Travel(bool CloseTheBell) : PlayerChoice;

  /// <summary>A score cell clicked on the board: rule the row to that exit.</summary>
  /// <param name="RowKey">The board row's key (<see cref="BoardKeys"/>).</param>
  /// <param name="Exit">The cell's exit.</param>
  internal sealed record RuleRow(string RowKey, RoutingExit Exit) : PlayerChoice;

  /// <summary>A verb toggle in the detail pane, pressed on: stage that verb on the standing row.</summary>
  /// <param name="Item">The standing row's item - the staging dictionary's key.</param>
  /// <param name="Action">The verb the toggle stands for.</param>
  /// <param name="Call">The row's current discrete standing call, for re-ask and teaching signals.</param>
  internal sealed record StageVerb(PricingItem Item, StandingAction Action, StandingCall Call) : PlayerChoice;

  /// <summary>A lit verb toggle in the detail pane, pressed off: withdraw the staged verb.</summary>
  /// <param name="Item">The standing row's item.</param>
  internal sealed record UnstageVerb(PricingItem Item) : PlayerChoice;

  /// <summary>Legacy recorded-capsule hold preserved for replay compatibility.</summary>
  /// <param name="RowKey">The held row key.</param>
  internal sealed record Hold(string RowKey) : PlayerChoice;

  /// <summary>"Keep Listed" on a standing row: the standing ask stands, and the contest is graded.</summary>
  /// <param name="RowKey">The standing row's board key.</param>
  internal sealed record DismissStanding(string RowKey) : PlayerChoice;

  /// <summary>Set or toggle a permanent item routing rule (Ban or Always Vendor) during Review.</summary>
  /// <param name="ItemId">Base item ID of the item variant.</param>
  /// <param name="IsHq">True for HQ variant, false for NQ.</param>
  /// <param name="Ban">True to Ban; false to Always Vendor.</param>
  internal sealed record SetItemRule(uint ItemId, bool IsHq, bool Ban) : PlayerChoice;

  /// <summary>"Cancel" on the bell overlay while a pinch is running: stop the pinch where it stands.</summary>
  internal sealed record CancelPinch : PlayerChoice;

  /// <summary>"Run Desynth" in the salvage preview (or its protected-item Confirm): melt the selected rows.</summary>
  internal sealed record RunMelt : PlayerChoice
  {
    /// <summary>A melt of <paramref name="items"/>, copied here (see <see cref="Items"/>).</summary>
    /// <param name="items">The rows selected at the press.</param>
    /// <param name="allEligibleSelected">Every non-protected row was selected - the melt may auto-continue.</param>
    public RunMelt(IReadOnlyList<DesynthItem> items, bool allEligibleSelected)
    {
      Items = [.. items];
      AllEligibleSelected = allEligibleSelected;
    }

    /// <summary>
    /// The rows selected at the press, copied when the choice is made and read-only: the
    /// caller's list can change after the press, and a saved choice must not change with it.
    /// </summary>
    public IReadOnlyList<DesynthItem> Items { get; }

    /// <summary>Every non-protected row was selected - the melt may auto-continue.</summary>
    public bool AllEligibleSelected { get; }
  }
}
