using System;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// State-driven 3-line cold-start guidance card shown on Rounds and the Gil
/// Dashboard until the player records their first retainer scan.
/// </summary>
internal static class ColdStartCard
{
  internal const string Line1 = "Start at a summoning bell.";
  internal const string Line2 = "Scrooge will read your retainers and bags, then show you every decision before anything lists, desynths, or sells.";
  internal const string Line3 = "Nothing changes on the market board until you confirm.";

  /// <summary>True only before any retainer scan has ever been recorded.</summary>
  internal static bool ShouldShow(bool hasRetainerScan) => !hasRetainerScan;

  /// <summary>
  /// Returns true when <c>market_snapshots</c> holds at least one row.
  /// Returns false when <paramref name="connection"/> is null or unreadable.
  /// </summary>
  internal static bool HasAnyRetainerScan(SqliteConnection? connection)
  {
    if (connection is null) return false;
    try
    {
      using var cmd = new SqliteCommand("SELECT EXISTS(SELECT 1 FROM market_snapshots);", connection);
      return Convert.ToInt64(cmd.ExecuteScalar()) != 0;
    }
    catch
    {
      return false;
    }
  }
}
