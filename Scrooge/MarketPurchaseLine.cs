using System.Text.RegularExpressions;

namespace Scrooge;

/// <summary>
/// Parses item count from a market-board purchase chat message (e.g.
/// <c>"You purchase 2 pinches of fine sand."</c>), rejecting NPC lines containing
/// <c>"for N gil"</c> which are handled by <see cref="NpcPurchaseLine"/>.
///
/// <para>Reads quantity from the line prefix rather than the item name because item
/// names can include plural phrases. Singular phrasing without a leading digit
/// defaults to quantity 1.</para>
/// </summary>
internal readonly record struct MarketPurchaseLine(int Quantity)
{
  private static readonly Regex Purchase =
    new(@"^You purchase (?:(\d+)\s+)?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  private static readonly Regex Priced =
    new(@"for\s+[\d,]+\s+gil", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  internal static bool TryParse(string text, out MarketPurchaseLine line)
  {
    line = default;
    var m = Purchase.Match(text);
    if (!m.Success || Priced.IsMatch(text)) return false;

    line = new MarketPurchaseLine(m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 1);
    return true;
  }
}
