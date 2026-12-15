using Scrooge;
using Xunit;

namespace Scrooge.Tests;

public class ItemVariantTests
{
  [Theory]
  [InlineData(0u, false, 0u)]
  [InlineData(44100u, false, 44100u)]
  [InlineData(999_999u, false, 999_999u)]
  [InlineData(0u, true, 1_000_000u)]
  [InlineData(44100u, true, 1_044_100u)]
  [InlineData(999_999u, true, 1_999_999u)]
  public void Encode_AppliesHqOffsetOnlyWhenHq(uint itemId, bool isHq, uint expected)
    => Assert.Equal(expected, ItemVariant.Encode(itemId, isHq));

  [Theory]
  [InlineData(0u, 0u, false)]
  [InlineData(44100u, 44100u, false)]
  [InlineData(999_999u, 999_999u, false)]
  [InlineData(1_000_000u, 0u, true)]
  [InlineData(1_044_100u, 44100u, true)]
  public void DecodeUint_ExtractsItemIdAndQuality(uint variantId, uint expectedId, bool expectedHq)
  {
    var (itemId, isHq) = ItemVariant.Decode(variantId);
    Assert.Equal(expectedId, itemId);
    Assert.Equal(expectedHq, isHq);
  }

  [Theory]
  [InlineData(0L, 0u, false)]
  [InlineData(999_999L, 999_999u, false)]
  [InlineData(1_000_000L, 0u, true)]
  [InlineData(1_044_100L, 44100u, true)]
  public void DecodeLong_ExtractsItemIdAndQuality(long code, uint expectedId, bool expectedHq)
  {
    var (itemId, isHq) = ItemVariant.Decode(code);
    Assert.Equal(expectedId, itemId);
    Assert.Equal(expectedHq, isHq);
  }

  [Theory]
  [InlineData(0UL, 0u, false)]
  [InlineData(999_999UL, 999_999u, false)]
  [InlineData(1_000_000UL, 0u, true)]
  [InlineData(1_044_100UL, 44100u, true)]
  public void DecodeUlong_ExtractsItemIdAndQuality(ulong code, uint expectedId, bool expectedHq)
  {
    var (itemId, isHq) = ItemVariant.Decode(code);
    Assert.Equal(expectedId, itemId);
    Assert.Equal(expectedHq, isHq);
  }

  [Theory]
  [InlineData(0u, false)]
  [InlineData(44100u, false)]
  [InlineData(999_999u, false)]
  [InlineData(1_000_000u, true)]
  [InlineData(1_044_100u, true)]
  public void IsHqId_MatchesThresholdAcrossIntegerWidths(uint value, bool expected)
  {
    Assert.Equal(expected, ItemVariant.IsHqId(value));
    Assert.Equal(expected, ItemVariant.IsHqId((long)value));
    Assert.Equal(expected, ItemVariant.IsHqId((ulong)value));
  }

  [Theory]
  [InlineData(20001, false, 20001)]
  [InlineData(20001, true, 1_020_001)]
  [InlineData(0, true, 1_000_000)]
  public void EncodeIcon_And_IsHqIcon_MatchHqIconOffset(int baseIconId, bool isHq, int expected)
  {
    var encoded = ItemVariant.EncodeIcon(baseIconId, isHq);
    Assert.Equal(expected, encoded);
    Assert.Equal(isHq, ItemVariant.IsHqIcon(encoded));
  }

  [Theory]
  [InlineData(0, false)]
  [InlineData(999_999, false)]
  [InlineData(1_000_000, true)]
  [InlineData(1_044_100, true)]
  public void IsHqIcon_Boundaries(int iconId, bool expected)
    => Assert.Equal(expected, ItemVariant.IsHqIcon(iconId));

  [Theory]
  [InlineData(1u, false)]
  [InlineData(44100u, false)]
  [InlineData(1u, true)]
  [InlineData(44100u, true)]
  [InlineData(999_999u, true)]
  public void RoundTrip_And_BellCommitParity(uint itemId, bool isHq)
  {
    var encoded = ItemVariant.Encode(itemId, isHq);
    var (decodedId, decodedHq) = ItemVariant.Decode(encoded);
    Assert.Equal(itemId, decodedId);
    Assert.Equal(isHq, decodedHq);

    var bellVariant = new BellVariant(itemId, isHq);
    var bellEncoded = BellCommit.Encode(bellVariant);
    Assert.Equal((long)encoded, bellEncoded);

    var bellDecoded = BellCommit.Decode(bellEncoded);
    Assert.Equal(bellVariant, bellDecoded);
  }
}
