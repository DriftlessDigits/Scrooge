using System.Globalization;
using System.Text;

namespace Scrooge;

/// <summary>
/// THE STANCE THE HAND WAS HOLDING when a price was written, as one banked
/// string (V45, decision_receipts.undercut_posture).
///
/// <para>Feeds post-hoc undercut analysis: receipts carrying the same <c>decided_price</c>
/// and <c>queue_position</c> may have run under different undercut settings, so the
/// posture travels alongside each decision.</para>
///
/// <para><b>Capture only.</b> Write-only corpus column; nothing in the plugin reads it back.</para>
///
/// <para><b>The grammar is the contract.</b> Semicolon-separated
/// <c>key=value</c> pairs, fixed key order, invariant-culture numbers,
/// booleans as 0/1: a parser written a year from now reads a shape, not a
/// sentence. Keys are frozen for the same reason
/// <see cref="DeferPlan.DeadHeatKey"/> is - a renamed key silently splits a
/// tally. New knobs APPEND new keys; nothing is ever renamed or reordered, and a
/// reader that meets a key it does not know ignores it rather than guessing.</para>
///
/// <para>Dalamud-free by construction (values in, string out - it never reads
/// Configuration itself), so the grammar is pinned in the test project. That is
/// the whole reason it is not a private helper inside the pipeline.</para>
/// </summary>
internal static class UndercutPosture
{
  /// <summary>The frozen key order. Never rename, never reorder; append only.</summary>
  internal const string ModeKey = "mode";
  internal const string AmountKey = "amt";
  internal const string SelfKey = "self";
  /// <summary>
  /// Retired key (<c>maxcut</c>) no longer emitted on new posture strings; kept
  /// documented because historical append-only rows retain it.
  /// </summary>
  internal const string MaxCutKey = "maxcut";
  internal const string IncreaseCapKey = "inccap";
  internal const string IncreasePctKey = "incpct";
  internal const string CeilingKey = "ceil";

  /// <summary>
  /// The posture as banked, covering every undercut knob along with the write style and step.
  ///
  /// <para><paramref name="increaseCapEnabled"/> and
  /// <paramref name="maxIncreasePct"/> are BOTH written, because they are two
  /// different facts: a disarmed cap set to 50 and an armed one set to 50 lead
  /// to opposite prices, and folding the flag into the number ("off" as a
  /// value) would throw away the knob the player actually has set.</para>
  ///
  /// <para>Percentages ride as configured - percent, not ratios - so a banked
  /// row and the config window agree on what the number means. Trailing zeroes
  /// are trimmed so 100.0f and 100f bank identically; a posture that changes
  /// spelling without changing stance would read as a stance that moved.</para>
  /// </summary>
  internal static string Compose(UndercutMode mode, int amount, bool undercutSelf,
    bool increaseCapEnabled, float maxIncreasePct, float ceilingMult)
  {
    var sb = new StringBuilder();
    Pair(sb, ModeKey, LegacyUndercutMode.Fold(mode).ToString());
    Pair(sb, AmountKey, amount.ToString(CultureInfo.InvariantCulture));
    Pair(sb, SelfKey, undercutSelf ? "1" : "0");
    Pair(sb, IncreaseCapKey, increaseCapEnabled ? "1" : "0");
    Pair(sb, IncreasePctKey, Number(maxIncreasePct));
    Pair(sb, CeilingKey, Number(ceilingMult));
    return sb.ToString();
  }

  private static void Pair(StringBuilder sb, string key, string value)
  {
    if (sb.Length > 0) sb.Append(';');
    sb.Append(key).Append('=').Append(value);
  }

  /// <summary>
  /// A knob's value, written the one way. Two decimals is the resolution the
  /// config window offers (it rounds to one); invariant culture because a
  /// comma-decimal machine must not bank a row a period-decimal parser reads as
  /// two fields.
  /// </summary>
  private static string Number(float value)
    => value.ToString("0.##", CultureInfo.InvariantCulture);
}
