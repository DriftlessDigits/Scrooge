using System.Text.Json;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE REPLAY SET (Board Pricing, ruled 2026-10-18). 382 receipts had called a live
/// board "empty" because every seller sat more than 3x above what the item sold for
/// lately, and the item was listed under the whole crowd off its sales history (the
/// Folded Futon: 18 sellers from 889, three 1-gil hand-offs on the tape, listed at
/// the top of what it sells for - 1). The law now: the board sets the price, the
/// 3x line is a flag on the surface and never a reason to skip anyone, and a board
/// with sellers on it is never empty.
///
/// <para>A receipt records the board as a floor and a count ("18 listings at
/// 889+"), not row by row, so each board is rebuilt as a flat crowd at its floor -
/// the one shape where the pile is the line and the only legal answer is an undercut.
/// This pins "under the floor", not the step judgment on the real shapes. Exported
/// from a copy of the receipts table at ratification; the rows' ids are the
/// receipts' ids.</para>
/// </summary>
public class EmptyBoardReplayTests
{
  private sealed record Replay(long id, uint item, bool hq, int rows, long floor, int flagged,
    double bandLow, double median, double bandHigh, int sales, double? perDay);

  private static readonly IReadOnlyList<Replay> Set = JsonSerializer.Deserialize<List<Replay>>(
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "empty-board-replay.json")),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

  private static LaneDecision Replayed(Replay r, long? currentPrice = null)
    => LanePricing.Decide(
      L.Board(Enumerable.Repeat(r.floor, r.rows).ToArray()),
      L.Banded(r.bandLow, r.median, r.bandHigh, r.sales), r.perDay, L.Cfg(), currentPrice);

  [Fact]
  public void TheSetIsTheRatificationCount()
    => Assert.Equal(382, Set.Count);

  [Fact]
  public void TheFoldedFuton_PricesUnderTheCrowdAt889_NotAtItsOneGilTape()
  {
    var futon = Set.Single(r => r.id == 18802);
    Assert.Equal((18, 889L, 3), (futon.rows, futon.floor, futon.sales));

    var d = Replayed(futon);

    Assert.Equal(LaneOutcome.Undercut, d.Outcome);
    Assert.True(d.AnchorIsListing);
    Assert.Equal(889, d.Anchor);
    Assert.Equal(18, d.Census.Dreamers); // every seller flagged, every seller still in line
  }

  [Fact]
  public void EveryLiveBoard_ResolvesToAnUndercutOfItsFront_NeverUnderTheWholeCrowd()
  {
    var wrong = new List<string>();
    foreach (var r in Set)
    {
      var d = Replayed(r);
      if (d.Outcome == LaneOutcome.EmptyBoard || !d.AnchorIsListing || d.Anchor != r.floor)
        wrong.Add($"#{r.id} item {r.item}: {r.rows} at {r.floor}+ -> {d.Outcome} {d.Anchor}");
    }
    Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(10)) + (wrong.Count > 10 ? $"\n... {wrong.Count} boards" : ""));
  }

  [Fact]
  public void AHeldAskUnderAnAllFlaggedBoard_DoesNotReadAsTheCrasher()
  {
    // "Reachable" restated (Board Pricing 2026-10-18): the flag line no longer
    // bounds the walk, but it still bounds the crasher-seat test, because that
    // flag is about OUR seat - a held ask a quarter under eighteen 889 dreamers
    // on a 1-gil tape is not a lowball putting pressure on nobody, it is the
    // only sane ask on the board. The census counts the 18 as sellers and as
    // flagged, and none of them as a competitor the held ask could be a crasher to.
    var futon = Set.Single(r => r.id == 18802);
    var d = Replayed(futon, currentPrice: 700);

    Assert.Equal(18, d.Census.Sellers);
    Assert.Equal(18, d.Census.Dreamers);
    Assert.Equal(0, d.Census.Competitors);
    Assert.False(LanePricing.HeldAskReadsAsCrasher(700, d.Census));
  }

  [Fact]
  public void FlaggedRowsAreSellers_NotCompetitors_AndTheWalkStillReachesThem()
  {
    // The Highland Fence board: one real seller at 248,000 and two 55M walls on
    // a 117,603 going rate. The walk undercuts the 248,000; the census says 3
    // sellers, 1 competitor, 2 flagged - and the held-ask test measures its gap
    // against the 248,000, never against a wish.
    var d = LanePricing.Decide(L.Board(248_000, 54_999_900, 55_000_000), L.Lane(117_603, 5), null, L.Cfg());

    Assert.Equal(LaneOutcome.Undercut, d.Outcome);
    Assert.Equal(248_000, d.Anchor);
    Assert.Equal((3, 1, 2), (d.Census.Sellers, d.Census.Competitors, d.Census.Dreamers));
    Assert.Equal(248_000, d.Census.CompetitorFloor);
  }

  [Fact]
  public void SeveralLowballsWithNothingBehindThem_AreAPack_AndThePileIsTheLine()
  {
    // The ticket's open case ("a queue where every row was skipped as a lone
    // crazy") can only ever be ONE row: two or more rows under half the band
    // floor are a pack, and a pack with nothing behind it is the whole queue -
    // nobody engineers a crowd, so the walk takes its front. No band-top ask
    // ever seats behind a pile, whatever the seat budget says.
    var d = LanePricing.Decide(L.Board(3, 7, 15, 31, 63), L.Banded(900, 1_000, 1_100, 12), null, L.Cfg(seatBudget: 4));

    Assert.Equal(LaneOutcome.Undercut, d.Outcome);
    Assert.Equal(3, d.Anchor);
    Assert.True(d.AnchorIsListing);
    Assert.Equal(0, d.CraziesSkipped);
    Assert.Equal(1, d.Census.Seat);
  }
}
