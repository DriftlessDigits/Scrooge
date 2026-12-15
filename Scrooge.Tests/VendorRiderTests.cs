using System;
using System.Linq;
using Scrooge;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Pure selection and retainer grouping for standing Pull &amp; Vendor rider rows under Principle B
/// (zero confidence-tier blocking).
/// </summary>
public class VendorRiderTests
{
  private sealed record Row(uint Id, string Retainer);

  private static Row Cand(uint id, string retainer) => new(id, retainer);

  [Fact]
  public void ByRetainer_EmptyCandidates_ReturnsEmptyMap()
  {
    Assert.Empty(VendorRider.ByRetainer(Array.Empty<Row>(), r => r.Retainer));
  }

  [Fact]
  public void ByRetainer_GroupsRidersByRetainer()
  {
    var candidates = new[]
    {
      Cand(1, "Bender"),
      Cand(2, "Fry"),
      Cand(3, "Bender"),
    };

    var byRetainer = VendorRider.ByRetainer(candidates, r => r.Retainer);

    Assert.Equal(2, byRetainer.Count);
    Assert.Equal(new uint[] { 1, 3 }, byRetainer["Bender"].Select(r => r.Id).OrderBy(x => x));
    Assert.Equal(new uint[] { 2 }, byRetainer["Fry"].Select(r => r.Id));
  }

  [Fact]
  public void ForRetainer_FiltersToOneRetainersRiders()
  {
    var candidates = new[]
    {
      Cand(1, "Bender"),
      Cand(2, "Fry"),
      Cand(3, "Bender"),
    };

    var benders = VendorRider.ForRetainer(candidates, r => r.Retainer, "Bender");

    Assert.Equal(new uint[] { 1, 3 }, benders.Select(r => r.Id).OrderBy(x => x));
  }

  [Fact]
  public void VendorReason_UsesReviewCopyOnlyWhenPlayerResolved()
  {
    Assert.Equal(
      "Pulled & vendored from Review.",
      VendorRider.VendorReason(playerResolved: true, new EffectiveFloor(75, FloorBinding.PlayerMinimum)));

    Assert.Equal(
      "Market price is below your 75g minimum.",
      VendorRider.VendorReason(playerResolved: false, new EffectiveFloor(75, FloorBinding.PlayerMinimum)));

    Assert.Equal(
      "Market price is below vendor (1,159g).",
      VendorRider.VendorReason(playerResolved: false, new EffectiveFloor(1159, FloorBinding.Vendor)));
  }
}
