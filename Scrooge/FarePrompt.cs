using System.Text.RegularExpressions;

namespace Scrooge;

/// <summary>
/// THE FARE CONFIRMATION, READ OFF THE YES/NO PROMPT. NPC transport (ferries, chocobo
/// porters, airships) prints no system line the wallet can be matched to; the only
/// text the game shows is the SelectYesno asking for the fare. Currency Tracker's
/// recipe (WarpCosts): a SelectYesno whose text carries a gil amount, opened in a
/// territory whose Warp sheet rows carry a gil condition. This parses the amount;
/// <see cref="FareTracker"/> owns the territory gate and the wallet match.
/// Dalamud-free so the grammar is pinned by tests, not by the next ferry.
/// </summary>
internal static class FarePrompt
{
  private static readonly Regex Gil = new(@"(\d[\d,]*)\s*gil\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  /// <summary>True when the prompt names a positive gil amount; the FIRST amount in the text wins.</summary>
  internal static bool TryParse(string text, out int gil)
  {
    gil = 0;
    if (string.IsNullOrEmpty(text)) return false;
    var m = Gil.Match(text);
    if (!m.Success) return false;
    if (!int.TryParse(m.Groups[1].Value.Replace(",", ""), out gil)) return false;
    return gil > 0;
  }
}
