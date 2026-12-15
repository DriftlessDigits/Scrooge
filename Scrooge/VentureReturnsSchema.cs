using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// The venture_returns table's schema beyond its V15 birth, extracted
/// Dalamud-free so the migration contract is linked-source testable against a
/// real temp SQLite DB (the MarketMemorySchema model). GilStorageBootstrap owns
/// the version gate and the logging; this class owns the statements.
/// </summary>
internal static class VentureReturnsSchema
{
  /// <summary>
  /// V42: stamps each captured venture row with its RetainerTask identity and cost.
  ///
  /// <para><c>venture_id</c> is the RetainerTask row, <c>venture_cost</c> the sheet's
  /// actual token cost, and <c>venture_category</c> the coarse kind (quick / field /
  /// highland / woodland / waterside / targeted) so seal-to-gil math uses directly
  /// measured costs rather than a static token assumption.</para>
  ///
  /// <para><b>NULL means pre-stamp history and is never imputed.</b> Token arithmetic
  /// reads stamped rows only, and a stamp read that fails at capture time writes NULL
  /// rather than dropping the capture row.</para>
  ///
  /// <para>Column-guarded ALTERs (the V22/V24/V25/V30/V34/V35/V37/V41 model):
  /// re-running is a no-op.</para>
  /// </summary>
  internal static void ApplyV42(SqliteConnection connection)
    => SchemaGuards.EnsureColumns(connection, "venture_returns",
        "venture_id INTEGER",
        "venture_cost INTEGER",
        "venture_category TEXT");
}
