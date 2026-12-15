using Xunit;

namespace Scrooge.Tests;

public class RepairLineTests
{
  [Theory]
  [InlineData("1 item repaired.", 1)]
  [InlineData("3 items repaired.", 3)]   // the 19:44 pair: one confirm, two lines, four items
  [InlineData("9 items repaired.", 9)]
  [InlineData("The Vana'dielian surcoat of maiming is repaired.", 1)]   // the 2026-11-01 single-item receipt
  [InlineData("The Vana'dielian surcoat of maiming is repaired.", 1)]   // an item link glyph inside the name
  [InlineData("The pair of crested boots are repaired.", 1)]
  public void Repaired_lines_read_the_count(string text, int count)
  {
    Assert.True(RepairLine.TryParse(text, out var n));
    Assert.Equal(count, n);
  }

  [Theory]
  [InlineData("You spent 752 gil.")]
  [InlineData("You purchase 2 pinches of fine sand.")]
  [InlineData("0 items repaired.")]
  [InlineData("Repair all displayed items for 212 gil?")]
  [InlineData("Repair the Vana'dielian surcoat of maiming for 89 gil?")]
  [InlineData("The Vana'dielian surcoat of maiming is damaged.")]
  [InlineData("")]
  public void Other_lines_are_not_repairs(string text)
  {
    Assert.False(RepairLine.TryParse(text, out _));
  }
}
