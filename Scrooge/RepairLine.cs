using System.Text.RegularExpressions;

namespace Scrooge;

/// <summary>
/// Parses mender repair chat lines for item count. A Repair All prints
/// "N item(s) repaired." once per touched container (used by <c>RepairAdapter</c> as
/// the quantity witness on the wallet deduction row, while gil comes from the wallet
/// change). A single-item repair prints "The [item] is repaired." with no count and
/// counts as 1. Matched across all chat kinds, matching the teleport listener.
/// </summary>
internal static class RepairLine
{
  private static readonly Regex Repaired =
    new(@"^(\d+) items? repaired\.?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  /// <summary>The single-item form: "The [item] is repaired." (or "are", for a plural-named item); the item name may carry link glyphs.</summary>
  private static readonly Regex OneRepaired =
    new(@"^The .+ (?:is|are) repaired\.?$", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline);

  /// <summary>
  /// Reads the count off an "N item(s) repaired." line, or one off a "The [item] is
  /// repaired." line; false for any other line and for a zero count.
  /// </summary>
  internal static bool TryParse(string text, out int count)
  {
    count = 0;
    var trimmed = text.Trim();
    if (OneRepaired.IsMatch(trimmed))
    {
      count = 1;
      return true;
    }
    var m = Repaired.Match(trimmed);
    if (!m.Success) return false;
    count = int.Parse(m.Groups[1].Value);
    return count > 0;
  }
}
