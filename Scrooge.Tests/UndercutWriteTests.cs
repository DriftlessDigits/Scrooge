using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE UNDERCUT WRITE AND ITS DICE (round capsule 4): the Humanized style's rolls come
/// from the injected <see cref="IDice"/>, so a scripted roll pins each branch and a seeded
/// one repeats a price. The rolls are pinned through the dice door - which rolls were asked
/// for, in what range, in what order - because that order is what a recording will keep.
/// </summary>
public class UndercutWriteTests
{
  private static readonly UndercutStyle Humanized = new(UndercutMode.Humanized, Amount: 1, HumanizedMaxPinch: 3);

  [Fact]
  public void HumanizedRollZero_StaysHumanized_AndPinchesByTheSecondRoll()
  {
    var dice = new FakeDice(0, 2);

    var price = UndercutWrite.Apply(1696, isOwnListing: false, crossQuality: false, Humanized, dice);

    Assert.Equal(1694, price);
    Assert.Equal(new[] { (0, 3), (1, 4) }, dice.Asked); // the style pick, then the pinch up to the max
  }

  [Fact]
  public void HumanizedRollOne_IsAGentlemansMatch_AndRollsNoPinch()
  {
    var dice = new FakeDice(1);

    var price = UndercutWrite.Apply(1696, isOwnListing: false, crossQuality: false, Humanized, dice);

    Assert.Equal(1696, price);
    Assert.Equal(new[] { (0, 3) }, dice.Asked);
  }

  [Fact]
  public void HumanizedRollTwo_IsCleanNumbers_AndRollsNoPinch()
  {
    var dice = new FakeDice(2);

    var price = UndercutWrite.Apply(1696, isOwnListing: false, crossQuality: false, Humanized, dice);

    Assert.Equal(1675, price); // 1695 rounded down to the 25s
    Assert.Equal(new[] { (0, 3) }, dice.Asked);
  }

  [Fact]
  public void TheWidestPinch_IsTheKnob()
  {
    var dice = new FakeDice(0, 10);

    var price = UndercutWrite.Apply(1696, isOwnListing: false, crossQuality: false,
      Humanized with { HumanizedMaxPinch = 10 }, dice);

    Assert.Equal(1686, price);
    Assert.Equal(new[] { (0, 3), (1, 11) }, dice.Asked);
  }

  [Fact]
  public void AnOwnListing_IsMatched_AndRollsNothing()
  {
    var dice = new FakeDice();

    var price = UndercutWrite.Apply(1698, isOwnListing: true, crossQuality: false, Humanized, dice);

    Assert.Equal(1698, price);
    Assert.Empty(dice.Asked);
  }

  [Theory]
  [InlineData(UndercutMode.FixedAmount, 1696, 1691)]
  [InlineData(UndercutMode.GentlemansMatch, 1696, 1696)]
  [InlineData(UndercutMode.CleanNumbers, 1696, 1675)]
  [InlineData(UndercutMode.CleanNumbers, 40, 39)]
  [InlineData(UndercutMode.FixedAmount, 3, 2)]
  public void TheOtherStyles_RollNothing(UndercutMode mode, int listing, int expected)
  {
    var dice = new FakeDice();

    var price = UndercutWrite.Apply(listing, isOwnListing: false, crossQuality: false,
      new UndercutStyle(mode, Amount: 5, HumanizedMaxPinch: 3), dice);

    Assert.Equal(expected, price);
    Assert.Empty(dice.Asked);
  }

  [Theory]
  [InlineData(50, 100, 49)]
  [InlineData(50, 50, 49)]
  [InlineData(1, 100, 1)]
  [InlineData(100, 10, 90)]
  public void FixedAmount_AboveOneGil_StepsDownByOne_WhenAmountMatchesOrExceedsListingPrice(
    int listingPrice, int amount, int expected)
  {
    var dice = new FakeDice();

    var price = UndercutWrite.Apply(listingPrice, isOwnListing: false, crossQuality: false,
      new UndercutStyle(UndercutMode.FixedAmount, amount, HumanizedMaxPinch: 3), dice);

    Assert.Equal(expected, price);
    Assert.Empty(dice.Asked);
  }

  [Fact]
  public void ACrossQualityAnchor_IsBeaten_NotMatched()
  {
    var price = UndercutWrite.Apply(1696, isOwnListing: false, crossQuality: true,
      new UndercutStyle(UndercutMode.GentlemansMatch, 1, 3), new FakeDice());

    Assert.Equal(1695, price);
  }

  [Fact]
  public void TheSameSeed_WritesTheSamePrices_AndThisSeedWalksEveryBranch()
  {
    // Seed 3 rolls: pinch 3, Clean Numbers, pinch 2, pinch 1 - then seed 5 opens on a match.
    var first = Writes(new RandomDice(3), 4);
    var again = Writes(new RandomDice(3), 4);

    Assert.Equal(new[] { 1693, 1675, 1694, 1695 }, first);
    Assert.Equal(first, again);
    Assert.Equal(new[] { 1696 }, Writes(new RandomDice(5), 1));
  }

  [Fact]
  public void PreviewDice_ReturnsMinimumBoundsDeterministically_AcrossWriteStyles()
  {
    var preview = UndercutWrite.PreviewDice;
    Assert.Equal(0, preview.Next(3));
    Assert.Equal(0, preview.Next(3));
    Assert.Equal(1, preview.Next(1, 11));
    Assert.Equal(5, preview.Next(5, 6));

    Assert.Equal(9975, UndercutWrite.Apply(10_000, isOwnListing: false, crossQuality: false,
      new UndercutStyle(UndercutMode.CleanNumbers, 1, 5), preview));
    Assert.Equal(9995, UndercutWrite.Apply(10_000, isOwnListing: false, crossQuality: false,
      new UndercutStyle(UndercutMode.FixedAmount, 5, 1), preview));
    Assert.Equal(10_000, UndercutWrite.Apply(10_000, isOwnListing: false, crossQuality: false,
      new UndercutStyle(UndercutMode.GentlemansMatch, 1, 1), preview));
    // Humanized with PreviewDice picks roll=0 (random pinch) and minInclusive=1.
    Assert.Equal(9999, UndercutWrite.Apply(10_000, isOwnListing: false, crossQuality: false,
      new UndercutStyle(UndercutMode.Humanized, 1, 10), preview));
    Assert.Equal(10_000, UndercutWrite.Apply(10_000, isOwnListing: true, crossQuality: false,
      new UndercutStyle(UndercutMode.Humanized, 1, 10), preview));
    Assert.Equal(9999, UndercutWrite.Apply(10_000, isOwnListing: false, crossQuality: true,
      new UndercutStyle(UndercutMode.GentlemansMatch, 1, 1), preview));
  }

  private static List<int> Writes(IDice dice, int count)
    => Enumerable.Range(0, count)
      .Select(_ => UndercutWrite.Apply(1696, isOwnListing: false, crossQuality: false, Humanized, dice))
      .ToList();
}
