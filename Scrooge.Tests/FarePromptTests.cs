using Xunit;

namespace Scrooge.Tests;

/// <summary>The fare confirmation's gil amount, read off the yes/no prompt - the grammar is pinned here, not by the next ferry.</summary>
public class FarePromptTests
{
  [Theory]
  [InlineData("Travel to Vylbrand for 40 gil?", 40)]
  [InlineData("Pay 1,500 gil to board the airship to Kugane?", 1500)]
  [InlineData("The fare is 78 gil. Proceed?", 78)]
  [InlineData("Ride the chocobo porter to Camp Tranquil for 25 Gil?", 25)]
  public void Names_the_first_gil_amount(string prompt, int expected)
  {
    Assert.True(FarePrompt.TryParse(prompt, out var gil));
    Assert.Equal(expected, gil);
  }

  [Theory]
  [InlineData("")]
  [InlineData("Purchase this item?")]
  [InlineData("Discard the gilded mask?")]
  [InlineData("Pay 0 gil?")]
  [InlineData("Gil is the coin of Eorzea.")]
  public void Anything_else_is_not_a_fare(string prompt)
  {
    Assert.False(FarePrompt.TryParse(prompt, out _));
  }
}
