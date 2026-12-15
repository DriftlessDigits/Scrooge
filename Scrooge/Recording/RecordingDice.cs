using System;

namespace Scrooge.Recording;

/// <summary>
/// THE DICE, RECORDED: an <see cref="IDice"/> over the real dice
/// that writes every roll into the Round's capsule - door <c>dice</c>, kind <c>roll</c>
/// (<c>Next(max)</c>: <c>{max, rolled}</c>) or <c>roll-range</c> (<c>Next(min, max)</c>:
/// <c>{min, max, rolled}</c>). Each roll asks the real dice exactly once and hands back what
/// they rolled; the record is written after the roll, so a replay serves the rolls in the
/// order the Round made them.
///
/// <para>Live it is <c>Plugin.Dice</c>, installed once over the one unseeded
/// <see cref="RandomDice"/>. With no capsule open it records nothing after one check; a fault
/// while recording goes to the capsule's fault path (<see cref="CapsuleWrites"/>), never to
/// the roller. Dalamud-free and linked into the tests.</para>
/// </summary>
internal sealed class RecordingDice : IDice
{
  /// <summary>The door the dice's records come through.</summary>
  internal const string Door = "dice";

  /// <summary>A roll under a ceiling: <c>Next(max)</c>, <c>{max, rolled}</c>.</summary>
  internal const string RollKind = "roll";

  /// <summary>A roll in a range: <c>Next(min, max)</c>, <c>{min, max, rolled}</c>.</summary>
  internal const string RollRangeKind = "roll-range";

  private readonly IDice _inner;
  private readonly ICapsuleSink _sink;

  /// <summary>The dice <paramref name="inner"/>, recorded into whatever capsule <paramref name="sink"/> holds open.</summary>
  /// <exception cref="ArgumentNullException">No sink (see <see cref="CapsuleWrites.Require"/>).</exception>
  internal RecordingDice(IDice inner, ICapsuleSink sink)
  {
    _inner = inner;
    _sink = CapsuleWrites.Require(sink, nameof(RecordingDice));
  }

  /// <inheritdoc/>
  public int Next(int maxExclusive)
  {
    var rolled = _inner.Next(maxExclusive);
    if (CapsuleWrites.IsOpen(_sink)) CapsuleWrites.Write(_sink, Door, RollKind, new { max = maxExclusive, rolled });
    return rolled;
  }

  /// <inheritdoc/>
  public int Next(int minInclusive, int maxExclusive)
  {
    var rolled = _inner.Next(minInclusive, maxExclusive);
    if (CapsuleWrites.IsOpen(_sink))
      CapsuleWrites.Write(_sink, Door, RollRangeKind, new { min = minInclusive, max = maxExclusive, rolled });
    return rolled;
  }
}
