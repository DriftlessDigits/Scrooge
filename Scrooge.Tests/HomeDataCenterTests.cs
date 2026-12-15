using System.Collections.Generic;
using Scrooge;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The community-history scope after Patch 7.58: the World sheet's DataCenter column names
/// the region (labelled by its first data center) and the world's own data center sits in
/// the column after it. Rows below are the game's own, read 2026-11-10 from the installed
/// game on Dalamud 15.0.4.0 (WorldDCGroupType: 1 Elemental, 4 Aether, 5 Primal, 6 Chaos,
/// 7 Light, 8 Crystal, 11 Dynamis; regions 1 Japan, 2 North America, 3 Europe).
/// </summary>
public class HomeDataCenterTests
{
  private static readonly Dictionary<uint, HomeDataCenter.DataCenterRow> Rows = new()
  {
    [1] = new("Elemental", 1),
    [4] = new("Aether", 2),
    [5] = new("Primal", 2),
    [6] = new("Chaos", 3),
    [7] = new("Light", 3),
    [8] = new("Crystal", 2),
    [11] = new("Dynamis", 2),
  };

  private static HomeDataCenter.DataCenterRow? Row(uint id) => Rows.TryGetValue(id, out var r) ? r : null;

  [Theory]
  [InlineData(55u, 4u, 5u, "Primal")]   // Lamia: the region column says Aether, its own says Primal
  [InlineData(54u, 4u, 4u, "Aether")]   // Faerie: both agree
  [InlineData(91u, 4u, 8u, "Crystal")]  // Balmung
  [InlineData(406u, 4u, 11u, "Dynamis")] // Halicarnassus
  [InlineData(56u, 6u, 7u, "Light")]    // Phoenix: Europe's first data center is Chaos
  public void The_world_s_own_data_center_answers_not_the_region_s_first(uint world, uint region, uint own, string expected)
  {
    Assert.Equal(expected, HomeDataCenter.Resolve(world, region, own, Row, out var refusal));
    Assert.Null(refusal);
  }

  [Fact]
  public void A_data_center_outside_the_region_column_s_region_is_refused_in_words()
  {
    // Lamia's own column pointing into Europe: the layout moved again, never guess.
    Assert.Null(HomeDataCenter.Resolve(55, 4, 7, Row, out var refusal));
    Assert.Equal("world 55's data center Light is not in the region its world row names (data center 4): the World sheet's layout may have moved again", refusal);
  }

  [Fact]
  public void No_data_center_of_its_own_is_refused()
  {
    Assert.Null(HomeDataCenter.Resolve(55, 4, 0, Row, out var refusal));
    Assert.Equal("world 55 names no data center of its own", refusal);
  }

  [Fact]
  public void A_data_center_the_game_data_does_not_hold_is_refused()
  {
    Assert.Null(HomeDataCenter.Resolve(55, 4, 99, Row, out var refusal));
    Assert.Equal("world 55 names data center 99, which the game data does not hold", refusal);
  }
}
