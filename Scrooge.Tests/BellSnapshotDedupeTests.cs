using System.Collections.Generic;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Pins the summoning-bell snapshot dedupe policy so fresh retainer balance reads
/// within the 60-second window are never dropped when player gil stayed flat.
/// </summary>
public class BellSnapshotDedupeTests
{
  private const long LastTs = 1_790_000_000;
  private const long PlayerGil = 500_000;

  private static Dictionary<string, long> Prior(params (string Name, long Gil)[] rows)
  {
    var dict = new Dictionary<string, long>();
    foreach (var (name, gil) in rows)
      dict[name] = gil;
    return dict;
  }

  [Fact]
  public void UnchangedPlayerAndAllRetainers_WithinSixtySeconds_Skips()
  {
    var skip = BellSnapshotDedupe.ShouldSkip(
      nowUnix: LastTs + 59,
      playerGil: PlayerGil,
      currentRetainers: [("Ada", 100_000), ("Bo", 250_000)],
      lastTimestamp: LastTs,
      lastPlayerGil: PlayerGil,
      lastRetainers: Prior(("Ada", 100_000), ("Bo", 250_000)));

    Assert.True(skip);
  }

  [Fact]
  public void RetainerBalanceMoved_WithUnchangedPlayerGil_Writes()
  {
    var skip = BellSnapshotDedupe.ShouldSkip(
      nowUnix: LastTs + 15,
      playerGil: PlayerGil,
      currentRetainers: [("Ada", 100_091), ("Bo", 250_000)],
      lastTimestamp: LastTs,
      lastPlayerGil: PlayerGil,
      lastRetainers: Prior(("Ada", 100_000), ("Bo", 250_000)));

    Assert.False(skip);
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void AddedOrRemovedRetainer_Writes(bool added)
  {
    var current = added
      ? new List<(string, long)> { ("Ada", 100_000), ("Bo", 250_000), ("Cy", 0) }
      : new List<(string, long)> { ("Ada", 100_000) };

    var skip = BellSnapshotDedupe.ShouldSkip(
      nowUnix: LastTs + 15,
      playerGil: PlayerGil,
      currentRetainers: current,
      lastTimestamp: LastTs,
      lastPlayerGil: PlayerGil,
      lastRetainers: Prior(("Ada", 100_000), ("Bo", 250_000)));

    Assert.False(skip);
  }

  [Fact]
  public void NullOrEmptyPriorRetainers_Writes()
  {
    var current = new List<(string, long)> { ("Ada", 100_000) };

    Assert.False(BellSnapshotDedupe.ShouldSkip(
      nowUnix: LastTs + 10, playerGil: PlayerGil, currentRetainers: current,
      lastTimestamp: LastTs, lastPlayerGil: PlayerGil, lastRetainers: null));

    Assert.False(BellSnapshotDedupe.ShouldSkip(
      nowUnix: LastTs + 10, playerGil: PlayerGil, currentRetainers: current,
      lastTimestamp: LastTs, lastPlayerGil: PlayerGil, lastRetainers: new Dictionary<string, long>()));

    Assert.False(BellSnapshotDedupe.ShouldSkip(
      nowUnix: LastTs + 10, playerGil: PlayerGil, currentRetainers: current,
      lastTimestamp: null, lastPlayerGil: null, lastRetainers: null));
  }

  [Fact]
  public void SixtySecondsOrMoreElapsed_Writes()
  {
    var skip = BellSnapshotDedupe.ShouldSkip(
      nowUnix: LastTs + 60,
      playerGil: PlayerGil,
      currentRetainers: [("Ada", 100_000), ("Bo", 250_000)],
      lastTimestamp: LastTs,
      lastPlayerGil: PlayerGil,
      lastRetainers: Prior(("Ada", 100_000), ("Bo", 250_000)));

    Assert.False(skip);
  }

  [Fact]
  public void PlayerGilChanged_Writes()
  {
    var skip = BellSnapshotDedupe.ShouldSkip(
      nowUnix: LastTs + 15,
      playerGil: PlayerGil + 500,
      currentRetainers: [("Ada", 100_000), ("Bo", 250_000)],
      lastTimestamp: LastTs,
      lastPlayerGil: PlayerGil,
      lastRetainers: Prior(("Ada", 100_000), ("Bo", 250_000)));

    Assert.False(skip);
  }
}
