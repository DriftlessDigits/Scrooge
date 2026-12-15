using System.Collections.Generic;
using System.Text;
using Scrooge.Windows;

namespace Scrooge;

/// <summary>
/// Canonical plain-text builder for the Run Log. Used by Copy All in the Ledger and
/// by saved capsule exports (<c>run-log.txt</c>) via <c>RunLogWindow.CopyAllText</c>
/// so clipboard pastes and saved transcripts match identically.
///
/// <para>Writes the Round stage checklist (when active), followed by dividers, retainer
/// headers, each entry with its hover evidence indented below it, and any pending
/// ruling count at the tail. Lines end with <see cref="System.Environment.NewLine"/>.</para>
///
/// <para>Pure and Dalamud-free (linked into Scrooge.Tests).</para>
/// </summary>
internal static class RunLogText
{
  /// <summary>
  /// The run log's whole text.
  /// </summary>
  /// <param name="rail">The Round's rail rows, or null when no Round is underway (then no checklist is written).</param>
  /// <param name="halt">The Round's halt, written under the rail rows; ignored with no rail.</param>
  /// <param name="entries">Everything the window shows, oldest first.</param>
  /// <param name="rulingsOwed">
  /// The standing items the finished run in hand left for a ruling; 0 (no tail) when the run
  /// is not finished or left none.
  /// </param>
  internal static string Build(
    IReadOnlyList<RailRow>? rail, RoundHalt? halt, IEnumerable<ILogItem> entries, int rulingsOwed)
  {
    var sb = new StringBuilder();
    // Include the round stage rail at the top to match the Run Log window header.
    if (rail is not null)
    {
      sb.AppendLine(StageRail.HeaderText(StageRail.RemainingMs(rail)));
      foreach (var row in rail)
        sb.AppendLine(StageRail.RowText(row));
      if (halt is not null)
        sb.AppendLine(halt.Message);
      sb.AppendLine();
    }
    foreach (var item in entries)
    {
      switch (item)
      {
        case RunEntry runEntry:
          if (runEntry.EventType == RunEvent.Start || runEntry.EventType == RunEvent.End)
            sb.AppendLine($"--- {runEntry.Message} ---");
          else if (runEntry.EventType == RunEvent.Summary)
            sb.Append("  ").AppendLine(runEntry.Message);
          break;

        case RetainerHeader rh:
          sb.AppendLine($"[{rh.RetainerName}]");
          break;

        case LogEntry entry:
        {
          if (IsVoiceLine(entry.Outcome))
          {
            // The row as it reads on screen, and the evidence layer under it - a pasted
            // log is the one copy of the transcript that leaves the game, so the hover
            // must not be the half that stays behind.
            sb.Append("  ").AppendLine($"{entry.ItemName} — {entry.Message}");
            if (!string.IsNullOrWhiteSpace(entry.Hover))
              foreach (var evidenceLine in entry.Hover.Split('\n'))
                sb.Append("      ").AppendLine(evidenceLine);
            break;
          }
          // NoData and VendorSold are NOT here: both are voice lines (see IsVoiceLine), so
          // the branch above returns before this switch sees them and arms here are unreachable.
          var prefix = entry.Outcome switch
          {
            ItemOutcome.TurnedIn => "Turned in",
            ItemOutcome.Banned => "Banned",
            ItemOutcome.Desynthed => "Desynthed",
            ItemOutcome.Unlocked => "Unlocked",
            _ => "Entry"
          };
          // RunLogLines strips redundant act echoes ("Desynthed: X - desynthed").
          sb.Append("  ").AppendLine(RunLogLines.CopyLine(prefix, entry.ItemName, entry.Message));
          break;
        }
      }
    }

    // Standing-listing summary
    if (rulingsOwed > 0)
      sb.AppendLine().AppendLine($"{rulingsOwed} {(rulingsOwed == 1 ? "item needs" : "items need")} a ruling");

    return sb.ToString();
  }

  /// <summary>
  /// True when the entry's Message is a composed <see cref="VoiceLine"/> (verb prefix
  /// plus sentence without repeating the item name; the row provides the item name).
  ///
  /// <para>Legacy outcomes (melt, turn-in, coffer, pull) retain bare qualifier messages
  /// rendered as <c>Item - message</c>.</para>
  /// </summary>
  internal static bool IsVoiceLine(ItemOutcome outcome) => outcome switch
  {
    ItemOutcome.CrazySkipped or ItemOutcome.EmptyBoard or ItemOutcome.LaneHeld
      or ItemOutcome.PremiumFromNq or ItemOutcome.Skipped or ItemOutcome.Warned
      or ItemOutcome.RepriceCapped or ItemOutcome.Listed
      or ItemOutcome.Reconned or ItemOutcome.PostedFromRecon or ItemOutcome.NoData
      or ItemOutcome.VendorSold => true,
    _ => false,
  };
}
