using Xunit;

namespace Scrooge.Tests;

public class VendorSaleLineTests
{
  [Theory]
  [InlineData("You sell a copper ring for 4 gil.", 4, 1)]
  [InlineData("You sell 2 sterling silver ingots for 24 gil.", 24, 2)]
  [InlineData("You sell 99 dark matter clusters for 1,485 gil.", 1485, 99)]
  [InlineData("You sell Battlecraft Demimateria III for 2,000 gil.", 2000, 1)]
  public void Sale_lines_read_gil_and_the_leading_count(string text, int gil, int qty)
  {
    Assert.True(VendorSaleLine.TryParse(text, out var line));
    Assert.Equal(new VendorSaleLine(gil, qty), line);
  }

  [Theory]
  [InlineData("You purchase a potion for 60 gil.")]
  [InlineData("You purchase 2 potions.")]
  [InlineData("The copper ring you put up for sale in the Ul'dah markets has sold for 40 gil (after fees).")]
  [InlineData("")]
  public void Other_lines_are_not_vendor_sales(string text)
  {
    Assert.False(VendorSaleLine.TryParse(text, out _));
  }
}
