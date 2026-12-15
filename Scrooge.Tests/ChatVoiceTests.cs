using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Unit tests for <see cref="ChatVoice"/> player-facing chat lines, ensuring plain-English
/// below-floor wording and ASCII formatting across all bindings and fallbacks.
/// </summary>
public class ChatVoiceTests
{
  [Fact]
  public void BelowFloor_NamesMarketPriceAndBindingFloor_AcrossAllBindings()
  {
    var playerMin = ChatVoice.BelowFloor(
      "Walnut Chair", PriceFloor.Effective(PriceFloorMode.None, 0, 75), 60);
    Assert.Equal((ChatGate.Errors, true), (playerMin.Gate, playerMin.IsError));
    Assert.Equal(": Market price (60g) is below your 75g minimum.", playerMin.After);
    Assert.Equal("Walnut Chair: Market price (60g) is below your 75g minimum.", playerMin.Unlinked);

    var vendor = ChatVoice.BelowFloor(
      "Test Ingot", PriceFloor.Effective(PriceFloorMode.Vendor, 1_159, 0), 900);
    Assert.Equal("Test Ingot: Market price (900g) is below vendor (1,159g).", vendor.Unlinked);

    var enclave = ChatVoice.BelowFloor(
      "Test Ingot", PriceFloor.Effective(PriceFloorMode.DomanEnclave, 1_159, 0), 900);
    Assert.Equal("Test Ingot: Market price (900g) is below Doman Enclave (2,318g).", enclave.Unlinked);

    var none = PriceFloor.Effective(PriceFloorMode.Vendor, vendorPrice: null, minimumListingPrice: 0);
    Assert.Equal(FloorBinding.None, none.Binding);
    var fallback = ChatVoice.BelowFloor("Test Ingot", none, 900);
    Assert.Equal("Test Ingot: Market price (900g) is below your price floor.", fallback.Unlinked);
    Assert.DoesNotContain("vendor", fallback.Unlinked);
    Assert.DoesNotContain("Enclave", fallback.Unlinked);
  }

  [Fact]
  public void OwnSalesFallback_UsesAsciiDashWithoutEmDash()
  {
    var line = ChatVoice.OwnSalesFallback("Test Ingot", 800, 3);
    Assert.Equal((ChatGate.PriceAdjustments, false), (line.Gate, line.IsError));
    Assert.Equal(": Market is silent - using your own sale history (800 gil, sold 3d ago)", line.After);
    Assert.Equal("Test Ingot: Market is silent - using your own sale history (800 gil, sold 3d ago)", line.Unlinked);
    Assert.DoesNotContain("\u2014", line.Unlinked);
  }
}
