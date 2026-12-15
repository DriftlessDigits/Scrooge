using System;
using System.IO;
using Microsoft.Data.Sqlite;
using Scrooge.Recording;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE BOOK'S COPY (round capsule 7): the capsule's second seam, against a real SQLite book
/// in WAL mode - the live book's mode. Rows written after the last checkpoint live only in
/// the WAL file, which is exactly what a file copy of the book would miss; the copy goes
/// through <see cref="BookCopy.Backup"/>, the same function the live path hands the capsule.
/// </summary>
public class BookCopyTests : IDisposable
{
  private readonly string _dir = Path.Combine(Path.GetTempPath(), $"scrooge_bookcopy_{Guid.NewGuid():N}");

  public BookCopyTests() => Directory.CreateDirectory(_dir);

  public void Dispose()
  {
    SqliteConnection.ClearAllPools();
    try { Directory.Delete(_dir, recursive: true); } catch { /* temp directory */ }
    GC.SuppressFinalize(this);
  }

  private static void Exec(SqliteConnection connection, string sql)
  {
    using var cmd = connection.CreateCommand();
    cmd.CommandText = sql;
    cmd.ExecuteNonQuery();
  }

  [Fact]
  public void TheCopy_HoldsTheRowsThatLiveOnlyInTheWal_AndTheBooksSchemaVersion()
  {
    var bookPath = Path.Combine(_dir, "scrooge.db");
    using var book = new SqliteConnection($"Data Source={bookPath}");
    book.Open();
    Exec(book, "PRAGMA journal_mode=WAL;");
    Exec(book, "PRAGMA wal_autocheckpoint=0;"); // nothing moves out of the WAL on its own
    Exec(book, "CREATE TABLE transactions (id INTEGER PRIMARY KEY, amount INTEGER); PRAGMA user_version = 61;");
    Exec(book, "PRAGMA wal_checkpoint(TRUNCATE);");
    // Written after the checkpoint, with the book's connection still open: these rows are in the WAL only.
    Exec(book, "INSERT INTO transactions (amount) VALUES (100), (250), (4000);");
    Assert.True(new FileInfo(bookPath + "-wal").Length > 0, "the rows should be sitting in the WAL");

    var copyPath = Path.Combine(_dir, "book.db");
    BookCopy.Backup(book, copyPath);

    using var copy = new SqliteConnection($"Data Source={copyPath};Mode=ReadOnly;Pooling=False");
    copy.Open();
    using var sum = copy.CreateCommand();
    sum.CommandText = "SELECT COUNT(*), SUM(amount) FROM transactions";
    using var reader = sum.ExecuteReader();
    Assert.True(reader.Read());
    Assert.Equal(3, reader.GetInt64(0));
    Assert.Equal(4350, reader.GetInt64(1));
    Assert.Equal(61, BookCopy.SchemaVersion(copyPath));
    // The copy is one self-contained file: nothing of it waits in a WAL beside it.
    Assert.False(File.Exists(copyPath + "-wal"));
  }
}
