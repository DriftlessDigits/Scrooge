namespace Scrooge.Tests;

/// <summary>
/// The dice, scripted: a test queues the rolls it wants, and the dice hand them out in
/// order and keep every range they were asked for, so a test pins which branch rolled
/// and what it asked. Rolling past the script, or a scripted roll outside the range the
/// caller asked for, throws - a test never prices off a roll it did not mean. One
/// instance per test.
/// </summary>
internal sealed class FakeDice : IDice
{
  private readonly Queue<int> _rolls;

  /// <summary>Dice that will answer <paramref name="rolls"/>, in order.</summary>
  internal FakeDice(params int[] rolls) => _rolls = new Queue<int>(rolls);

  /// <summary>Every roll asked for, as (min inclusive, max exclusive), in order.</summary>
  internal List<(int Min, int Max)> Asked { get; } = [];

  /// <inheritdoc/>
  public int Next(int maxExclusive) => Next(0, maxExclusive);

  /// <inheritdoc/>
  public int Next(int minInclusive, int maxExclusive)
  {
    Asked.Add((minInclusive, maxExclusive));
    if (_rolls.Count == 0)
      throw new InvalidOperationException($"The dice were rolled ({minInclusive}..{maxExclusive}) past their script.");
    var roll = _rolls.Dequeue();
    if (roll < minInclusive || roll >= maxExclusive)
      throw new InvalidOperationException($"Scripted roll {roll} is outside the asked range {minInclusive}..{maxExclusive}.");
    return roll;
  }
}
