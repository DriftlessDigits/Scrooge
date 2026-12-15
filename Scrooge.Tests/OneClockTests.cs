using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE ONE CLOCK, through the banked pricing door. <c>BoardCache.EvaluateBanked</c> -
/// the composition behind the relist preview, the board mirror and the router's write -
/// judged its sale ages on <c>DateTimeOffset.UtcNow</c>; its pure half,
/// <see cref="LaneEvaluation.EvaluateBanked"/>, now reads the clock it is handed. These
/// drive that door with a fake clock and get exact answers that a system-clock read
/// cannot give: every time below sits years before the machine running the suite.
///
/// <para>Why the tape is shaped this way: the half-life weights are memoryless, so between
/// two times that both come after every sale, each sale's weight shrinks by the same
/// factor and the going rate cannot move. Age moves the answer only while some sales sit
/// at or after the clock, where their age floors at zero (the replay case: a Round judged
/// at its recorded time, against a ring that has since learned of later sales).</para>
/// </summary>
public class OneClockTests
{
  private const long Day = 86_400;

  /// <summary>Day zero of the tape: 2023-11-14, years before any machine that runs this.</summary>
  private const long DayZero = 1_700_000_000;

  /// <summary>Eleven clears at 2,000 on day zero, nine at 1,000 on day sixty - twenty sales, the whole window.</summary>
  private static List<SaleHistorySchema.BankedSale> Ring()
  {
    var ring = new List<SaleHistorySchema.BankedSale>();
    for (var i = 0; i < 11; i++)
      ring.Add(new SaleHistorySchema.BankedSale(2000, 1, false, DayZero, ""));
    for (var i = 0; i < 9; i++)
      ring.Add(new SaleHistorySchema.BankedSale(1000, 1, false, DayZero + 60 * Day, ""));
    return ring;
  }

  private static LaneAnswer EvaluateAt(IClock clock, IReadOnlyList<MarketEvents.BoardListing>? snapshot = null, bool isHq = false)
    => LaneEvaluation.EvaluateBanked(clock, Ring(), snapshot ?? [], isHq, L.Cfg(),
      communityProvider: null, fallbackVelocityProvider: null, currentAsk: null);

  [Fact]
  public void TheBankedWrite_MovesWithTheClockItIsHanded()
  {
    // An empty board lists at the band's top (ruling 3), so the ask IS the weighted p75.
    //
    // Day 30: the day-zero clears are 30 days old (weight 0.5 each, 5.5 in all); the
    // day-60 sales are ahead of the clock, age zero (weight 1 each, 9). The top quarter
    // starts past 10.875 of 14.5, beyond the nine 1,000s: the band's top is 2,000.
    var clock = FakeClock.AtUnix(DayZero + 30 * Day);
    var early = EvaluateAt(clock);

    Assert.Equal(LaneOutcome.EmptyBoard, early.Decision.Outcome);
    Assert.Equal(2000, LaneEvaluation.HonestAsk(early.Decision));

    // Day 60: the clears are 60 days old (0.25 each, 2.75); the nine are fresh (9). The
    // top quarter starts at 8.8125 of 11.75, inside the 1,000s: the band's top is 1,000.
    clock.Advance(TimeSpan.FromDays(30));
    var late = EvaluateAt(clock);

    Assert.Equal(LaneOutcome.EmptyBoard, late.Decision.Outcome);
    Assert.Equal(1000, LaneEvaluation.HonestAsk(late.Decision));
  }

  [Fact]
  public void TheBankedWrite_IsTheSpineAtTheClocksSecond_OverThePinchesQueue()
  {
    // The extraction moved the board projection with the clock read: an HQ item walks
    // the HQ rows only, an NQ item the combined line with quality flagged per row (A12).
    // Pinned against the spine itself, at the clock's own second.
    var clock = FakeClock.AtUnix(DayZero + 61 * Day);
    var snapshot = new List<MarketEvents.BoardListing>
    {
      new("A", 1, IsHq: false, UnitPrice: 900, IsOwn: false),
      new("B", 1, IsHq: true, UnitPrice: 1500, IsOwn: false),
      new("C", 1, IsHq: false, UnitPrice: 1200, IsOwn: true),
    };
    var lane = Ring().Select(r => new LaneSale(r.UnitPrice, r.SaleTime, r.IsHq)).ToList();

    foreach (var isHq in new[] { false, true })
    {
      var board = snapshot.Where(l => !isHq || l.IsHq)
        .Select(l => new LaneListing(l.UnitPrice, l.IsOwn, l.IsHq)).ToList();
      var spine = LaneEvaluation.Evaluate(lane, board, isHq, isHq, L.Cfg(),
        DayZero + 61 * Day, communityProvider: null, fallbackVelocityProvider: null, currentPrice: null);

      var banked = EvaluateAt(clock, snapshot, isHq);

      Assert.Equal(spine.Decision.Outcome, banked.Decision.Outcome);
      Assert.Equal(spine.Decision.Anchor, banked.Decision.Anchor);
      Assert.Equal(spine.Decision.Census, banked.Decision.Census);
      Assert.Equal(spine.Lane, banked.Lane);
    }
  }

  [Fact]
  public void TheWallTime_SpellsUnixSecondsAndUtc_OffOneReading()
  {
    var clock = FakeClock.AtUnix(DayZero);

    Assert.Equal(DayZero, clock.UnixSeconds());
    Assert.Equal(DateTimeKind.Utc, clock.UtcDateTime().Kind);
    Assert.Equal(clock.UtcNow.UtcDateTime, clock.UtcDateTime());
  }

  [Fact]
  public void TheFakeClock_MovesBothReadingsTogether_AndNeverBack()
  {
    var clock = new FakeClock(DateTimeOffset.FromUnixTimeSeconds(DayZero), nowMs: 5_000);

    clock.Advance(TimeSpan.FromMilliseconds(2_500));

    Assert.Equal(7_500, clock.NowMs);
    Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(DayZero).AddMilliseconds(2_500), clock.UtcNow);
    Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromSeconds(-1)));
  }
}
