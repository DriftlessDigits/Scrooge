using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Exponential moving-average pace tracker for finished runs (milliseconds per item).
/// Updates both an overall seed (quoted before a pinch processes its first item) and
/// per-stage keys (quoted per row on <see cref="StageRail"/>) with a 0.7/0.3 blend.
///
/// <para>Pure arithmetic linked into <c>Scrooge.Tests</c>; UI callers handle reading
/// <c>Plugin.Configuration</c> and saving updated values once per run.</para>
/// </summary>
internal static class PaceBank
{
  /// <summary>
  /// How much of the banked pace survives a new measurement. 0.7 prior / 0.3 sample:
  /// slow to move on one weird run, quick enough to follow a real change over a
  /// handful. The one place this number exists.
  /// </summary>
  internal const float PriorWeight = 0.7f;

  /// <summary>
  /// Blends one fresh measurement into the prior banked pace. Non-positive priors mean
  /// no prior sample exists, so the first sample is adopted whole.
  /// </summary>
  internal static float Blend(float prior, float sample)
    => prior <= 0f ? sample : (prior * PriorWeight) + (sample * (1f - PriorWeight));

  /// <summary>
  /// Whether this run updates the overall per-item pace seed. GC turn-in and the coffer
  /// rider have distinct cadences and update only their own stage keys.
  /// </summary>
  internal static bool CountsTowardOverall(bool isGcRun, bool isCofferRun)
    => !isGcRun && !isCofferRun;

  /// <summary>
  /// Computes overall and per-stage pace updates from a finished run, or
  /// <see cref="PaceUpdate.None"/> when items processed or elapsed time is non-positive.
  ///
  /// <para>When <paramref name="stageKey"/> is null (runs outside a Round stage), only
  /// the overall pace updates. <paramref name="stagePaces"/> is read-only.</para>
  /// </summary>
  internal static PaceUpdate Record(
    long elapsedMs, int itemsProcessed,
    bool isGcRun, bool isCofferRun,
    string? stageKey,
    float overallPrior,
    IReadOnlyDictionary<string, float> stagePaces)
  {
    if (itemsProcessed <= 0 || elapsedMs <= 0) return PaceUpdate.None;

    var pace = (float)elapsedMs / itemsProcessed;

    float? overall = CountsTowardOverall(isGcRun, isCofferRun)
      ? Blend(overallPrior, pace)
      : null;

    (string Key, float Value)? stage = null;
    if (stageKey != null)
    {
      stagePaces.TryGetValue(stageKey, out var prior);
      stage = (stageKey, Blend(prior, pace));
    }

    return new PaceUpdate(overall, stage);
  }

  /// <summary>
  /// Updated pace values from a finished run (null when unchanged). <see cref="Any"/>
  /// gates a single configuration save across both values.
  /// </summary>
  internal readonly record struct PaceUpdate(float? Overall, (string Key, float Value)? Stage)
  {
    /// <summary>A run that taught nothing.</summary>
    internal static PaceUpdate None => new(null, null);

    /// <summary>True when something changed and the bank is worth persisting.</summary>
    internal bool Any => Overall != null || Stage != null;
  }
}
