using System;

namespace Scrooge;

/// <summary>
/// Single derivation of Scrooge's honest pre-floor relist price from a
/// <see cref="LaneAnswer"/>, shared by the List cell and the router's List operand so
/// UI display and routing decisions never disagree.
///
/// <para><see cref="Ask"/> holds the honest ask before the floor check (1 gil under a
/// listing anchor, or the lane price itself), or <c>null</c> when the spine held. Pure
/// and Dalamud-free.</para>
/// </summary>
/// <param name="Ask">The honest ask before the floor; null = held.</param>
/// <param name="Outcome">The spine's verdict the ask came out of.</param>
/// <param name="AnchorIsListing">True = the ask is one gil under a board row; false = the lane's own line.</param>
/// <param name="Doubt">The walk's own doubt branch - thin ice the router turns into a review when the write wins.</param>
/// <param name="Source">Whose sales set the going rate - ours, or the DC's as the substitute. Null = no lane spoke.</param>
/// <param name="Sellers">Foreign rows on the board the walk read.</param>
/// <param name="SaleCount">Votes in the going rate's window.</param>
/// <param name="BoardAgeHours">How old the board read is; null = no snapshot banked, the spine priced an empty board it never saw.</param>
internal sealed record ListWrite(
  long? Ask,
  LaneOutcome Outcome,
  bool AnchorIsListing,
  DoubtBranch Doubt,
  LaneSource? Source,
  int Sellers,
  int SaleCount,
  double? BoardAgeHours)
{
  /// <summary>The going rate behind this write was the DC's substitute lane - our own window was too thin.</summary>
  internal bool FromDc => Source == LaneSource.Community;

  /// <summary>
  /// The write off a spine answer. <paramref name="scanAt"/> is the banked
  /// board's read time (0 = no snapshot), <paramref name="now"/> the batch clock.
  /// </summary>
  internal static ListWrite From(in LaneAnswer answer, long scanAt, long now)
  {
    var decision = answer.Decision;
    return new ListWrite(
      Ask: LaneEvaluation.HonestAsk(decision),
      Outcome: decision.Outcome,
      AnchorIsListing: decision.AnchorIsListing,
      Doubt: decision.Doubt,
      Source: answer.Lane?.Source,
      Sellers: decision.Census.Sellers,
      SaleCount: answer.Lane?.SampleCount ?? 0,
      BoardAgeHours: scanAt > 0 ? Math.Max(0, now - scanAt) / 3600.0 : null);
  }

  /// <summary>
  /// The router's List reason: the number, then where it came from in plain
  /// words - the board and how old the read is, or the going rate when there
  /// was no board to read. Empty when there is no write.
  /// </summary>
  internal string Reason()
  {
    if (Ask is not long ask)
      return "";

    // Format board read age with Durations.Ago (hours under a day, days beyond).
    var read = BoardAgeHours switch
    {
      null => "",
      < 1 => ", read under an hour ago",
      double h => $", read {Durations.Ago((long)(h * 3600))}",
    };
    var rate = $"the top of what it sells for ({SaleCount} sales)";

    // A board-anchored ask (one gil under a row) is the common case, whatever
    // the outcome; the absolute-line outcomes are named by what the board held.
    var story = Outcome switch
    {
      _ when AnchorIsListing =>
        $"under the cheapest real seller of {Sellers} on the board{read}",
      LaneOutcome.PremiumFromNq =>
        $"nothing on the board{read} and no HQ sales, so the NQ going rate plus your premium",
      LaneOutcome.CrazySkipped =>
        $"the board's one row is a lowball{read}, so {rate}",
      _ when BoardAgeHours is null =>
        $"no board read yet, so {rate}",
      _ =>
        $"nobody on the board{read}, so {rate}",
    };

    var dc = FromDc ? " The DC's sales set the going rate here." : "";
    return $"List: you'd write {ask:N0} - {story}.{dc}";
  }

  /// <summary>
  /// Plain-language doubt clause appended to router review sentences when
  /// <see cref="DoubtBranch"/> fired; empty for confident decisions. <c>NoTape</c>
  /// uses "too few" rather than "none" because it covers single-sale histories as well
  /// as zero-sale windows.
  /// </summary>
  internal static string DoubtClause(DoubtBranch doubt) => doubt switch
  {
    DoubtBranch.None => "",
    DoubtBranch.NoTape => "too few sales on your world to check the board against",
    DoubtBranch.DeadHeat => "the crashers and the crowd behind them tied, so we took the front of the line",
    DoubtBranch.UnconvictableHq => "priced under a better-quality row it could not call nonsense",
    _ => "the walk was not sure of itself",
  };
}
