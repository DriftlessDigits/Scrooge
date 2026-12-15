using Scrooge.Board;
using System.Collections.Generic;

namespace Scrooge.Rounds;

/// <summary>Outcome of staging and launching the bell's standing-listing leg.</summary>
internal enum StandingLegOutcome { NothingToRun, Started, Refused }

/// <summary>Result of staging the bell's standing-listing leg, carrying any refusal reason.</summary>
internal readonly record struct StandingLegResult(StandingLegOutcome Outcome, string? RefusalReason = null)
{
  /// <summary>Nothing was staged to run at the bell.</summary>
  internal static StandingLegResult NothingToRun { get; } = new(StandingLegOutcome.NothingToRun);

  /// <summary>The standing batch is accepted and starts running.</summary>
  internal static StandingLegResult Started { get; } = new(StandingLegOutcome.Started);

  /// <summary>The standing batch could not start for <paramref name="reason"/>.</summary>
  internal static StandingLegResult Refused(string reason) => new(StandingLegOutcome.Refused, reason);
}

/// <summary>
/// Board-composition and execution seam queried by <see cref="RoundFlow"/> while
/// <see cref="RoundConductor"/> owns cursor, latches, and persistence.
///
/// <para>Isolating board queries behind this interface lets tests run <see cref="RoundFlow"/>
/// against fake boards.</para>
/// </summary>
internal interface IRoundBoard
{
  /// <summary>The whole errand as of right now - one derivation per frame, handed down.</summary>
  DeckState ComputeDeck();

  /// <summary>The bell's routed half, confidence gate and hinge commit applied.</summary>
  (List<RoutedItem> ListSet, List<RoutedItem> VendSet) RoutedBellSets();

  /// <summary>The melt set, one definition - the router's Desynth pile with the commit applied.</summary>
  List<RoutedItem> MeltPileRows();

  /// <summary>The turn-in set, one definition - the Churn pile through the gate, with the commit applied.</summary>
  List<RoutedItem> ChurnBellSet();

  /// <summary>The bell's non-gear half: the gate rows the router has no jurisdiction over, admitted.</summary>
  List<ListableItem> BellGateJoiners();

  /// <summary>
  /// Stages the bell's standing-listing leg - the deck's reprice and pull sets, plus
  /// whatever the human already staged - and hands the batch to its executor.
  /// </summary>
  StandingLegResult StageStandingLeg(IReadOnlyList<InboxRow> repriceStage, IReadOnlyList<InboxRow> pullStage);

  /// <summary>Hands the bell's listing leg to the Hawk run.</summary>
  void FireBellRun(List<RoutedItem> listSet, List<RoutedItem> vendSet,
    List<ListableItem> gateJoiners);

  /// <summary>Hands the churn set to the GC turn-in. False = nothing with a resolvable seal value, no run fired.</summary>
  bool ExecuteChurn(List<RoutedItem> rows);

  /// <summary>Books the teaching signal a bulk confirm is - the player agreed with the router, en masse.</summary>
  void RecordRoutedSignal(RoutedItem item, RoutingExit playerExit);

  /// <summary>What the salvage window would select right now, through the commit.</summary>
  HashSet<(uint ItemId, bool IsHq)> MeltPileVariants();

  /// <summary>
  /// Tears down board-side Round state (selection, standing actions, and walk answers) so
  /// answers from one Review cannot leak into the next Round.
  /// </summary>
  void RoundTornDown();
}
