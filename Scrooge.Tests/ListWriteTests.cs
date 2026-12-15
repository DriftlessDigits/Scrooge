using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE LIST CELL IS THE WRITE (Board Pricing ruling 5, 2026-10-18). The number
/// the walk page's List cell shows and the number the router scores List with
/// are the same number: the price Scrooge would write today, derived from the
/// board the way the walk derives it. The witnesses - your own sale, the Look,
/// the DC - are asides, never the headline. These pin the derivation that lifts
/// out of the window: the spine's answer in, the write and its story out.
/// </summary>
public class ListWriteTests
{
  private const long ThreeHoursAgo = L.Now - 3 * 3600;

  /// <summary>Seventeen clears at 889 and three 1-gil hand-offs, the hand-offs newest.</summary>
  private static List<LaneSale> FutonTape()
  {
    var sales = new List<LaneSale>();
    for (var i = 0; i < 3; i++)
      sales.Add(new LaneSale(1, L.DaysAgo(1 + i), false));
    for (var i = 0; i < 17; i++)
      sales.Add(new LaneSale(889, L.DaysAgo(5 + i), false));
    return sales;
  }

  /// <summary>Eighteen sellers from 889 up, ten gil apart (receipt 18802's "18 listings at 889+").</summary>
  private static List<LaneListing> FutonBoard()
    => L.Board(Enumerable.Range(0, 18).Select(i => 889L + i * 10).ToArray());

  private static LaneAnswer Evaluate(
    List<LaneSale> sales, List<LaneListing> board,
    Func<IReadOnlyList<LaneSale>?>? community = null)
    => LaneEvaluation.Evaluate(sales, board, itemIsHq: false, hqPricing: false,
      L.Cfg(), L.Now, community, fallbackVelocityProvider: null, currentPrice: null);

  [Fact]
  public void TheFuton_TheWriteIsOneUnderTheCheapestRealSeller()
  {
    // The session-log scene (2026-10-18): the walk page said "no legal ask"
    // while the moves table showed List 989 off a sale from September. The
    // write off the board is 888 - one gil under the cheapest of eighteen
    // honest sellers - and that is what both surfaces show now.
    var write = ListWrite.From(Evaluate(FutonTape(), FutonBoard()), scanAt: ThreeHoursAgo, now: L.Now);

    Assert.Equal(888, write.Ask);
    Assert.Equal(LaneOutcome.Undercut, write.Outcome);
    Assert.True(write.AnchorIsListing);
    Assert.Equal(DoubtBranch.None, write.Doubt);
    Assert.Equal(LaneSource.Local, write.Source);
    Assert.Equal(18, write.Sellers);
    Assert.Equal(20, write.SaleCount);
    Assert.Equal(3.0, write.BoardAgeHours!.Value, 3);
  }

  [Fact]
  public void TheFuton_TheReasonNamesTheBoardAndTheRead()
  {
    var write = ListWrite.From(Evaluate(FutonTape(), FutonBoard()), scanAt: ThreeHoursAgo, now: L.Now);

    Assert.Equal("List: you'd write 888 - under the cheapest real seller of 18 on the board, read 3h ago.", write.Reason());
  }

  [Fact]
  public void AnEmptyBoard_TheWriteIsTheBandsTop_AndSaysSo()
  {
    // Nobody in the queue: the one pricing job the going rate keeps (ruling
    // 3). The Futon's band is 889-889, so the line is 889.
    var write = ListWrite.From(Evaluate(FutonTape(), L.Board()), scanAt: ThreeHoursAgo, now: L.Now);

    Assert.Equal(889, write.Ask);
    Assert.Equal(LaneOutcome.EmptyBoard, write.Outcome);
    Assert.False(write.AnchorIsListing);
    Assert.Equal(0, write.Sellers);
    Assert.Equal("List: you'd write 889 - nobody on the board, read 3h ago, so the top of what it sells for (20 sales).", write.Reason());
  }

