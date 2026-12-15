using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The NPC purchase line's price, "... for X gil" - the clause that tells an NPC buy from a
/// board buy, which names no price. The listener reads it only off a "You purchase" line.
/// </summary>
public class NpcPurchaseLineTests
{
  [Theory]
  [InlineData("You purchase a potion for 60 gil.", 60)]
  [InlineData("You purchase 3 bottles of mythril ink for 1,500 gil.", 1500)]
  [InlineData("You purchase an apartment deed for 500,000 GIL.", 500000)]
  [InlineData("You purchase a hi-potion FOR  240  gil.", 240)]
  public void The_priced_line_reads_its_amount(string text, int expected)
  {
    Assert.Equal(expected, NpcPurchaseLine.TryParse(text));
  }

  [Theory]
  [InlineData("")]
  [InlineData("You purchase 2 pinches of fine sand.")]
  [InlineData("You purchase a potion for free.")]
  public void A_line_with_no_price_is_not_an_npc_purchase(string text)
  {
    Assert.Null(NpcPurchaseLine.TryParse(text));
  }
}
