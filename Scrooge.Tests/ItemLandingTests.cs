using System.Reflection;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// What the pricing decision lands on the item is <see cref="ItemLanding"/>, and the
/// decision works on a copy, so a field it sets that the landing does not carry would be
/// decided and then lost (round capsule 5). Every <see cref="PricingItem"/> property is
/// either landed or named below as one the decision never sets; a new property fails
/// here until it is placed.
/// </summary>
public class ItemLandingTests
{
  /// <summary>The item's properties the decision reads but never sets, and why.</summary>
  private static readonly Dictionary<string, string> NotLanded = new()
  {
    [nameof(PricingItem.SlotIndex)] = "identity",
    [nameof(PricingItem.ItemId)] = "identity, set by the panel read",
    [nameof(PricingItem.ItemName)] = "identity, set by the panel read",
    [nameof(PricingItem.IsHq)] = "identity, set by the panel read",
    [nameof(PricingItem.Quantity)] = "set by the panel read",
    [nameof(PricingItem.RetainerName)] = "set by the panel read",
    [nameof(PricingItem.CurrentListingPrice)] = "the standing ask, set by the panel read",
    [nameof(PricingItem.MbPrice)] = "the first pass's board read",
    [nameof(PricingItem.HistorySaleCount)] = "the history stats, set at the entry",
    [nameof(PricingItem.HistoryMedianPrice)] = "the history stats, set at the entry",
    [nameof(PricingItem.VendorPrice)] = "set by the panel read",
    [nameof(PricingItem.BypassPriceGuards)] = "the triage ruling, set upstream",
    [nameof(PricingItem.FromPriceCache)] = "the per-run cache hit, set by the board read",
    [nameof(PricingItem.CachedPost)] = "the banked Look, stamped at enqueue",
    [nameof(PricingItem.MbAwaitDeadline)] = "the board read's wait state",
    [nameof(PricingItem.MbAttempts)] = "the board read's wait state",
    [nameof(PricingItem.MbTimedOut)] = "the board read's wait state",
    [nameof(PricingItem.MbDepthAtArm)] = "the board read's wait state",
    [nameof(PricingItem.QueuedAction)] = "the triage verb",
    [nameof(PricingItem.ReceiptId)] = "written by apply: the verdict's AdoptedReceiptId, or the receipt insert",
    [nameof(PricingItem.RaisedFlagReasons)] = "written by apply, one reason per FlagRaise effect",
  };

  private static readonly PropertyInfo[] ItemProps =
    typeof(PricingItem).GetProperties(BindingFlags.Public | BindingFlags.Instance);

  private static readonly PropertyInfo[] LandingProps =
    typeof(ItemLanding).GetProperties(BindingFlags.Public | BindingFlags.Instance)
      .Where(p => p.Name != "EqualityContract").ToArray();

  [Fact]
  public void EveryItemProperty_IsLandedOrNamedAsNeverDecided()
  {
    var landed = LandingProps.Select(p => p.Name).ToHashSet();
    foreach (var property in ItemProps)
      Assert.True(landed.Contains(property.Name) ^ NotLanded.ContainsKey(property.Name),
        $"{property.Name}: land it on ItemLanding, or name it in NotLanded - exactly one.");

    foreach (var property in LandingProps)
    {
      var onItem = typeof(PricingItem).GetProperty(property.Name);
      Assert.True(onItem != null, $"ItemLanding.{property.Name} has no PricingItem field to land on.");
      Assert.Equal(onItem!.PropertyType, property.PropertyType);
    }
  }

  [Fact]
  public void OfAndLandOn_CarryEveryLandedField()
  {
    var item = new PricingItem
    {
      Result = PricingResult.Applied,
      FinalPrice = 999,
      RejectedPrice = 1500,
      PriceChangePercent = 50f,
      VendorFallbackFrom = PricingResult.BelowFloor,
      Lane = new LaneDecision { Outcome = LaneOutcome.Undercut, Anchor = 1000, Evidence = "a lane." },
      LaneEvidence = new StandingMemory.EvidenceSnapshot(1100, 5, 1_789_900_000, 1000),
      CommunityQueued = true,
    };

    var landing = ItemLanding.Of(item)!;
    var onto = new PricingItem();
    landing.LandOn(onto);

    foreach (var property in LandingProps)
    {
      var source = typeof(PricingItem).GetProperty(property.Name)!;
      var value = source.GetValue(item);
      var fallback = source.PropertyType.IsValueType ? Activator.CreateInstance(source.PropertyType) : null;
      Assert.False(Equals(value, fallback), $"{property.Name} is left at its default here - set it, so it is checked.");
      Assert.True(Equals(value, property.GetValue(landing)), $"ItemLanding.Of dropped {property.Name}.");
      Assert.True(Equals(value, source.GetValue(onto)), $"LandOn dropped {property.Name}.");
    }
  }
}
