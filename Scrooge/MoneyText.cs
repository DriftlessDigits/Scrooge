using System;
using System.Globalization;

namespace Scrooge;

/// <summary>One compact-display scale tier matching threshold, divisor, suffix, and format string.</summary>
internal readonly record struct ScaleTier(long Threshold, double Factor, string Suffix, string CompactFormat);

/// <summary>
/// Canonical gil and compact number formatting using invariant culture so output never
/// varies by host locale. Pure and Dalamud-free.
/// </summary>
internal static class MoneyText
{
  /// <summary>Compact scale tiers ordered largest-first with lowercase k for thousands.</summary>
  internal static readonly ScaleTier[] ScaleTiers =
  [
    new(1_000_000_000L, 1_000_000_000.0, "B", "0.00"),
    new(1_000_000L, 1_000_000.0, "M", "0.0"),
    new(1_000L, 1_000.0, "k", "0.#"),
  ];

  /// <summary>"1,234,567" - plain gil amount with invariant separators.</summary>
  internal static string Gil(long amount) => amount.ToString("N0", CultureInfo.InvariantCulture);

  /// <summary>"+1,234" / "-1,234" / "+0" (or "0" when <paramref name="signZero"/> is false).</summary>
  internal static string SignedGil(long delta, bool signZero = true)
    => delta > 0 ? $"+{Gil(delta)}"
      : delta < 0 ? Gil(delta)
      : signZero ? "+0" : "0";

  /// <summary>Picks the axis scale factor and suffix for a magnitude using <see cref="ScaleTiers"/>.</summary>
  internal static (double Factor, string Suffix) PickScale(long value)
  {
    double abs = value == long.MinValue ? double.MaxValue : Math.Abs((double)value);
    foreach (var tier in ScaleTiers)
      if (abs >= tier.Threshold)
        return (tier.Factor, tier.Suffix);
    return (1.0, "");
  }

  /// <summary>Formats an amount compactly ("275.4M", "12.6k", "950") for KPI cards and labels.</summary>
  internal static string Compact(long amount)
  {
    var negative = amount < 0;
    double abs = negative ? -(double)amount : amount;
    string? core = null;
    foreach (var tier in ScaleTiers)
    {
      if (abs >= tier.Threshold)
      {
        core = $"{(abs / tier.Factor).ToString(tier.CompactFormat, CultureInfo.InvariantCulture)}{tier.Suffix}";
        break;
      }
    }
    core ??= ((long)Math.Round(abs)).ToString(CultureInfo.InvariantCulture);
    return negative ? $"-{core}" : core;
  }

  /// <summary>Formats an amount compactly with an explicit sign ("+275.4M", "-42.5k", "+0").</summary>
  internal static string SignedCompact(long amount)
    => amount > 0 ? $"+{Compact(amount)}" : amount < 0 ? Compact(amount) : "+0";
}
