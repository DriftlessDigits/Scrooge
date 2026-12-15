using System;
using System.Globalization;

namespace Scrooge;

/// <summary>The whole unit a coarse age landed on. See <see cref="Durations.Coarse"/>.</summary>
internal enum AgeUnit
{
  /// <summary>Under a minute - too recent to put a number on.</summary>
  JustNow,
  Minutes,
  Hours,
  Days,
}

/// <summary>
/// Consolidated relative duration formatters across the plugin (fit checks, board ages,
/// market tables, and run logs).
///
/// <para>Four distinct grammars coexist intentionally because callers differ in rounding,
/// minute/hour cutoffs, and unit granularity (<c>Span</c> rounds to nearest minute while
/// <c>Elapsed</c> floors; day thresholds sit at 24h, 36h, or 48h). Sharing constants and
/// <see cref="Coarse"/> keeps shared boundaries aligned without altering caller wording.
/// Pure and Dalamud-free (linked into <c>Scrooge.Tests</c>).</para>
/// </summary>
internal static class Durations
{
  private const long Minute = 60;
  private const long Hour = 60 * Minute;
  private const long Day = 24 * Hour;

  /// <summary>Seconds in one 24-hour day.</summary>
  internal const long DaySeconds = Day;

  /// <summary>
  /// Where the precise pair stops counting minutes. Past an hour and a half, a
  /// minute count is more digits than the reader is using.
  /// </summary>
  private const long MinuteRungEnds = 90 * Minute;

  /// <summary>Where <see cref="Elapsed"/> stops counting hours - a day and a half.</summary>
  private const long ElapsedHourRungEnds = 36 * Hour;

  /// <summary>
  /// Formats a forward-looking duration (round estimate, retainer countdown, rail ETA):
  /// "&lt;1m" under a minute, nearest minutes under 90m, and decimal hours above that
  /// (never uses days).
  /// </summary>
  internal static string Span(long seconds)
  {
    var s = Math.Max(0, seconds);
    if (s < Minute) return "<1m";
    // Round to the nearest minute so small durations do not understate by nearly half.
    if (s < MinuteRungEnds) return string.Create(CultureInfo.InvariantCulture, $"{(s + 30) / Minute}m");
    return string.Create(CultureInfo.InvariantCulture, $"{s / (double)Hour:0.#}h");
  }

  /// <summary>
  /// HOW LONG AGO, bare: minutes under 90m, decimal hours under 36h, decimal days
  /// past that. Never negative (clock skew reads as "0m"). The caller supplies the
  /// " ago" - most of them are building a longer clause around it ("last look 3.1d
  /// ago", "prices were checked 40m ago - still fresh").
  ///
  /// <para>Floors where <see cref="Span"/> rounds to nearest, and that is the
  /// difference between the two: overstating an age by half a minute claims evidence
  /// is staler than it is, while understating a span promises a round will finish
  /// before it can.</para>
  /// </summary>
  internal static string Elapsed(long seconds)
  {
    var s = Math.Max(0, seconds);
    if (s < MinuteRungEnds) return string.Create(CultureInfo.InvariantCulture, $"{s / Minute}m");
    // Floor to the tenth before formatting so "0.#" never rounds an age such as 1.96h up to "2h".
    if (s < ElapsedHourRungEnds) return string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(s / (double)Hour * 10) / 10:0.#}h");
    return string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(s / (double)Day * 10) / 10:0.#}d");
  }

  /// <summary>
  /// "just now" / "12m ago" / "2h ago" / "3d ago" - the table grammar, whole units
  /// with the suffix baked in. Coarsens as it ages because that is how the number is
  /// used: nobody reprices on the difference between 61 and 74 days. A future stamp
  /// (clock skew, a restored DB) reads "just now" rather than a negative age - the
  /// one thing it certainly is not is old.
  /// </summary>
  internal static string Ago(long secondsAgo)
    => Coarse(secondsAgo, Day) switch
    {
      (AgeUnit.JustNow, _) => "just now",
      (AgeUnit.Minutes, var n) => $"{n}m ago",
      (AgeUnit.Hours, var n) => $"{n}h ago",
      var (_, n) => $"{n}d ago",
    };

  /// <summary>
  /// Relative age for values already counted in whole days ("today" for 0 or negative,
  /// otherwise "Nd ago"). Delegated to by <see cref="OnMarket.DayAge"/> alongside
  /// <see cref="OnMarket.Relative"/> and <see cref="RipenessSensors.AgeText"/>.
  /// </summary>
  internal static string DayAge(int days) => days <= 0 ? "today" : $"{days}d ago";

  /// <summary>
  /// THE COARSE BUCKETING, once: which whole unit an age belongs in and how many of
  /// them, with no wording attached. Two callers render these buckets in two
  /// deliberately different voices - the table's abbreviations
  /// (<see cref="Ago"/>) and the run log's spelled-out words
  /// (<see cref="RunLogVoice.Age"/>) - and splitting the arithmetic from the wording
  /// keeps shared boundaries aligned while allowing intentional format differences.
  ///
  /// <para><paramref name="daysBeginAt"/> is where hours give way to days, and it is
  /// a parameter because the two callers really do differ: the table turns over at
  /// 24h, the run log carries "47 hours old" to 48h. Named here rather than spelled
  /// twice, so the divergence is a value one can read instead of a coincidence one
  /// has to notice.</para>
  ///
  /// <para>Never negative: a future stamp buckets as <see cref="AgeUnit.JustNow"/>.</para>
  /// </summary>
  internal static (AgeUnit Unit, long Value) Coarse(long seconds, long daysBeginAt)
  {
    var s = Math.Max(0, seconds);
    if (s < Minute) return (AgeUnit.JustNow, 0);
    if (s < Hour) return (AgeUnit.Minutes, s / Minute);
    if (s < daysBeginAt) return (AgeUnit.Hours, s / Hour);
    return (AgeUnit.Days, s / Day);
  }

  /// <summary>Where the run log's hour rung ends - a full two days. See <see cref="Coarse"/>.</summary>
  internal const long RunLogDaysBeginAt = 2 * Day;

  /// <summary>Whole elapsed days in <paramref name="seconds"/>, clamped at zero for negative values.</summary>
  internal static int WholeDays(long seconds)
    => seconds <= 0 ? 0 : (int)Math.Min(int.MaxValue, seconds / Day);

  /// <summary>Unix timestamp <paramref name="days"/> whole days before <paramref name="nowUnix"/>.</summary>
  internal static long DaysAgo(long nowUnix, int days)
    => nowUnix - (long)days * Day;

  /// <summary>Formats a countdown or elapsed duration as "Nm SSs" or "Ns", clamped at zero.</summary>
  internal static string Clock(long seconds)
  {
    var s = Math.Max(0, seconds);
    return s >= Minute
      ? string.Create(CultureInfo.InvariantCulture, $"{s / Minute}m {s % Minute:D2}s")
      : string.Create(CultureInfo.InvariantCulture, $"{s}s");
  }

  /// <summary>Formats a <see cref="TimeSpan"/> countdown or elapsed duration as "Nm SSs" or "Ns", clamped at zero.</summary>
  internal static string Clock(TimeSpan duration)
    => Clock((long)Math.Max(0, duration.TotalSeconds));
}
