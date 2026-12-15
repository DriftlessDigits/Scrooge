using System;

namespace Scrooge;

/// <summary>The undercut knobs the write reads: the style, the fixed amount, and the widest Humanized pinch.</summary>
/// <param name="Mode">The write style (<see cref="UndercutMode"/>).</param>
/// <param name="Amount">The gil a FixedAmount write subtracts.</param>
/// <param name="HumanizedMaxPinch">The widest pinch a Humanized Random Pinch rolls, in gil.</param>
internal readonly record struct UndercutStyle(UndercutMode Mode, int Amount, int HumanizedMaxPinch);

/// <summary>
/// Undercut write calculation: given the anchor seat chosen by the lane, determines
/// the numeric price to write. Shared by first-pass offerings answers and lane
/// anchor pricing. Own listings are matched, never undercut; every style clamps to >= 1 gil.
///
/// <para>The Humanized style rolls the injected <see cref="IDice"/>: first the style
/// (<c>Next(3)</c>: 0 stays Humanized and pinches, 1 is a Gentleman's Match, 2 is Clean
/// Numbers), then, on a pinch, the pinch itself (<c>Next(1, max + 1)</c>). No other style
/// rolls, and an own listing rolls nothing. Dalamud-free and linked into the tests.</para>
/// </summary>
internal static class UndercutWrite
{
  private sealed class ZeroDice : IDice
  {
    public int Next(int maxExclusive) => 0;
    public int Next(int minInclusive, int maxExclusive) => minInclusive;
  }

  /// <summary>Deterministic preview dice returning minimum bounds without touching live RNG.</summary>
  internal static readonly IDice PreviewDice = new ZeroDice();

  /// <summary>
  /// The price the write lands at for a board row at <paramref name="listingPrice"/>.
  /// </summary>
  /// <param name="listingPrice">The anchor row's unit price.</param>
  /// <param name="isOwnListing">True when the anchor is our own listing: matched as-is.</param>
  /// <param name="crossQuality">
  /// True when the anchor is a BETTER-quality row from the cross-quality rail.
  /// Matching it leaves the listing behind superior quality, so the price is
  /// forced strictly below it regardless of write style. The write remains
  /// quality-blind beyond this flag.
  /// </param>
  /// <param name="style">The undercut knobs, as they stand at this write.</param>
  /// <param name="dice">The rolls behind the Humanized style.</param>
  internal static int Apply(int listingPrice, bool isOwnListing, bool crossQuality, UndercutStyle style, IDice dice)
  {
    var price = ByStyle(listingPrice, isOwnListing, style, dice);
    return crossQuality
      ? (int)LanePricing.StrictlyUnder(price, listingPrice)
      : price;
  }

  /// <summary>The style arithmetic itself, quality-blind by design.</summary>
  private static int ByStyle(int listingPrice, bool isOwnListing, UndercutStyle style, IDice dice)
  {
    var effectiveMode = style.Mode;

    if (!isOwnListing && effectiveMode == UndercutMode.Humanized)
    {
      // 1/3 Random Pinch (stays Humanized), 1/3 Gentleman's Match, 1/3 Clean Numbers
      var roll = dice.Next(3);
      if (roll == 1)
        effectiveMode = UndercutMode.GentlemansMatch;
      else if (roll == 2)
        effectiveMode = UndercutMode.CleanNumbers;
      // roll == 0: stays Humanized -> random pinch branch below
    }

    if (isOwnListing)
      return listingPrice;  // own listing - keep as-is
    if (effectiveMode == UndercutMode.FixedAmount)
    {
      if (listingPrice <= 1 || style.Amount >= listingPrice)
        return (int)LanePricing.StepUnder(listingPrice);
      return listingPrice - style.Amount;
    }
    if (effectiveMode == UndercutMode.CleanNumbers)
    {
      if (listingPrice <= 50)
        return (int)LanePricing.StepUnder(listingPrice);

      var p = listingPrice - 1;
      if (p > 100000) p = p / 100 * 100;
      else if (p > 10000) p = p / 50 * 50;
      else if (p > 1000) p = p / 25 * 25;
      else if (p > 500) p = p / 10 * 10;
      else p = p / 5 * 5;
      return Math.Max(p, 1);
    }
    if (effectiveMode == UndercutMode.Humanized)
    {
      var pinch = dice.Next(1, style.HumanizedMaxPinch + 1);
      return Math.Max(listingPrice - pinch, 1);
    }

    return listingPrice;  // GentlemansMatch - copy price exactly
  }
}
