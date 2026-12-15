namespace Scrooge;

/// <summary>
/// What Settings displays for the GC seal-to-gil rate: either a read-only measured summary
/// once enough stamped ventures exist, or the editable placeholder fallback below that threshold.
/// </summary>
/// <param name="IsMeasured">True when routing uses the empirical venture rate and ignores the config placeholder.</param>
/// <param name="MeasuredText">Read-only summary line when <paramref name="IsMeasured"/> is true; otherwise null.</param>
internal readonly record struct SealRatePresentation(bool IsMeasured, string? MeasuredText);

/// <summary>
/// Pure presentation decision for the GC seal-to-gil rate in Settings, linked into
/// <c>Scrooge.Tests</c> so the ten-venture threshold readout stays honest.
/// </summary>
internal static class SealRateDisplay
{
  /// <summary>
  /// Chooses between the read-only measured venture rate and the editable fallback input.
  /// </summary>
  /// <param name="measuredRate">Empirical rate from <c>VentureReturns.EmpiricalSealToGilRate</c>, or null when under 10 stamped ventures.</param>
  /// <returns>Presentation state indicating whether a measured rate is active and its display text.</returns>
  internal static SealRatePresentation Describe(int? measuredRate)
    => measuredRate is int measured
      ? new SealRatePresentation(true, $"Measured from your ventures: ~{measured} gil/seal")
      : new SealRatePresentation(false, null);
}
