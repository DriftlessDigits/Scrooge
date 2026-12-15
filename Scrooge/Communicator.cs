using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons.DalamudServices;
using Scrooge.Windows;

namespace Scrooge;

/// <summary>
/// Handles all in-game chat messages for the plugin.
/// Each Print method creates an SeString with a clickable item link when possible,
/// falling back to plain text if the item name can't be resolved.
/// </summary>
public static class Communicator
{
  /// <summary>
  /// Prints one pre-composed chat line (<see cref="ChatVoice"/>), checking the configured
  /// chat gate and resolving the raw item name into a clickable item link when possible.
  /// </summary>
  internal static void Print(in ChatLine line)
  {
    var open = line.Gate switch
    {
      ChatGate.PriceAdjustments => Plugin.Configuration.ShowPriceAdjustmentsMessages,
      ChatGate.Errors => Plugin.Configuration.ShowErrorsInChat,
      _ => throw new ArgumentOutOfRangeException(nameof(line), line.Gate, "A chat line with no knob."),
    };
    if (!open)
      return;

    var itemPayload = RawItemNameToItemPayload(line.ItemName);
    if (itemPayload != null)
    {
      var builder = new SeStringBuilder();
      if (line.Before is { } before)
        builder.AddText(before);
      var seString = builder
        .AddItemLink(itemPayload.ItemId, itemPayload.IsHQ)
        .AddText(line.After)
        .Build();

      if (line.IsError) Svc.Chat.PrintError(seString);
      else Svc.Chat.Print(seString);
    }
    else if (line.IsError) Svc.Chat.PrintError(line.Unlinked);
    else Svc.Chat.Print(line.Unlinked);
  }

  /// <summary>
  /// Strips SeString control characters from a raw item name, returning clean display text
  /// and setting <paramref name="isHq"/> when the HQ icon suffix (U+E03C) is present.
  /// </summary>
  internal static string CleanItemName(string itemName, out bool isHq)
  {
    isHq = false;

    var seString = SeString.Parse(Encoding.UTF8.GetBytes(itemName));

    var textPayloads = seString.Payloads
        .OfType<TextPayload>()
        .ToList();

    if (textPayloads.Count == 0)
      return itemName;

    string cleanedName;

    if (textPayloads.Count == 1)
    {
      cleanedName = textPayloads[0].Text?.Trim() ?? itemName;
    }
    else
    {
      // Skip the first payload (it's always just "%" with ETX)
      // Concatenate payloads starting from index 1
      var nameParts = new StringBuilder();

      for (int i = 1; i < textPayloads.Count; i++)
      {
        var text = textPayloads[i].Text;

        // First payload after the initial marker has a prefix: ANY_CHAR + ETX (U+0003)
        if (i == 1 && text?.Length >= 2 && text[1] == '\u0003')
          text = text[2..];

        nameParts.Append(text);
      }

      cleanedName = nameParts.ToString();

      // Check and clean HQ symbol at the very end
      if (cleanedName.Length >= 1 && cleanedName[^1] == '\uE03C')
      {
        isHq = true;
        cleanedName = cleanedName[..^1].TrimEnd();
      }
      else
        cleanedName = cleanedName.TrimEnd();
    }

    return cleanedName;
  }

  /// <summary>
  /// Resolves a raw addon item name (which may contain SeString control characters and an HQ
  /// icon suffix) into an <see cref="ItemPayload"/> for clickable chat links, or null if
  /// not found in game data.
  /// </summary>
  internal static ItemPayload? RawItemNameToItemPayload(string itemName)
  {
    var cleanedName = CleanItemName(itemName, out var isHq);
    return ItemCatalog.TryResolveItemId(cleanedName, out var itemId)
      ? new ItemPayload(itemId, isHq)
      : null;
  }

  /// <summary>Prints a chat message when an item is vendor-sold through the retainer.</summary>
  public static void PrintVendorSold(string itemName, int vendorPrice, int quantity)
  {
    var total = vendorPrice * quantity;
    var itemPayload = RawItemNameToItemPayload(itemName);
    if (itemPayload != null)
    {
      var seString = new SeStringBuilder()
          .AddItemLink(itemPayload.ItemId, itemPayload.IsHQ)
          .AddText($": Vendor-sold for {total:N0} gil")
          .Build();
      Svc.Chat.Print(seString);
    }
    else
      Svc.Chat.Print($"{itemName}: Vendor-sold for {total:N0} gil");
  }

  /// <summary>Prints the retainer name header when starting to pinch a retainer's items.</summary>
  /// <param name="name">The retainer's display name.</param>
  public static void PrintRetainerName(string name)
  {
    if (!Plugin.Configuration.ShowRetainerNames)
      return;

    var seString = new SeStringBuilder()
        .AddText("Now Pinching items of retainer: ")
        .AddUiForeground(name, 561)
        .Build();
    Svc.Chat.Print(seString);
  }

  /// <summary>Error: user tried to auto-pinch but all retainers are disabled in config.</summary>
  public static void PrintAllRetainersDisabled()
  {
    var seString = new SeStringBuilder()
        .AddText("All retainers are disabled. Open configuration with ")
        .Add(Plugin.ConfigLinkPayload)
        .AddUiForeground("/scrooge", 31) // Bright yellow color for better visibility
        .Build();

    Svc.Chat.PrintError(seString);
  }

  /// <summary>Chat summary after a triage run completes.</summary>
  public static void PrintStandingSummary(int vendorCount, long totalGil, int pulledCount = 0)
  {
    var parts = new List<string>();
    if (vendorCount > 0)
      parts.Add($"vendored {vendorCount} {(vendorCount == 1 ? "item" : "items")} for {totalGil:N0} gil");
    if (pulledCount > 0)
      parts.Add($"pulled {pulledCount} {(pulledCount == 1 ? "item" : "items")}");

    if (parts.Count == 0)
    {
      Svc.Chat.Print("[Scrooge] Standing listings complete — no items processed.");
      return;
    }

    Svc.Chat.Print($"[Scrooge] Standing listings complete — {string.Join(", ", parts)}.");
  }

  /// <summary>
  /// Celebrates a gil goal crossing - headline in gold, a line of counting-house
  /// flavor, and a clickable link to the dashboard. Never fires mid-run
  /// (goal evaluation only runs at snapshot writes).
  /// </summary>
  public static void PrintGoalReached(string headline, string flavor)
  {
    var seString = new SeStringBuilder()
        .AddText("[Scrooge] ")
        .AddUiForeground($"{headline}!", 31)
        .AddText($" {flavor} ")
        .Add(Plugin.ConfigLinkPayload)
        .AddUiForeground("[Dashboard]", 561)
        .Build();

    Svc.Chat.Print(seString);
  }
}
