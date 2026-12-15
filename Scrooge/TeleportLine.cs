using System.Text.RegularExpressions;

namespace Scrooge;

/// <summary>
/// Parses the aetheryte teleport fee chat line ("You spent X gil."), matching
/// regardless of whether it arrives before or after the wallet move
/// (<see cref="Capture.Adapters.TeleportAdapter"/> handles either order).
/// </summary>
internal static class TeleportLine
{
  private static readonly Regex Spent =
    new(@"^You spent\s+([\d,]+)\s+gil", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  /// <summary>The amount the line names, or null when the text is not the fee line.</summary>
  internal static int? TryParse(string text)
  {
    var m = Spent.Match(text);
    return m.Success ? int.Parse(m.Groups[1].Value.Replace(",", "")) : null;
  }
}
