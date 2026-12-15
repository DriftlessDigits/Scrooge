using Xunit;

namespace Scrooge.Tests;

/// <summary>The teleport fee line, "You spent X gil." - the grammar is pinned here, not by the next aetheryte.</summary>
public class TeleportLineTests
{
  [Theory]
  [InlineData("You spent 752 gil.", 752)]
  [InlineData("You spent 1,016 gil.", 1016)]
  [InlineData("you spent 12,345 GIL.", 12345)]
  [InlineData("You spent  508  gil.", 508)]
  public void The_fee_line_reads_its_amount(string text, int expected)
  {
    Assert.Equal(expected, TeleportLine.TryParse(text));
  }

  [Theory]
  [InlineData("")]
  [InlineData("You sell a copper ring for 4 gil.")]
  [InlineData("The fee: You spent 752 gil.")]
  [InlineData("You spent 3 Allagan tomestones of poetics.")]
  public void Anything_else_is_not_a_teleport(string text)
  {
    Assert.Null(TeleportLine.TryParse(text));
  }
}
