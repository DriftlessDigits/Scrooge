using System;

namespace Scrooge;

// Its own file rather than a corner of Configuration.cs, and for one reason: nothing
// here touches Dalamud, so the test project can link it. Configuration.cs cannot be
// linked - it opens with Dalamud usings and would drag the game into the tests - and a
// migration that can only be checked by launching FFXIV is a migration nobody checks.

/// <summary>
/// HOW THE HAND WRITES THE NUMBER, once the seat is already chosen. The lane picks
/// the SEAT - which row of the board we sit in front of - and that decision is the
/// whole of the pricing judgement. This enum is downstream of it: given the seat,
/// how does the hand actually write the price on the ticket?
///
/// <para>None of these modes moves us to a different place in the queue; they
/// differ only in the last few gil of the number and in how machine-made it looks
/// to somebody reading the board. That is why a mode may be swapped at any time
/// without re-deriving anything upstream - it is a write style, not a price
/// calculation.</para>
///
/// <para><b>Numbers are frozen.</b> Every member carries its explicit ordinal
/// because a persisted config stores the int, not the name. Value 1 is retired and
/// must never be reissued - see <see cref="LegacyUndercutMode"/>.</para>
/// </summary>
public enum UndercutMode
{
  /// <summary>Subtract a fixed gil amount from the lowest listing.</summary>
  FixedAmount = 0,
  /// <summary>Match the lowest listing exactly - no undercut.</summary>
  GentlemansMatch = 2,
  /// <summary>Undercut by rounding down to a clean number. Interval scales with price.</summary>
  CleanNumbers = 3,
  /// <summary>Randomly picks Random Pinch, Gentleman's Match, or Clean Numbers per item.</summary>
  Humanized = 4
}

/// <summary>
/// One-way fold from the retired Percentage mode (ordinal 1) into
/// <see cref="UndercutMode.FixedAmount"/>. Preserves <see cref="Configuration.UndercutAmount"/>
/// as a small gil offset rather than guessing a new value.
///
/// <para>Enforced structurally in <see cref="Configuration.UndercutMode"/> so out-of-range
/// deserialized ordinals normalize on load. Pure and public for testability.</para>
/// </summary>
public static class LegacyUndercutMode
{
  /// <summary>The retired Percentage ordinal. Frozen; never reissue it.</summary>
  public const int RetiredPercentage = 1;

  /// <summary>
  /// The stored mode as it should be honoured. Any value that is not a live member
  /// - the retired 1, or garbage from a hand-edited config - folds to
  /// <see cref="UndercutMode.FixedAmount"/>, the default the plugin ships with.
  /// </summary>
  public static UndercutMode Fold(UndercutMode stored)
    => Enum.IsDefined(stored) ? stored : UndercutMode.FixedAmount;
}
