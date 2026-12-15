using System.Text.RegularExpressions;

namespace Scrooge;

/// <summary>
/// Parses the <c>"for X gil"</c> price clause from a <c>"You purchase"</c> NPC purchase
/// chat line (market-board purchases carry no gil clause and are parsed by
/// <see cref="MarketPurchaseLine"/>). Pure and test-linked.
/// </summary>
internal static class NpcPurchaseLine
{
  private static readonly Regex Priced =
    new(@"for\s+([\d,]+)\s+gil", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  /// <summary>The price the line names, or null when it names none.</summary>
  internal static int? TryParse(string text)
  {
    var m = Priced.Match(text);
    return m.Success ? int.Parse(m.Groups[1].Value.Replace(",", "")) : null;
  }
}
