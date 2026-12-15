using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Scrooge.Tests;

public class GilStorageBootstrapOptionsTests : IDisposable
{
  private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"scrooge_boot_opts_{Guid.NewGuid():N}");

  public GilStorageBootstrapOptionsTests()
  {
    Directory.CreateDirectory(_tempDir);
  }

  public void Dispose()
  {
    SqliteConnection.ClearAllPools();
    try { Directory.Delete(_tempDir, recursive: true); } catch { /* temp dir */ }
    GC.SuppressFinalize(this);
  }

  [Fact]
  public void GilStorageBootstrap_HasZeroMutableStaticFields()
  {
    var mutableBootstrapFields = typeof(GilStorageBootstrap)
      .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
      .Where(f => !f.IsInitOnly && !f.IsLiteral)
      .Select(f => f.Name)
      .ToList();

    Assert.Empty(mutableBootstrapFields);

    var mutableOptionsFields = typeof(BootstrapOptions)
      .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
      .Where(f => !f.IsInitOnly && !f.IsLiteral)
      .Select(f => f.Name)
      .ToList();

    Assert.Empty(mutableOptionsFields);
    Assert.Null(BootstrapOptions.Default.LogInfo);
    Assert.Null(BootstrapOptions.Default.LogDebug);
    Assert.Null(BootstrapOptions.Default.LogError);
    Assert.Null(BootstrapOptions.Default.JsonDirProvider);
    Assert.Null(BootstrapOptions.Default.JsonImporter);
  }

  [Fact]
  public void BootstrapOptions_IsolatesLoggingPerRun()
  {
    var dbPathA = Path.Combine(_tempDir, "a.db");
    var dbPathB = Path.Combine(_tempDir, "b.db");
    var logsA = new List<string>();

    using (var connA = new SqliteConnection($"Data Source={dbPathA}"))
    {
      connA.Open();
      GilStorageBootstrap.Run(connA, new SystemClock(), options: new BootstrapOptions(LogInfo: logsA.Add));
    }

    Assert.NotEmpty(logsA);
    var countAfterA = logsA.Count;

    using (var connB = new SqliteConnection($"Data Source={dbPathB}"))
    {
      connB.Open();
      GilStorageBootstrap.Run(connB, new SystemClock(), options: BootstrapOptions.Default);
    }

    Assert.Equal(countAfterA, logsA.Count);
  }

  [Fact]
  public void BootstrapOptions_IsolatesJsonImportFailuresAndArchivesAfterCommit()
  {
    var dirFail = Path.Combine(_tempDir, "json_fail");
    Directory.CreateDirectory(dirFail);
    var jsonFailPath = Path.Combine(dirFail, "gil_data.json");
    File.WriteAllText(jsonFailPath, "{}");

    var errors = new List<(string Message, Exception? Ex)>();
    var failDb = Path.Combine(_tempDir, "fail.db");
    using (var conn = new SqliteConnection($"Data Source={failDb}"))
    {
      conn.Open();
      GilStorageBootstrap.Run(
        conn,
        new SystemClock(),
        options: new BootstrapOptions(
          LogError: (msg, ex) => errors.Add((msg, ex)),
          JsonDirProvider: () => dirFail,
          JsonImporter: _ => throw new InvalidOperationException("boom")));

      using var cmd = new SqliteCommand("PRAGMA user_version;", conn);
      Assert.Equal(0, Convert.ToInt32(cmd.ExecuteScalar()));
    }

    Assert.Single(errors);
    Assert.True(File.Exists(jsonFailPath));
    Assert.False(File.Exists(jsonFailPath + ".bak"));

    var dirOk = Path.Combine(_tempDir, "json_ok");
    Directory.CreateDirectory(dirOk);
    var jsonOkPath = Path.Combine(dirOk, "gil_data.json");
    File.WriteAllText(jsonOkPath, "{}");

    string? importedPath = null;
    var okDb = Path.Combine(_tempDir, "ok.db");
    using (var conn = new SqliteConnection($"Data Source={okDb}"))
    {
      conn.Open();
      GilStorageBootstrap.Run(
        conn,
        new SystemClock(),
        options: new BootstrapOptions(
          JsonDirProvider: () => dirOk,
          JsonImporter: p =>
          {
            importedPath = p;
            return true;
          }));

      using var cmd = new SqliteCommand("PRAGMA user_version;", conn);
      Assert.True(Convert.ToInt32(cmd.ExecuteScalar()) > 1);
    }

    Assert.Equal(jsonOkPath, importedPath);
    Assert.False(File.Exists(jsonOkPath));
    Assert.True(File.Exists(jsonOkPath + ".bak"));
  }

  [Fact]
  public void BootstrapOptions_IsolatesRollbackDebugLoggingPerRun()
  {
    var dbPathA = Path.Combine(_tempDir, "rollback_a.db");
    var debugLinesA = new List<string>();

    static SqliteConnection OpenAutoRollbackDb(string path)
    {
      var conn = new SqliteConnection($"Data Source={path}");
      conn.Open();
      using var setup = conn.CreateCommand();
      setup.CommandText =
        "CREATE TABLE quotes (id INTEGER PRIMARY KEY, text TEXT, author TEXT, shown_count INTEGER, last_shown INTEGER);"
        + "CREATE TRIGGER trig_force_rollback BEFORE INSERT ON quotes BEGIN SELECT RAISE(ROLLBACK, 'forced rollback'); END;";
      setup.ExecuteNonQuery();
      return conn;
    }

    using (var connA = OpenAutoRollbackDb(dbPathA))
    {
      Assert.ThrowsAny<SqliteException>(() =>
        GilStorageBootstrap.Run(
          connA,
          new SystemClock(),
          ceiling: 1,
          options: new BootstrapOptions(LogDebug: debugLinesA.Add)));
    }

    Assert.Contains(debugLinesA, line => line.StartsWith("[GilTrack] rollback no-op:", StringComparison.Ordinal));
    var countAfterA = debugLinesA.Count;

    var dbPathB = Path.Combine(_tempDir, "rollback_b.db");
    var debugLinesB = new List<string>();
    using (var connB = OpenAutoRollbackDb(dbPathB))
    {
      Assert.ThrowsAny<SqliteException>(() =>
        GilStorageBootstrap.Run(
          connB,
          new SystemClock(),
          ceiling: 1,
          options: new BootstrapOptions(LogDebug: debugLinesB.Add)));
    }

    Assert.Equal(countAfterA, debugLinesA.Count);
    Assert.Contains(debugLinesB, line => line.StartsWith("[GilTrack] rollback no-op:", StringComparison.Ordinal));
  }
}
