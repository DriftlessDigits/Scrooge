using System.Text.RegularExpressions;

namespace Scrooge;

/// <summary>
/// Parsed retainer-sale chat line:
/// "The [N ][item] you put up for sale in the [city] markets ha(s|ve) sold for
/// X gil (after fees)." The gil is net of that city's market tax, and the city name
/// is the only witness to which market tax rate applied. A line without the city
/// phrase parses with an empty <c>City</c> rather than guessing.
/// </summary>
internal readonly record struct RetainerSaleLine(int TotalGil, int Quantity, string City)
{
  private static readonly Regex Gil =
    new(@"sold for ([\d,]+) gil \(after fees\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  private static readonly Regex Qty =
    new(@"^The\s+(\d+)\s+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  private static readonly Regex Market =
    new(@"in the (.+?) markets? ha(?:s|ve) sold", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  /// <summary>True when the text IS a retainer-sale line (whatever else it parsed).</summary>
  internal static bool TryParse(string text, out RetainerSaleLine line)
  {
    line = default;
    var gil = Gil.Match(text);
    if (!gil.Success) return false;

    var total = int.Parse(gil.Groups[1].Value.Replace(",", ""));
    var qty = Qty.Match(text);
    var quantity = qty.Success ? int.Parse(qty.Groups[1].Value) : 1;
    var market = Market.Match(text);
    var city = market.Success ? market.Groups[1].Value.Trim() : "";

    line = new RetainerSaleLine(total, quantity, city);
    return true;
  }
}
