using Scrooge.Replaying;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The melt preview's checks at a replayed Run (Draw and Drive pass 2): the Run's recorded rows
/// are set on the rows the preview scanned from the recorded list, and the decision log says
/// whether they are the rows Scrooge had checked, naming each row the player changed by hand
/// (checkbox edits are not choices, so only the Run's final set is recorded).
/// </summary>
public sealed class MeltChecksTests
{
  private static DesynthItem Row(uint container, int slot, uint itemId, string name, bool selected = false, bool hq = false, bool hidden = false)
    => new() { Container = container, SlotIndex = slot, ItemId = itemId, Name = name, IsHq = hq, Quantity = 1, Selected = selected, Hidden = hidden };

  /// <summary>The rows' checks as they stand: Scrooge's pre-selection, when nothing has changed them since the scan.</summary>
  private static bool[] Checks(List<DesynthItem> rows) => [.. rows.Select(r => r.Selected)];

  [Fact]
  public void ARunOfTheRowsScroogeChecked_SaysSo_AndLeavesTheChecks()
  {
    var shown = new List<DesynthItem>
    {
      Row(0, 1, 100, "Bronze Dagger", selected: true),
      Row(0, 2, 101, "Iron Helm"),
      Row(1, 5, 48112, "Hingan Wall Cabinet", selected: true, hidden: true),
    };
    var pressed = new List<DesynthItem> { Row(0, 1, 100, "Bronze Dagger", true), Row(1, 5, 48112, "Hingan Wall Cabinet", true, hidden: true) };

    var lines = MeltChecks.SetToRun(shown, Checks(shown), pressed);

    Assert.Equal(["melt preview: 3 rows listed; the Run's 2 are the 2 Scrooge checked"], lines);
    Assert.Equal([true, false, true], shown.Select(r => r.Selected));
  }

  [Fact]
  public void ARunUnlikeScroogesChecks_SetsTheRunsRows_AndNamesEachHandChange()
  {
    var shown = new List<DesynthItem>
    {
      Row(0, 1, 100, "Bronze Dagger", selected: true),
      Row(0, 2, 101, "Iron Helm"),
      Row(0, 3, 102, "Iron Helm", hq: true),
      Row(1, 5, 48112, "Hingan Wall Cabinet", selected: true, hidden: true),
    };
    var pressed = new List<DesynthItem> { Row(0, 1, 100, "Bronze Dagger", true), Row(0, 3, 102, "Iron Helm", true, hq: true) };

    var lines = MeltChecks.SetToRun(shown, Checks(shown), pressed);

    Assert.Equal(
      [
        "melt preview: 4 rows listed; the Run's 2 against the 2 Scrooge checked",
        "  checked by hand: Iron Helm HQ",
        "  unchecked by hand: Hingan Wall Cabinet",
      ],
      lines);
    Assert.Equal([true, false, true, false], shown.Select(r => r.Selected));
  }

  [Fact]
  public void ARunRowThePreviewNeverListed_IsNamed()
  {
    var shown = new List<DesynthItem> { Row(0, 1, 100, "Bronze Dagger", selected: true) };
    var pressed = new List<DesynthItem> { Row(0, 1, 100, "Bronze Dagger", true), Row(2, 9, 103, "Slovenly Chair", true, hidden: true) };

    var lines = MeltChecks.SetToRun(shown, Checks(shown), pressed);

    Assert.Equal(
      [
        "melt preview: 1 row listed; the Run's 2 against the 1 Scrooge checked",
        "  not in the preview's list: Slovenly Chair",
      ],
      lines);
    Assert.Equal([true], shown.Select(r => r.Selected));
  }

  [Fact]
  public void ARunWithNoScannedList_SaysThePreviewDrawsNone()
  {
    var pressed = new List<DesynthItem> { Row(0, 1, 100, "Bronze Dagger", true) };

    var lines = MeltChecks.SetToRun([], [], pressed);

    Assert.Equal(["melt preview: no recorded list was scanned before the Run, so it draws none of the Run's 1 row"], lines);
  }

  [Fact]
  public void ARowIsTheSameSlotAndItem_NotTheSameName()
  {
    // Two copies of one item in two slots: the Run took the second; the first stays unchecked.
    var shown = new List<DesynthItem> { Row(0, 1, 100, "Bronze Dagger", selected: true), Row(0, 7, 100, "Bronze Dagger", selected: true) };
    var pressed = new List<DesynthItem> { Row(0, 7, 100, "Bronze Dagger", true) };

    var lines = MeltChecks.SetToRun(shown, Checks(shown), pressed);

    Assert.Equal(
      [
        "melt preview: 2 rows listed; the Run's 1 against the 2 Scrooge checked",
        "  unchecked by hand: Bronze Dagger",
      ],
      lines);
    Assert.Equal([false, true], shown.Select(r => r.Selected));
  }

  [Fact]
  public void AHandPress_IsHeldAgainstTheScansPreSelection_NotTheChecksItWasPressedWith()
  {
    // Stepped by hand the player changes the checks and presses Run: the rows already hold the
    // Run's checks, and the hand changes are named against what the scan pre-selected.
    var shown = new List<DesynthItem>
    {
      Row(0, 1, 100, "Bronze Dagger", selected: true),
      Row(0, 2, 101, "Iron Helm", selected: true),
    };
    var pressed = new List<DesynthItem> { Row(0, 1, 100, "Bronze Dagger", true), Row(0, 2, 101, "Iron Helm", true) };

    var lines = MeltChecks.SetToRun(shown, [true, false], pressed);

    Assert.Equal(
      [
        "melt preview: 2 rows listed; the Run's 2 against the 1 Scrooge checked",
        "  checked by hand: Iron Helm",
      ],
      lines);
    Assert.Equal([true, true], shown.Select(r => r.Selected));
  }

  [Fact]
  public void APreSelectionThatIsNotOneCheckPerRow_IsRefused()
  {
    var shown = new List<DesynthItem> { Row(0, 1, 100, "Bronze Dagger", selected: true) };

    var ex = Assert.Throws<ArgumentException>(() => MeltChecks.SetToRun(shown, [true, false], []));

    Assert.StartsWith("2 pre-selection checks for 1 rows", ex.Message);
  }
}
