using System;

namespace Scrooge;

/// <summary>
/// THE DICE: every random roll that can change a price comes from here - today that is
/// the Humanized undercut's two rolls (the style pick, then the pinch; see
/// <see cref="UndercutWrite"/>). Held by <c>Scrooge.Tests/OrderRuleTests</c>, which fails
/// on a random source made anywhere else unless the roll only decides timing or
/// cosmetics and is named there with its reason.
///
/// <para>Why one source: a Round replayed out of game only prices an item the same way if
/// the roll behind the price is the one the Round rolled. The live plugin owns one
/// unseeded <see cref="RandomDice"/> (behind the recording dice at <c>Plugin.Dice</c>,
/// <c>Recording/RecordingDice.cs</c>, which keeps each roll); test-linked code never reaches
/// it and takes the dice as an argument. The shape is one call per roll, so a recorder
/// can wrap any implementation and keep each roll as it is made.</para>
///
/// <para>Dalamud-free and linked into the tests.</para>
/// </summary>
internal interface IDice
{
  /// <summary>A roll in [0, <paramref name="maxExclusive"/>), the contract of <see cref="Random.Next(int)"/>.</summary>
  int Next(int maxExclusive);

  /// <summary>A roll in [<paramref name="minInclusive"/>, <paramref name="maxExclusive"/>), the contract of <see cref="Random.Next(int, int)"/>.</summary>
  int Next(int minInclusive, int maxExclusive);
}

/// <summary>
/// The dice over <see cref="Random"/>: unseeded live (exactly the one
/// <c>new Random()</c> the board handler rolled before), seeded when a test wants the
/// same rolls every time.
/// </summary>
internal sealed class RandomDice : IDice
{
  private readonly Random _random;

  /// <summary>Unseeded: the live dice.</summary>
  internal RandomDice() => _random = new Random();

  /// <summary>Seeded: the same <paramref name="seed"/> gives the same rolls in the same order.</summary>
  internal RandomDice(int seed) => _random = new Random(seed);

  /// <inheritdoc/>
  public int Next(int maxExclusive) => _random.Next(maxExclusive);

  /// <inheritdoc/>
  public int Next(int minInclusive, int maxExclusive) => _random.Next(minInclusive, maxExclusive);
}
