using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using Scrooge.Board;

namespace Scrooge;

/// <summary>
/// V31 schema and helpers for <c>pull_intents</c>: pull-for-melt and pull-for-GC
/// rulings that persist across the retainer-to-bag crossing until the item is
/// consumed or explicitly overridden in Review.
///
/// <para>One row per <c>(item_id, is_hq)</c> so duplicate unstacked copies share
/// the standing destination and re-staging overwrites with the newest verb.</para>
/// </summary>
internal static class PullIntentSchema
{
  /// <summary>Creates the <c>pull_intents</c> table if missing (idempotent).</summary>
  internal static void ApplyV31(SqliteConnection connection)
  {
    using var cmd = new SqliteCommand(@"
      CREATE TABLE IF NOT EXISTS pull_intents (
        item_id     INTEGER NOT NULL,
        is_hq       INTEGER NOT NULL DEFAULT 0,
        destination TEXT    NOT NULL,           -- StandingAction name: 'Melt' | 'Gc'
        staged_at   INTEGER NOT NULL,
        consumed_at INTEGER,                    -- NULL = open until executed or explicitly overridden
        PRIMARY KEY (item_id, is_hq)
      );", connection);
    cmd.ExecuteNonQuery();
  }

  /// <summary>Upserts an open pull intent for the given item variant.</summary>
  internal static void Upsert(
    SqliteConnection connection, uint itemId, bool isHq, string destination, long now)
  {
    using var cmd = new SqliteCommand(
      @"INSERT INTO pull_intents (item_id, is_hq, destination, staged_at, consumed_at)
        VALUES (@iid, @hq, @dest, @now, NULL)
        ON CONFLICT(item_id, is_hq) DO UPDATE SET
          destination = @dest, staged_at = @now, consumed_at = NULL",
      connection);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
    cmd.Parameters.AddWithValue("@dest", destination);
    cmd.Parameters.AddWithValue("@now", now);
    cmd.ExecuteNonQuery();
  }

  /// <summary>Reads all unconsumed pull intents keyed by <c>(ItemId, IsHq)</c>.</summary>
  internal static Dictionary<(uint ItemId, bool IsHq), string> GetOpen(SqliteConnection connection)
  {
    var intents = new Dictionary<(uint ItemId, bool IsHq), string>();
    using var cmd = new SqliteCommand(
      "SELECT item_id, is_hq, destination FROM pull_intents WHERE consumed_at IS NULL",
      connection);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
      intents[((uint)reader.GetInt64(0), reader.GetInt32(1) != 0)] = reader.GetString(2);
    return intents;
  }

  /// <summary>
  /// Marks an open pull intent as consumed, optionally matching only
  /// <paramref name="expectedDestination"/> so melting never closes a GC intent and vice versa.
  /// </summary>
  internal static void Consume(
    SqliteConnection connection, uint itemId, bool isHq, long now, string? expectedDestination = null)
  {
    var sql = expectedDestination is null
      ? @"UPDATE pull_intents SET consumed_at = @now
          WHERE item_id = @iid AND is_hq = @hq AND consumed_at IS NULL"
      : @"UPDATE pull_intents SET consumed_at = @now
          WHERE item_id = @iid AND is_hq = @hq AND consumed_at IS NULL AND destination = @dest";
    using var cmd = new SqliteCommand(sql, connection);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
    cmd.Parameters.AddWithValue("@now", now);
    if (expectedDestination is not null)
      cmd.Parameters.AddWithValue("@dest", expectedDestination);
    cmd.ExecuteNonQuery();
  }

  /// <summary>Parses a persisted pull-intent destination (<c>"Melt"</c> or <c>"Gc"</c>) into its <see cref="RoutingExit"/>.</summary>
  internal static bool TryParseDestination(string destination, out RoutingExit exit)
  {
    switch (destination)
    {
      case nameof(StandingAction.Melt):
        exit = RoutingExit.Desynth;
        return true;
      case nameof(StandingAction.Gc):
        exit = RoutingExit.Gc;
        return true;
      default:
        exit = default;
        return false;
    }
  }

  /// <summary>
  /// Applies an open pull intent (without removing it from <paramref name="openIntents"/>) or falls
  /// back to a saved Review override for <paramref name="rowKey"/>. Returns <c>true</c> only when
  /// a pull intent claimed the row.
  /// </summary>
  internal static bool ApplyRowRouting(
    RoutedItem item,
    RoutingExit prePick,
    bool inScope,
    IReadOnlyDictionary<(uint ItemId, bool IsHq), string> openIntents,
    IReadOnlyDictionary<string, RoutingExit> priorReviewOverrides,
    string rowKey)
  {
    if (inScope && openIntents.TryGetValue((item.ItemId, item.IsHq), out var dest)
        && TryParseDestination(dest, out var pullExit))
    {
      item.Pile = pullExit;
      item.FromPullIntent = true;
      item.PlayerOverrode = pullExit != prePick;
      return true;
    }

    if (priorReviewOverrides.TryGetValue(rowKey, out var saved))
    {
      (item.Pile, item.PlayerOverrode) = ReviewModel.ApplySavedOverride(saved, prePick, item.Doors);
      item.FromPullIntent = false;
      return false;
    }

    return false;
  }

  /// <summary>
  /// Clears <see cref="RoutedItem.FromPullIntent"/> across <paramref name="items"/> for the given
  /// item variant when its shared pull intent is consumed.
  /// </summary>
  internal static void ClearPullIntentFlag(IEnumerable<RoutedItem> items, uint itemId, bool isHq)
  {
    foreach (var item in items)
    {
      if (item.ItemId == itemId && item.IsHq == isHq)
        item.FromPullIntent = false;
    }
  }

  /// <summary>
  /// Resets Review-originated overrides across <paramref name="items"/> while preserving
  /// rows routed from durable pull intents across Round boundaries.
  /// </summary>
  internal static void ClearReviewOverrides(IEnumerable<RoutedItem> items)
  {
    foreach (var item in items)
    {
      if (item.FromPullIntent) continue;
      item.Pile = ReviewModel.PrePickBagExit(item.Verdict, item.Doors);
      item.PlayerOverrode = false;
    }
  }
}
