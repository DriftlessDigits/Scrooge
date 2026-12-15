using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// Schema extensions for <c>routing_overrides</c>, extracted Dalamud-free for
/// linked-source testing. Initial table creation remains at V14 inside
/// <c>GilStorageBootstrap</c> to preserve migration history.
/// </summary>
internal static class RoutingOverrideSchema
{
  private const string OverridesTable = "routing_overrides";

  /// <summary>
  /// V46: Links an override ruling to the routing receipt it overrode.
  ///
  /// <para>Writes <c>receipt_id</c> directly when a matching standing receipt exists
  /// within the receipt dedupe window (matching <c>MarkRoutingReceiptOverridden</c>);
  /// overrides on lanes with no active receipt leave <c>receipt_id</c> NULL rather
  /// than pointing to an unrelated stale receipt. Pre-V46 rows remain NULL.</para>
  /// </summary>
  internal static void ApplyV46(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, OverridesTable, "receipt_id INTEGER");
}
