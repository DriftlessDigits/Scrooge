using Scrooge.Board;
using Scrooge.Rounds;

namespace Scrooge.Tests;

/// <summary>
/// The board a Round works, as a test holds it: the deck it answers is settable (the flow
/// re-derives it after every completion, so a test sets the world the run just made), and
/// every hand-off - the standing leg, the Hawk run, the turn-in - is written down in
/// <see cref="Handed"/> with a settable answer. One per test, nothing static.
/// </summary>
internal sealed class FakeRoundBoard : IRoundBoard
{
  /// <summary>What <see cref="ComputeDeck"/> answers: the world as it stands now.</summary>
  internal DeckState Deck { get; set; } = RoundFlowDecks.Empty();

  /// <summary>Every hand-off the flow made to the board, in order, in plain words.</summary>
  internal List<string> Handed { get; } = [];

  /// <summary>What <see cref="StageStandingLeg"/> answers (default: nothing to run).</summary>
  internal StandingLegResult StandingLeg { get; set; } = StandingLegResult.NothingToRun;

  /// <summary>Whether the standing leg dispatched a run (true = its completion is coming).</summary>
  internal bool StandingLegRuns
  {
    get => StandingLeg.Outcome == StandingLegOutcome.Started;
    set => StandingLeg = value ? StandingLegResult.Started : StandingLegResult.NothingToRun;
  }

  /// <summary>The bell's routed sets the listing leg composes from.</summary>
  internal List<RoutedItem> ListSet { get; } = [];
  internal List<RoutedItem> VendSet { get; } = [];

  /// <summary>The gate rows that join the bell.</summary>
  internal List<ListableItem> Joiners { get; } = [];

  /// <summary>Whether the turn-in found anything with a seal value.</summary>
  internal bool ChurnRuns { get; set; } = true;

  /// <summary>What the salvage window would select.</summary>
  internal HashSet<(uint ItemId, bool IsHq)> MeltVariants { get; } = [];

  public DeckState ComputeDeck() => Deck;
  public (List<RoutedItem> ListSet, List<RoutedItem> VendSet) RoutedBellSets() => (ListSet, VendSet);
  public List<RoutedItem> MeltPileRows() => [];
  public List<RoutedItem> ChurnBellSet() => [];
  public List<ListableItem> BellGateJoiners() => Joiners;

  public StandingLegResult StageStandingLeg(IReadOnlyList<InboxRow> repriceStage, IReadOnlyList<InboxRow> pullStage)
  {
    Handed.Add("standing leg");
    return StandingLeg;
  }

  public void FireBellRun(List<RoutedItem> listSet, List<RoutedItem> vendSet, List<ListableItem> gateJoiners)
    => Handed.Add($"bell run {listSet.Count}+{vendSet.Count}+{gateJoiners.Count}");

  public bool ExecuteChurn(List<RoutedItem> rows)
  {
    Handed.Add($"turn-in {rows.Count}");
    return ChurnRuns;
  }

  public void RecordRoutedSignal(RoutedItem item, RoutingExit playerExit) => Handed.Add($"signal {item.ItemId}");
  public HashSet<(uint ItemId, bool IsHq)> MeltPileVariants() => MeltVariants;
  public void RoundTornDown() => Handed.Add("torn down");
}

/// <summary>Decks for the flow tests: the whole errand as plain counts.</summary>
internal static class RoundFlowDecks
{
  /// <summary>
  /// A deck with the given work. A fresh board (<paramref name="pinch"/> false) means the
  /// pinch has none; everything not named has none.
  /// </summary>
  internal static DeckState Empty(bool pinch = false, int reconStale = 0, int melt = 0,
    int bellList = 0, int reprice = 0, int pull = 0, int turnIn = 0,
    int needsEye = 0, int flaggedStanding = 0, RoundMode mode = RoundMode.FullRound)
    => new(
      RepriceStage: [],
      PullStage: [],
      MeltCount: melt,
      ChurnSet: Enumerable.Range(0, turnIn).Select(i => new RoutedItem { ItemId = (uint)(6000 + i) }).ToList(),
      Bell: new BellTally(bellList, 0, 0, 0, reprice, pull),
      CofferCount: 0,
      RiderArmed: false,
      Fit: new FitCheck(pinch ? FitVerdict.Fits : FitVerdict.BoardFresh, ""),
      EstRoundMs: null,
      ListedAsks: 0,
      VentureSecs: null,
      ReconStale: reconStale,
      NeedsEyeCount: needsEye,
      Mode: mode,
      FlaggedStandingCount: flaggedStanding);
}
