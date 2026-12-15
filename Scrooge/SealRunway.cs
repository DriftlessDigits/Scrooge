using System;

namespace Scrooge;

/// <summary>
/// The seal rate the GC exit actually scored at, plus everything the reason
/// string needs to say so out loud. A discounted score that narrates like a
/// full-rate score is a display lie, and this codebase treats those as
/// first-order bugs - so the effective rate and its justification travel
/// together, never as two operands a caller can drift apart.
/// </summary>
/// <param name="BaseRate">The undiscounted gil-per-seal the batch carried (empirical or config placeholder).</param>
/// <param name="EffectiveRate">What GC scoring must actually multiply seals by.</param>
/// <param name="Discounted">True when the curve took anything off the rate.</param>
/// <param name="Stock">The venture token stock the curve read, or null when the read failed.</param>
/// <param name="Factor">The curve's multiplier at that stock (1 = full value, 0 = worthless).</param>
internal readonly record struct SealRate(
  int BaseRate,
  double EffectiveRate,
  bool Discounted,
  int? Stock,
  double Factor)
{
  /// <summary>
  /// Honesty clause appended to the turn-in reason (and lifted onto the GC
  /// group header). Empty when nothing was discounted so full-rate verdicts read
  /// cleanly. Stated in venture tokens rather than runway weeks.
  /// </summary>
  internal string Narration => Discounted && Stock is int stock
    ? Factor <= 0.0
      ? $" Seals scored at nothing this round - {stock:N0} ventures stocked, past the point where more seals buy anything you'd use."
      : $" Seal value reduced this round - {stock:N0} ventures stocked, so seals count at ~{Factor * 100:0}% of face."
    : "";
}

/// <summary>
/// Stock-anchored seal S-curve. Pure - no game, no storage, no config statics;
/// linked into Scrooge.Tests.
///
/// <para><b>Direct token stock anchor.</b> Scores seals at full value at or below
/// <c>fullBelow</c> (default 1,000 tokens), zero at or above <c>zeroAbove</c>
/// (default 3,000 tokens), and follows a smoothstep curve in between (0.5 at the
/// 2,000-token midpoint). Anchoring directly on token count keeps the reserve
/// self-centering through scoring alone without indirect runway-week conversions
/// or procedural triggers.</para>
///
/// <para>Changes scoring only (never fires runs). Routing overrides on curve-scored
/// verdicts indicate when the anchors need tuning.</para>
/// </summary>
internal static class SealRunway
{
  /// <summary>
  /// The curve's value multiplier at a given stock: 1.0 at/below
  /// <paramref name="fullBelow"/>, 0.0 at/above <paramref name="zeroAbove"/>,
  /// smoothstep (3t²-2t³) falling between. Degenerate anchors (crossed or
  /// equal) collapse to a hard step at the melt line rather than dividing by
  /// zero - a broken config degrades to a cliff, never to a premium.
  /// </summary>
  internal static double CurveFactor(int stock, int fullBelow, int zeroAbove)
  {
    // Melt line first, so degenerate anchors (equal or crossed) resolve as the
    // cliff: at the shared line you are stocked, not short.
    if (stock >= zeroAbove) return 0.0;
    if (stock <= fullBelow) return 1.0;
    if (zeroAbove <= fullBelow) return 0.0;

    var t = (stock - fullBelow) / (double)(zeroAbove - fullBelow);
    var s = t * t * (3.0 - 2.0 * t); // smoothstep: 0 at the full line, 1 at the melt line
    return 1.0 - s;
  }

  /// <summary>
  /// The effective gil-per-seal for one batch.
  ///
  /// Fails toward CURRENT BEHAVIOR in every uncertain case - a failed stock
  /// read means the curve is unknowable, and the router never discounts blind.
  /// </summary>
  /// <param name="baseRate">Batch gil-per-seal (empirical or config placeholder).</param>
  /// <param name="ventureStock">Current venture token stock, or null when the read failed.</param>
  /// <param name="fullBelow">At or below this stock, seals score at full value.</param>
  /// <param name="zeroAbove">At or above this stock, seals score at nothing.</param>
  internal static SealRate Effective(int baseRate, int? ventureStock, int fullBelow, int zeroAbove)
  {
    if (ventureStock is not int stock || stock < 0)
      return new SealRate(baseRate, baseRate, false, null, 1.0);

    var factor = CurveFactor(stock, fullBelow, zeroAbove);
    return factor >= 1.0
      ? new SealRate(baseRate, baseRate, false, stock, 1.0)
      : new SealRate(baseRate, baseRate * factor, true, stock, factor);
  }
}
