using System.Globalization;
using Scrooge;
using Xunit;

namespace Scrooge.Tests;

public class MoneyTextTests
{
  [Theory]
  [InlineData(0L, "0")]
  [InlineData(950L, "950")]
  [InlineData(1_234_567L, "1,234,567")]
  [InlineData(-42_500L, "-42,500")]
  public void Gil_FormatsInvariantWithThousandsSeparators(long amount, string expected)
    => Assert.Equal(expected, MoneyText.Gil(amount));

  [Theory]
  [InlineData(0L, true, "+0")]
  [InlineData(0L, false, "0")]
  [InlineData(1_234L, true, "+1,234")]
  [InlineData(1_234L, false, "+1,234")]
  [InlineData(-1_234L, true, "-1,234")]
  [InlineData(-1_234L, false, "-1,234")]
  public void SignedGil_AppliesExplicitSignAndRespectsSignZero(long delta, bool signZero, string expected)
    => Assert.Equal(expected, MoneyText.SignedGil(delta, signZero));

  [Theory]
  [InlineData(0L, "0")]
  [InlineData(950L, "950")]
  [InlineData(1_000L, "1k")]
  [InlineData(12_600L, "12.6k")]
  [InlineData(842_000L, "842k")]
  [InlineData(1_250_000L, "1.3M")]
  [InlineData(275_400_000L, "275.4M")]
  [InlineData(-42_500L, "-42.5k")]
  [InlineData(1_500_000_000L, "1.50B")]
  [InlineData(-1_500_000_000L, "-1.50B")]
  public void Compact_FormatsScaleReadableWithLowercaseK(long amount, string expected)
    => Assert.Equal(expected, MoneyText.Compact(amount));

  [Theory]
  [InlineData(0L, "+0")]
  [InlineData(25_000L, "+25k")]
  [InlineData(-25_000L, "-25k")]
  [InlineData(1_500_000_000L, "+1.50B")]
  public void SignedCompact_PrefixesExplicitSign(long amount, string expected)
    => Assert.Equal(expected, MoneyText.SignedCompact(amount));

  [Theory]
  [InlineData(0L, 1.0, "")]
  [InlineData(999L, 1.0, "")]
  [InlineData(1_000L, 1_000.0, "k")]
  [InlineData(999_999L, 1_000.0, "k")]
  [InlineData(1_000_000L, 1_000_000.0, "M")]
  [InlineData(1_000_000_000L, 1_000_000_000.0, "B")]
  [InlineData(-1_000L, 1_000.0, "k")]
  [InlineData(-1_000_000L, 1_000_000.0, "M")]
  [InlineData(long.MinValue, 1_000_000_000.0, "B")]
  public void PickScale_SelectsExpectedTierIncludingNegativesAndMinValue(long value, double expectedFactor, string expectedSuffix)
  {
    var (factor, suffix) = MoneyText.PickScale(value);
    Assert.Equal(expectedFactor, factor);
    Assert.Equal(expectedSuffix, suffix);
  }

  [Fact]
  public void ScaleTiers_AreOrderedDescendingWithLowercaseK()
  {
    Assert.Equal(3, MoneyText.ScaleTiers.Length);
    Assert.Equal((1_000_000_000L, 1_000_000_000.0, "B", "0.00"),
      (MoneyText.ScaleTiers[0].Threshold, MoneyText.ScaleTiers[0].Factor, MoneyText.ScaleTiers[0].Suffix, MoneyText.ScaleTiers[0].CompactFormat));
    Assert.Equal((1_000_000L, 1_000_000.0, "M", "0.0"),
      (MoneyText.ScaleTiers[1].Threshold, MoneyText.ScaleTiers[1].Factor, MoneyText.ScaleTiers[1].Suffix, MoneyText.ScaleTiers[1].CompactFormat));
    Assert.Equal((1_000L, 1_000.0, "k", "0.#"),
      (MoneyText.ScaleTiers[2].Threshold, MoneyText.ScaleTiers[2].Factor, MoneyText.ScaleTiers[2].Suffix, MoneyText.ScaleTiers[2].CompactFormat));
  }

  [Fact]
  public void Compact_HandlesMinValueAndNonEnglishCultureInvariantly()
  {
    var minCompact = MoneyText.Compact(long.MinValue);
    Assert.StartsWith("-", minCompact);
    Assert.EndsWith("B", minCompact);

    var prior = CultureInfo.CurrentCulture;
    try
    {
      CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
      Assert.Equal("1,234,567", MoneyText.Gil(1_234_567));
      Assert.Equal("12.6k", MoneyText.Compact(12_600));
      Assert.Equal("1.3M", MoneyText.Compact(1_250_000));
    }
    finally
    {
      CultureInfo.CurrentCulture = prior;
    }
  }
}
