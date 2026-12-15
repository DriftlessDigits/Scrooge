using System.Text.RegularExpressions;

namespace Scrooge;

/// <summary>
/// Single source of truth for NPC vendor sale gil from the game's chat line
/// ("You sell [N ][item] for X gil."), covering automated and manual vendor sales
/// alike with the actual gil received by the wallet.
///
/// <para>Quantity parses from the leading count (defaulting to 1 for singular lines)
/// rather than the item name so plural item names do not distort stack counts.</para>
/// </summary>
internal readonly record struct VendorSaleLine(int TotalGil, int Quantity)
{
  private static readonly Regex Sale =
    new(@"^You sell (?:(\d+)\s+)?.+? for ([\d,]+) gil", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  internal static bool TryParse(string text, out VendorSaleLine line)
  {
    line = default;
    var m = Sale.Match(text);
    if (!m.Success) return false;

    var total = int.Parse(m.Groups[2].Value.Replace(",", ""));
    var quantity = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 1;
    line = new VendorSaleLine(total, quantity);
    return true;
  }
}
