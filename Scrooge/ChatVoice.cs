using System;

namespace Scrooge;

/// <summary>Which chat knob a line answers to. The knob is a display preference, read when the line is printed.</summary>
internal enum ChatGate
{
  /// <summary><c>ShowPriceAdjustmentsMessages</c>: the price moves, the holds, the own-sale fallback.</summary>
  PriceAdjustments,
  /// <summary><c>ShowErrorsInChat</c>: the refusals.</summary>
  Errors,
}

/// <summary>
/// Composed chat line ready for printing; <c>Communicator.Print</c> adds only the item link.
///
/// <para>When the raw item name resolves to an item, the line prints as <see cref="Before"/>
/// + item link + <see cref="After"/>; otherwise it prints <see cref="Unlinked"/> verbatim.</para>
/// </summary>
/// <param name="ItemName">The raw item name off the panel, which the printer resolves to the link.</param>
/// <param name="Gate">The chat knob that lets the line print.</param>
/// <param name="IsError">True prints on the error channel.</param>
/// <param name="Before">The text before the link, or null when the link opens the line.</param>
/// <param name="After">The text after the link.</param>
/// <param name="Unlinked">The whole line when the name does not resolve to an item.</param>
internal readonly record struct ChatLine(
  string ItemName, ChatGate Gate, bool IsError, string? Before, string After, string Unlinked);

/// <summary>
/// Pure chat message composer for pricing pass output, decoupled from Dalamud printing
/// (<c>Communicator.Print</c> applies only the chat gate and item link). Linked into
/// <c>Scrooge.Tests</c>.
/// </summary>
internal static class ChatVoice
{
  /// <summary>
  /// The price move, or null when there is no move to speak of: no price it changed
  /// FROM (a fresh hawk post has none), or the ask did not move.
  /// </summary>
  /// <param name="itemName">Raw item name from the game addon.</param>
  /// <param name="oldPrice">The item's previous listing price.</param>
  /// <param name="newPrice">The new price that was set.</param>
  /// <param name="cutPercentage">Percentage change from old to new (negative = price cut).</param>
  internal static ChatLine? PriceUpdate(string itemName, int? oldPrice, int? newPrice, float cutPercentage)
  {
    if (oldPrice == null || newPrice == null || oldPrice.Value == newPrice.Value)
      return null;

    // THE ARTICLE RIDES THE NOUN. "a increase of 12%" was a hardcoded "a" in front of a
    // word chosen at runtime; carrying the article with the word it belongs to is the
    // fix that cannot come apart again, whatever nouns get added later.
    var dec = oldPrice.Value > newPrice.Value ? "a cut" : "an increase";
    var move = MathF.Abs(MathF.Round(cutPercentage, 2));

    return new ChatLine(itemName, ChatGate.PriceAdjustments, IsError: false, Before: null,
      After: $": Pinching from {oldPrice.Value:N0} to {newPrice.Value:N0} gil, {dec} of {move}%",
      Unlinked: $"{itemName}: Pinching from {oldPrice.Value:N0} to {newPrice.Value:N0}, {dec} of {move}%");
  }

  /// <summary>
  /// The one floor verdict. Names the market price and binding floor in plain English
  /// matching <see cref="RunLogVoice.Reasons.BelowFloor"/>, so Settings Chat Preview,
  /// Run Log, and live chat always speak the same sentence.
  /// </summary>
  internal static ChatLine BelowFloor(string itemName, EffectiveFloor floor, long honestAsk)
    => ItemError(itemName, RunLogVoice.Reasons.BelowFloor(floor, honestAsk));

  /// <summary>
  /// Formats the no-price refusal line with the row's own reason embedded mid-line.
  /// Places the item link inside the sentence and uses the cleaned name in the unlinked form.
  /// </summary>
  /// <param name="itemName">Raw item name from the game addon.</param>
  /// <param name="cleanName">The same name with the SeString control characters stripped.</param>
  /// <param name="reason">
  /// The row's own reason. Defaults to the sentence the only caller's run-log row
  /// already speaks - the board came back with nothing - so chat and the transcript
  /// cannot carry two wordings of one refusal. Empty prints the bare verdict.
  /// </param>
  internal static ChatLine NoPriceToSet(string itemName, string cleanName, string? reason = null)
  {
    var why = reason ?? RunLogVoice.Reasons.NoBoardData;
    var clause = string.IsNullOrWhiteSpace(why) ? "." : $" - {Closed(why)}";
    const string tail = " Set it manually if you want it up.";

    return new ChatLine(itemName, ChatGate.Errors, IsError: true,
      Before: "No price to set for ",
      After: $"{clause}{tail}",
      Unlinked: $"No price to set for {cleanName}{clause}{tail}");
  }

  /// <summary>The player's own sale history prices a market-silent item.</summary>
  internal static ChatLine OwnSalesFallback(string itemName, int price, int daysAgo)
  {
    var ageLabel = OnMarket.DayAge(daysAgo);
    var said = $"Market is silent - using your own sale history ({price:N0} gil, sold {ageLabel})";
    return new ChatLine(itemName, ChatGate.PriceAdjustments, IsError: false, Before: null,
      After: $": {said}", Unlinked: $"{itemName}: {said}");
  }

  /// <summary>
  /// Formats the lane-held line using the row's own <paramref name="reason"/> so chat reflects
  /// the specific cause (thin sales vs missing board data). Detailed evidence stays on the
  /// run-log hover rather than repeating in chat.
  /// </summary>
  /// <param name="itemName">Raw item name from the game addon.</param>
  /// <param name="reason">The row's own held reason, from <see cref="PricingVoice.HeldReason"/>.</param>
  internal static ChatLine LaneHeld(string itemName, string reason)
    => new(itemName, ChatGate.PriceAdjustments, IsError: false, Before: null,
      After: $": Held - {reason}", Unlinked: $"{itemName}: Held - {reason}");

  /// <summary>An item error: the link, then the message; the raw name, then the message, unlinked.</summary>
  private static ChatLine ItemError(string itemName, string chatMessage)
    => new(itemName, ChatGate.Errors, IsError: true, Before: null,
      After: $": {chatMessage}", Unlinked: $"{itemName}: {chatMessage}");

  /// <summary>One trailing period, never two. The reason sentences arrive from several
  /// composers and most of them already end in one.</summary>
  private static string Closed(string text)
  {
    var trimmed = text.Trim();
    return trimmed.Length == 0 || trimmed[^1] is '.' or '!' or '?' ? trimmed : trimmed + ".";
  }
}
