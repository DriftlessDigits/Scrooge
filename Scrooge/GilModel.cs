using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// A retainer sale captured from the RetainerHistory hook.
/// Contains the actual sale data, and the time it was captured.
/// </summary>
public record SaleRecord
{
  public uint ItemId { get; init; }
  public string ItemName { get; init; } = string.Empty;
  public string Category { get; init; } = string.Empty;     // ItemUICategory name
  public int UnitPrice { get; init; }                       // Price per unit, in gil.
  public int Quantity { get; init; }
  public long Amount { get; init; }
  public long TotalGil => Amount > 0 ? Amount : (long)UnitPrice * Quantity;
  public bool IsHQ { get; init; }
  public string RetainerName { get; init; } = string.Empty;
  public string BuyerName { get; init; } = string.Empty;
  public long SaleTimestamp { get; init; }                     // Unix seconds from game server
  public DateTime SaleTime => DateTimeOffset.FromUnixTimeSeconds(SaleTimestamp).LocalDateTime;

  /// <summary>
  /// True when this sale was captured from a chat notification but not yet
  /// reconciled with RetainerHistoryHook data. Retainer and buyer names and the
  /// timestamp are provisional until the user opens Sale History at a summoning bell.
  /// </summary>
  public bool IsPending { get; init; }
}

/// <summary>
/// A unified gil movement record from the transactions table.
/// Covers all sources: retainer sales, vendor sales, NPC buy/sell, teleport,
/// quest/duty/FATE rewards, MB purchases, etc.
/// </summary>
public record TransactionRecord
{
  public long Timestamp { get; init; }
  public string Direction { get; init; } = string.Empty;
  public string Source { get; init; } = string.Empty;
  public long Amount { get; init; }
  public string ItemName { get; init; } = string.Empty;
  public string Category { get; init; } = string.Empty;     // ItemUICategory name
  public int Quantity { get; init; }
  public int UnitPrice { get; init; }
  public DateTime LocalTime => DateTimeOffset.FromUnixTimeSeconds(Timestamp).LocalDateTime;
}

/// <summary>
/// A listing snapshot captured during a pinch run.
/// Tracks time-on-market via FirstSeenTimestamp.
/// </summary>
public record ListingRecord
{
  public uint ItemId { get; init; }
  public string ItemName { get; init; } = string.Empty;
  public string Category { get; init; } = string.Empty;     // ItemUICategory name
  public int UnitPrice { get; init; }                       // Price per unit, in gil.
  public int Quantity { get; init; }
  public bool IsHQ { get; init; }
  public string RetainerName { get; init; } = string.Empty;
  public int SlotIndex { get; init; }                      // retainer inventory slot (0–19), stable across repricing
  public long FirstSeenTimestamp { get; init; }            // Unix seconds, first time we saw this listing
  public long LastUpdatedTimestamp { get; init; }          // Unix seconds, last time price was set
}

/// <summary>
/// Gil balance snapshot taken at the end of a pinch run.
/// </summary>
public record GilSnapshot
{
  public long Timestamp { get; init; }               // Unix seconds
  public long PlayerGil { get; init; }
  public Dictionary<string, long> RetainerGil { get; init; } = new();
  public long TotalGil => PlayerGil + RetainerGil.Values.Sum();
}

/// <summary>
/// Market snapshot captured at the end of a pinch run.
/// Tracks what's listed — separate from actual gil wealth.
/// </summary>
public record MarketSnapshot
{
  public long Timestamp { get; init; }               // Unix seconds
  public int ItemCount { get; init; }                // Total # of listings across all retainers
  public long TotalListingValue { get; init; }       // Sum of UnitPrice * Quantity for all listings
  public double AverageListingAgeDays { get; init; } // Average days on market across all listings
}

/// <summary>
/// A persistent triage flag (triage_flags table) - an item Scrooge held or
/// warned about, kept open across sessions until acted on or dismissed.
/// </summary>
public record StandingFlag
{
  public long Id { get; init; }
  public long CreatedAt { get; init; }               // Unix seconds
  public uint ItemId { get; init; }
  public bool IsHq { get; init; }
  public string RetainerName { get; init; } = string.Empty;
  public int SlotIndex { get; init; } = -1;
  /// <summary>Machine kind: upward_held | outlier_warn | cap_blocked | ...</summary>
  public string Reason { get; init; } = string.Empty;
  /// <summary>Human string shown in the triage row.</summary>
  public string Detail { get; init; } = string.Empty;
  public int OldPrice { get; init; }
  public int FlaggedPrice { get; init; }
  public string Status { get; init; } = "open";      // open | dismissed | actioned
  public string Scope { get; init; } = string.Empty; // board | inventory | ''
}

/// <summary>
/// An achieved gil goal, kept in config for the dashboard's goal history.
/// </summary>
[Serializable]
public sealed class GilGoalRecord
{
  /// <summary>Goal bucket: "player", "total", or "retainer".</summary>
  public string Kind { get; set; } = string.Empty;
  public long Target { get; set; }
  /// <summary>Human detail at crossing time, e.g. "7 of 9 retainers".</summary>
  public string Detail { get; set; } = string.Empty;
  public long AchievedAt { get; set; }               // Unix seconds
}

/// <summary>
/// A quote for the ConfigWindow header, selected from the SQLite quotes table.
/// </summary>
public record QuoteRecord
{
  public int Id { get; init; }
  public string Text { get; init; } = string.Empty;
  public string Author {  get; init; } = string.Empty;
}

/// <summary>
/// Per-retainer summary for the Retainers tab in the Gil Dashboard.
/// </summary>
public record RetainerSummary
{
  public string RetainerName { get; init; } = string.Empty;
  public long LastSaleTimestamp { get; init; }
  public int SaleCount { get; init; }
  public long TotalGil { get; init; }
  public double AvgListingAgeDays { get; init; }
}
