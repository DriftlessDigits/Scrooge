using System.Reflection;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// <see cref="PricingItem.Copy"/> is how the pricing decision gets an item it may not
/// touch (round capsule 5): the door copies the live item into the snapshot, and the
/// decision works on a second copy. A property added to the item and left out of the
/// copy would reach the decision as its default - so every property is set here to a
/// value that is not its default, and must come back equal.
/// </summary>
public class PricingItemCopyTests
{
  [Fact]
  public void ACopy_CarriesEveryProperty_AndARaisedSetOfItsOwn()
  {
    var item = new PricingItem
    {
      SlotIndex = 7,
      ItemId = 5,
      ItemName = "Ingot",
      IsHq = true,
      Quantity = 9,
      RetainerName = "Retainer B",
      CurrentListingPrice = 1100,
      MbPrice = 1000,
      HistorySaleCount = 4,
      HistoryMedianPrice = 990,
      VendorPrice = 12,
      Result = PricingResult.LaneHeld,
      PriceChangePercent = 12.5f,
      FinalPrice = 999,
      ReceiptId = 31,
      RejectedPrice = 800,
      VendorFallbackFrom = PricingResult.BelowFloor,
      BypassPriceGuards = true,
      FromPriceCache = true,
      CachedPost = new CachedPostPlan(CachedPostRoute.PostCached, 5, true, 900, 1_790_000_000, "fresh", 31),
      MbAwaitDeadline = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc),
      MbAttempts = 2,
      MbTimedOut = true,
      MbDepthAtArm = 3,
      CommunityQueued = true,
      Lane = new LaneDecision { Outcome = LaneOutcome.Undercut, Anchor = 1000, Evidence = "a lane." },
      LaneEvidence = new StandingMemory.EvidenceSnapshot(1100, 5, 1_789_900_000, 1000),
      QueuedAction = StandingAction.Reprice,
    };
    item.RaisedFlagReasons.Add("lane_held");

    var copy = item.Copy();

    foreach (var property in typeof(PricingItem).GetProperties(BindingFlags.Public | BindingFlags.Instance))
    {
      var value = property.GetValue(item);
      var fallback = property.PropertyType.IsValueType ? Activator.CreateInstance(property.PropertyType) : null;
      Assert.False(Equals(value, fallback), $"{property.Name} is left at its default here - set it, so the copy is checked for it.");
      if (property.Name == nameof(PricingItem.RaisedFlagReasons))
        continue;
      Assert.True(Equals(value, property.GetValue(copy)), $"{property.Name} did not survive the copy.");
    }

    Assert.NotSame(item.RaisedFlagReasons, copy.RaisedFlagReasons);
    Assert.Equal(item.RaisedFlagReasons, copy.RaisedFlagReasons);
    copy.RaisedFlagReasons.Add("crasher_seat");
    Assert.DoesNotContain("crasher_seat", item.RaisedFlagReasons);
  }
}
