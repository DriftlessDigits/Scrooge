using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Unit tests for <see cref="ItemNameIndex"/> ensuring marketable priority, case-insensitive resolution,
/// and skipping of row 0 and empty names.
/// </summary>
public sealed class ItemNameIndexTests
{
  [Fact]
  public void Build_SkipsRowZeroAndEmptyNames()
  {
    var index = ItemNameIndex.Build([
      new ItemNameRow(0, "Row Zero Item", IsMarketable: true),
      new ItemNameRow(10, "", IsMarketable: true),
      new ItemNameRow(11, "   ", IsMarketable: true),
      new ItemNameRow(12, "Iron Ore", IsMarketable: true),
    ]);

    Assert.Equal(1, index.Count);
    Assert.False(index.TryResolve("Row Zero Item", out _));
    Assert.False(index.TryResolve("", out _));
    Assert.False(index.TryResolve("   ", out _));
    Assert.False(index.TryResolve(null, out _));
    Assert.True(index.TryResolve("Iron Ore", out var id));
    Assert.Equal(12u, id);
  }

  [Fact]
  public void Build_PrioritizesFirstMarketableRow_OverEarlierAndLaterNonMarketableRows()
  {
    var index = ItemNameIndex.Build([
      new ItemNameRow(100, "Duplicate Sword", IsMarketable: false),
      new ItemNameRow(200, "Duplicate Sword", IsMarketable: true),
      new ItemNameRow(300, "Duplicate Sword", IsMarketable: true),
      new ItemNameRow(400, "Duplicate Sword", IsMarketable: false),
    ]);

    Assert.True(index.TryResolve("Duplicate Sword", out var id));
    Assert.Equal(200u, id);
  }

  [Fact]
  public void Build_FallsBackToFirstNonMarketableRow_WhenNoMarketableRowSharesName()
  {
    var index = ItemNameIndex.Build([
      new ItemNameRow(101, "Quest Token", IsMarketable: false),
      new ItemNameRow(202, "Quest Token", IsMarketable: false),
    ]);

    Assert.True(index.TryResolve("Quest Token", out var id));
    Assert.Equal(101u, id);
  }

  [Fact]
  public void TryResolve_IsCaseInsensitive_AndMarketableDedupeIsCaseInsensitive()
  {
    var index = ItemNameIndex.Build([
      new ItemNameRow(50, "Cobalt Ingot", IsMarketable: false),
      new ItemNameRow(51, "cobalt ingot", IsMarketable: true),
      new ItemNameRow(52, "COBALT INGOT", IsMarketable: true),
    ]);

    Assert.Equal(1, index.Count);
    Assert.True(index.TryResolve("CoBaLt InGoT", out var id));
    Assert.Equal(51u, id);

    Assert.False(index.TryResolve("Nonexistent Item", out var missing));
    Assert.Equal(0u, missing);
  }
}
