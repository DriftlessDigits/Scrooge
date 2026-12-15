using Xunit;

namespace Scrooge.Tests;

public class MarketPurchaseLineTests
{
  [Theory]
  [InlineData("You purchase 2 pinches of fine sand.", 2)]     // the 19:12 receipt
  [InlineData("You purchase 99 dark matter clusters.", 99)]
  [InlineData("You purchase a pinch of fine sand.", 1)]        // singular grammar: labeled guess
  [InlineData("You purchase Battlecraft Demimateria III.", 1)]
  public void Board_lines_read_the_leading_count(string text, int qty)
  {
    Assert.True(MarketPurchaseLine.TryParse(text, out var line));
    Assert.Equal(new MarketPurchaseLine(qty), line);
  }

  [Theory]
  [InlineData("You purchase a potion for 60 gil.")]            // NPC vendor: priced, routed elsewhere
  [InlineData("You purchase 3 potions for 1,200 gil.")]
  [InlineData("You sell 2 sterling silver ingots for 24 gil.")]
  [InlineData("The copper ring you put up for sale in the Ul'dah markets has sold for 40 gil (after fees).")]
  [InlineData("")]
  public void Other_lines_are_not_board_purchases(string text)
  {
    Assert.False(MarketPurchaseLine.TryParse(text, out _));
  }
}
