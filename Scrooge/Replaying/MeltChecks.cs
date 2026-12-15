#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Replaying;

/// <summary>
/// THE MELT PREVIEW'S CHECKS AT A REPLAYED RUN (Debug-only, Dalamud-free,
/// test-linked). The preview's checkboxes are the contract: its Run melts exactly the checked
/// rows (<c>DesynthPreviewWindow.StartRun</c>), so the Run's rows ARE the checks as the player
/// pressed it. The edits that got them there are not choices and were never recorded, so a replay
/// sets the Run's rows on the rows it scanned from the recorded list and says, against Scrooge's
/// own pre-selection, which rows were changed by hand.
/// </summary>
internal static class MeltChecks
{
  /// <summary>
  /// Sets each of <paramref name="shown"/> checked exactly when <paramref name="pressed"/> (the
  /// Run's rows) holds it, a row being its slot and its item (never its name: two copies of one
  /// item are two rows), and answers the decision log's lines: the tally against
  /// <paramref name="scroogeChecked"/> (the pre-selection the scan made, one per shown row), then
  /// each row checked by hand, unchecked by hand, and pressed but never listed.
  /// </summary>
  /// <exception cref="ArgumentException">The pre-selection is not one check per shown row.</exception>
  internal static IReadOnlyList<string> SetToRun(IReadOnlyList<DesynthItem> shown, IReadOnlyList<bool> scroogeChecked, IReadOnlyList<DesynthItem> pressed)
  {
    if (scroogeChecked.Count != shown.Count)
      throw new ArgumentException($"{scroogeChecked.Count} pre-selection checks for {shown.Count} rows", nameof(scroogeChecked));
    if (shown.Count == 0)
      return [$"melt preview: no recorded list was scanned before the Run, so it draws none of the Run's {Rows(pressed.Count)}"];

    var pressedKeys = pressed.Select(Key).ToHashSet();
    var shownKeys = shown.Select(Key).ToHashSet();
    var checkedByHand = new List<string>();
    var uncheckedByHand = new List<string>();
    for (var i = 0; i < shown.Count; i++)
    {
      var row = shown[i];
      var now = pressedKeys.Contains(Key(row));
      if (now && !scroogeChecked[i]) checkedByHand.Add(Name(row));
      if (!now && scroogeChecked[i]) uncheckedByHand.Add(Name(row));
      row.Selected = now;
    }
    var neverListed = pressed.Where(r => !shownKeys.Contains(Key(r))).Select(Name).ToList();

    var same = checkedByHand.Count == 0 && uncheckedByHand.Count == 0 && neverListed.Count == 0;
    var lines = new List<string>
    {
      $"melt preview: {Rows(shown.Count)} listed; the Run's {pressed.Count} {(same ? "are the" : "against the")} {scroogeChecked.Count(c => c)} Scrooge checked",
    };
    if (checkedByHand.Count > 0) lines.Add($"  checked by hand: {string.Join(", ", checkedByHand)}");
    if (uncheckedByHand.Count > 0) lines.Add($"  unchecked by hand: {string.Join(", ", uncheckedByHand)}");
    if (neverListed.Count > 0) lines.Add($"  not in the preview's list: {string.Join(", ", neverListed)}");
    return lines;
  }

  private static (uint Container, int Slot, uint ItemId, bool IsHq) Key(DesynthItem r) => (r.Container, r.SlotIndex, r.ItemId, r.IsHq);

  private static string Name(DesynthItem r) => r.IsHq ? $"{r.Name} HQ" : r.Name;

  private static string Rows(int count) => count == 1 ? "1 row" : $"{count} rows";
}
#endif