  [Fact]
  public void NoBoardReadYet_TheReasonSaysSoInsteadOfInventingAnEmptyBoard()
  {
    // A bag item recon has never looked at: no banked snapshot, scanAt 0. The
    // spine prices it as an empty board (the going rate's top); the sentence
    // must not claim the board was read.
    var write = ListWrite.From(Evaluate(FutonTape(), L.Board()), scanAt: 0, now: L.Now);

    Assert.Equal(889, write.Ask);
    Assert.Null(write.BoardAgeHours);
    Assert.Equal("List: you'd write 889 - no board read yet, so the top of what it sells for (20 sales).", write.Reason());
  }

  [Fact]
  public void ThinHistoryAndNoBoard_IsNoWriteAtAll()
  {
    // One sale, nothing on the board (two that agree would speak - the thin
    // gate's own rule): the spine holds, and a hold is not a price. The
    // router scores List with nothing, exactly as it did before.
    var write = ListWrite.From(Evaluate(L.Sales(1, false, 500), L.Board()), scanAt: 0, now: L.Now);

    Assert.Null(write.Ask);
    Assert.Equal(LaneOutcome.HeldThinHistory, write.Outcome);
    Assert.Equal("", write.Reason());
  }

  [Fact]
  public void ACommunityLane_IsThinIceAndNamesTheDc()
  {
    // No local sales; the DC's ten clears at 1,000 become the going rate and
    // five sellers at 1,200 sit on the board. The write undercuts the board
    // (1,199); the doubt branch says the price came off a borrowed lane; the
    // sentence says whose sales those were.
    var dc = L.Sales(2, false, 1_000, 1_000, 1_000, 1_000, 1_000, 1_000, 1_000, 1_000, 1_000, 1_000);
    var answer = Evaluate(new List<LaneSale>(), L.Board(1_200, 1_200, 1_200, 1_200, 1_200), () => dc);

    var write = ListWrite.From(answer, scanAt: ThreeHoursAgo, now: L.Now);

    Assert.Equal(1_199, write.Ask);
    Assert.Equal(LaneSource.Community, write.Source);
    Assert.Equal(DoubtBranch.NoTape, write.Doubt);
    Assert.EndsWith("The DC's sales set the going rate here.", write.Reason());
  }

  [Fact]
  public void AFreshRead_SaysUnderAnHour()
  {
    var write = ListWrite.From(Evaluate(FutonTape(), FutonBoard()), scanAt: L.Now - 600, now: L.Now);
    Assert.Contains("read under an hour ago", write.Reason());
  }

  [Fact]
  public void A_month_old_board_read_is_told_in_days()
  {
    var write = T.Write(888, DoubtBranch.None, LaneSource.Local, boardAgeHours: 739);
    Assert.Contains("read 30d ago", write.Reason());
  }

  [Fact]
  public void HonestAsk_OneUnderAListing_TheLineItselfOtherwise()
  {
    static LaneDecision D(long? anchor, bool listing, bool cross = false) => new()
    {
      Outcome = LaneOutcome.Undercut,
      Anchor = anchor,
      AnchorIsListing = listing,
      CrossQualityCapped = cross,
      Evidence = "",
    };

    Assert.Equal(888, LaneEvaluation.HonestAsk(D(889, listing: true)));
    Assert.Equal(1_200, LaneEvaluation.HonestAsk(D(1_200, listing: false)));
    Assert.Equal(499, LaneEvaluation.HonestAsk(D(500, listing: false, cross: true)));
    Assert.Equal(1, LaneEvaluation.HonestAsk(D(1, listing: true)));
    Assert.Null(LaneEvaluation.HonestAsk(D(null, listing: false)));
  }

  [Fact]
  public void DoubtClause_SpeaksEveryBranchPlain_AndNothingForNone()
  {
    Assert.Equal("", ListWrite.DoubtClause(DoubtBranch.None));
    foreach (var branch in Enum.GetValues<DoubtBranch>())
    {
      if (branch == DoubtBranch.None) continue;
      var clause = ListWrite.DoubtClause(branch);
      Assert.False(string.IsNullOrWhiteSpace(clause), $"{branch} has no plain words");
      Assert.DoesNotContain(branch.ToString(), clause); // words, not the enum's name
    }
  }
}
