using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// Reports SQLite database size (via <c>page_count * page_size</c> so WAL databases report
/// current pages accurately), WAL file size on disk, and top tables ranked by row count.
/// </summary>
internal readonly record struct DbFootprint(long FileBytes, long WalBytes, IReadOnlyList<(string Table, long Rows)> TopTables)
{
  internal static DbFootprint Read(SqliteConnection connection, string dbPath, int top = 3)
  {
    var pageCount = SchemaGuards.Scalar(connection, "PRAGMA page_count;");
    var pageSize = SchemaGuards.Scalar(connection, "PRAGMA page_size;");

    var walPath = dbPath + "-wal";
    var walBytes = File.Exists(walPath) ? new FileInfo(walPath).Length : 0L;

    var tables = SchemaGuards.UserTables(connection);

    var ranked = tables
      .Select(t => (Table: t, Rows: SchemaGuards.Scalar(connection, $"SELECT COUNT(*) FROM \"{t}\"")))
      .OrderByDescending(x => x.Rows)
      .ThenBy(x => x.Table)
      .Take(top)
      .ToList();

    return new DbFootprint(pageCount * pageSize, walBytes, ranked);
  }

  /// <summary>One sitrep line: "17.7 MB (+4.1 MB wal); rows: market_events 91,204, ...".</summary>
  internal string Line()
  {
    var wal = WalBytes > 0 ? $" (+{Mb(WalBytes)} wal)" : "";
    var rows = string.Join(", ", TopTables.Select(t => $"{t.Table} {t.Rows:N0}"));
    return $"{Mb(FileBytes)}{wal}; rows: {rows}";
  }

  private static string Mb(long bytes) => $"{bytes / 1_048_576.0:0.0} MB";
}
