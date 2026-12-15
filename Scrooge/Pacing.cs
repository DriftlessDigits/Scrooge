using System;

namespace Scrooge;

/// <summary>
/// The executors' per-action humanizer, written once. Deliberately independent of
/// <c>Configuration.EnableJitter</c> (a bell-scoped knob that defaults off):
/// pacing is "non-negotiable" per the spec - it must not be coupled to a
/// plugin-wide toggle a player might flip for unrelated reasons. Bands stay at the
/// call sites, which is where the spec's "Pacing and humanization" table reads.
///
/// <para>The pinch's own <c>ApplyJitter</c> is NOT this rule and does not live here:
/// it is config-gated and floored at 1000ms.</para>
/// </summary>
internal static class Pacing
{
  /// <summary>Base +- uniform jitter, floored at 1ms. The caller lends its randomness.</summary>
  internal static int Jitter(Random rng, int baseMs, int band)
  {
    var offset = (int)(((rng.NextDouble() * 2.0) - 1.0) * band);
    return Math.Max(1, baseMs + offset);
  }

  // Mean-preserving uniform jitter bands around executor click, panel, and settle waits.
  // Independent of Configuration.EnableJitter so bell pacing never falls back to flat delays.

  /// <summary>A click-to-click step: a menu opened, the next thing pressed. 30-170 ms around 100.</summary>
  internal static int Click() => Jitter(Random.Shared, 100, 70);

  /// <summary>A panel step: a window asked to open or close, then acted on. 300-700 ms around 500.</summary>
  internal static int Panel() => Jitter(Random.Shared, 500, 200);

  /// <summary>A settle wait the game needs (server round trip, list fill): the base +- 30%.</summary>
  internal static int Settle(int baseMs) => Jitter(Random.Shared, baseMs, baseMs * 3 / 10);
}
