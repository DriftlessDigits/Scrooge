using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The retainer-sale chat line, read against three REAL lines from the 2026-09-05
/// log (three cities, one stack quantity absent on all three) plus the shapes the
/// game can produce that the log did not happen to show that day.
/// </summary>
public class RetainerSaleLineTests
{
  [Theory]
  [InlineData("The bottle of tungsten ink you put up for sale in the Ishgard markets has sold for 1,237 gil (after fees).", 1237, 1, "Ishgard")]
  [InlineData("The swinging-door counter you put up for sale in the Ul'dah markets has sold for 4,411 gil (after fees).", 4411, 1, "Ul'dah")]
  [InlineData("The Sharlayan reflecting pool you put up for sale in the Limsa Lominsa markets has sold for 941 gil (after fees).", 941, 1, "Limsa Lominsa")]
  public void Real_lines_parse_gil_quantity_and_city(string text, int gil, int qty, string city)
  {
    Assert.True(RetainerSaleLine.TryParse(text, out var line));
    Assert.Equal(new RetainerSaleLine(gil, qty, city), line);
  }

  [Fact]
  public void Stack_sale_reads_the_leading_count()
  {
    Assert.True(RetainerSaleLine.TryParse(
      "The 99 dark matter clusters you put up for sale in the Gridania markets have sold for 12,375 gil (after fees).", out var line));
    Assert.Equal(new RetainerSaleLine(12375, 99, "Gridania"), line);
  }

  [Fact]
  public void Missing_city_phrase_books_unknown_not_guessed()
  {
    Assert.True(RetainerSaleLine.TryParse("The thing you listed has sold for 500 gil (after fees).", out var line));
    Assert.Equal(new RetainerSaleLine(500, 1, ""), line);
  }

  [Theory]
  [InlineData("You obtain 1,237 gil.")]
  [InlineData("The bottle of tungsten ink sold for 1,237 gil.")]
  [InlineData("")]
  public void Other_lines_are_not_retainer_sales(string text)
  {
    Assert.False(RetainerSaleLine.TryParse(text, out _));
  }
}
