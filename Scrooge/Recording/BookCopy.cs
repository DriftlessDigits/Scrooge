using Microsoft.Data.Sqlite;

namespace Scrooge.Recording;

/// <summary>
/// THE BOOK'S COPY, for a capsule: SQLite's online backup through the book's own connection
/// rather than a file copy - the book runs in WAL mode, and copying the main file alone misses
/// rows still in the WAL. Backing up through the connection sees the exact committed view that
/// readers see.
///
/// <para>The copy leaves WAL mode once written, so it is one self-contained file (no
/// <c>-wal</c> or <c>-shm</c> beside it). Its connections are unpooled, so nothing holds the
/// file open after the copy - the capsule's folder must be free to move.</para>
///
/// <para>Dalamud-free and linked into the tests; live it is handed
/// <c>GilStorage.Connection</c> on the framework thread, which is where the Round's press runs.</para>
/// </summary>
internal static class BookCopy
{
  /// <summary>Backs <paramref name="book"/> up into a new file at <paramref name="path"/>; throws on any failure.</summary>
  internal static void Backup(SqliteConnection book, string path)
  {
    using var copy = Open(path, SqliteOpenMode.ReadWriteCreate);
    book.BackupDatabase(copy);
    using var mode = copy.CreateCommand();
    mode.CommandText = "PRAGMA journal_mode=DELETE;";
    mode.ExecuteNonQuery();
  }

  /// <summary>The <c>PRAGMA user_version</c> of the book file at <paramref name="path"/> - its schema rung.</summary>
  internal static long SchemaVersion(string path)
  {
    using var connection = Open(path, SqliteOpenMode.ReadOnly);
    using var cmd = connection.CreateCommand();
    cmd.CommandText = "PRAGMA user_version;";
    return (long)cmd.ExecuteScalar()!;
  }

  private static SqliteConnection Open(string path, SqliteOpenMode mode)
  {
    var connection = new SqliteConnection(new SqliteConnectionStringBuilder
    {
      DataSource = path,
      Mode = mode,
      Pooling = false,
    }.ToString());
    connection.Open();
    return connection;
  }
}
