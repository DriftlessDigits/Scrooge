using Microsoft.Data.Sqlite;
using Scrooge.Recording;

namespace Scrooge.Tests;

/// <summary>
/// THE RECORDING TESTS' ONE CAPSULE FIXTURE (round capsule 7): a temp folder standing in for
/// the folder beside <c>scrooge.db</c>, a <see cref="FakeClock"/>, a book backup that writes a
/// small real SQLite file (its <c>user_version</c> 61) and counts its calls, a run log that
/// answers <see cref="RunLog"/> and counts its reads, a log that keeps every line, and a
/// <see cref="CapsuleSlot"/> holding the capsule the way the recorder holds one. Capsules are
/// read back only through <see cref="CapsuleReader"/>, never by poking files.
/// </summary>
internal sealed class TestCapsule : IDisposable
{
  internal readonly string Home = Path.Combine(Path.GetTempPath(), $"scrooge_capsule_{Guid.NewGuid():N}");
  internal readonly FakeClock Clock;
  internal readonly CapsuleSlot Slot = new();
  internal readonly List<string> Infos = [];
  internal readonly List<string> Warnings = [];
  internal readonly List<string> Errors = [];

  /// <summary>A fixture whose clock reads <paramref name="utcMs"/> (wall time) and <paramref name="nowMs"/> (steady).</summary>
  internal TestCapsule(long utcMs = 1_800_000_000_000, long nowMs = 1_000)
  {
    Clock = new FakeClock(DateTimeOffset.FromUnixTimeMilliseconds(utcMs), nowMs);
    Directory.CreateDirectory(Home);
  }

  /// <summary>How many times a capsule asked for the book's copy (the begin's, and the end's).</summary>
  internal int Backups { get; private set; }

  /// <summary>How long each book copy takes on the fixture's clock, in milliseconds (0 unless a test sets it).</summary>
  internal long BackupMs { get; set; }

  /// <summary>Runs inside each book copy, handed the path being written - a test's look at the capsule mid-copy.</summary>
  internal Action<string>? DuringBackup { get; set; }

  /// <summary>The run log's text the request's run log answers (the Ledger's Copy All text, live).</summary>
  internal string RunLog { get; set; } = "";

  /// <summary>How many times a capsule asked for the run log.</summary>
  internal int RunLogReads { get; private set; }

  /// <summary>The capsule's folder.</summary>
  internal string Folder => Capsule.FolderIn(Home);

  /// <summary>The log every request carries: each line kept by its level.</summary>
  internal CapsuleLog Log => new(Infos.Add, Warnings.Add, (_, m) => Errors.Add(m));

  /// <summary>
  /// A begin's request for Round <paramref name="runId"/>, at this fixture's home, clock, book
  /// backup and log; the settings are <paramref name="settings"/>, the Round started by the press
  /// unless told otherwise, in <paramref name="mode"/>.
  /// </summary>
  internal CapsuleRequest Request(
    bool recording = true,
    long runId = 42,
    string settings = "{}",
    RoundStartedBy startedBy = RoundStartedBy.Press,
    RoundMode mode = RoundMode.FullRound) => new(
      Recording: recording,
      Home: Home,
      RunId: runId,
      Clock: Clock,
      BackUpBook: BackUpBook,
      Settings: () => settings,
      GameVersion: () => "2026.10.21.0000.0000",
      RunLog: ReadRunLog,
      Build: "test build",
      StartedBy: startedBy,
      Mode: mode,
      Log: Log);

  /// <summary>Begins Round <paramref name="runId"/>'s capsule and holds it, the way the recorder does at a Round's start.</summary>
  internal void Begin(long runId, RoundStartedBy startedBy = RoundStartedBy.Press, RoundMode mode = RoundMode.FullRound)
    => Begin(Request(runId: runId, startedBy: startedBy, mode: mode));

  /// <summary>
  /// Begins the capsule <paramref name="request"/> asks for and holds it, closing whatever was
  /// held, through the slot's own begin; <paramref name="recordOpening"/> records what the game
  /// holds as the Round begins (none unless a test hands one: most tests read their doors themselves).
  /// </summary>
  internal void Begin(CapsuleRequest request, Action? recordOpening = null) => Slot.Begin(request, recordOpening ?? (() => { }));

  /// <summary>Every record the capsule holds, in stream order.</summary>
  internal List<CapsuleRecord> All() => CapsuleReader.ReadRecords(Folder).ToList();

  /// <summary>Every record the capsule holds from <paramref name="door"/>, in stream order.</summary>
  internal List<CapsuleRecord> Records(string door) => All().Where(r => r.Door == door).ToList();

  public void Dispose()
  {
    Slot.Close();
    SqliteConnection.ClearAllPools();
    try { Directory.Delete(Home, recursive: true); } catch { /* temp directory */ }
  }

  /// <summary>The run log, counted.</summary>
  private string ReadRunLog()
  {
    RunLogReads++;
    return RunLog;
  }

  /// <summary>
  /// A book backup that writes a real one-table SQLite file at user_version 61, and counts; it
  /// takes <see cref="BackupMs"/> on the clock and runs <see cref="DuringBackup"/> first.
  /// </summary>
  private void BackUpBook(string path)
  {
    Backups++;
    DuringBackup?.Invoke(path);
    Clock.Advance(TimeSpan.FromMilliseconds(BackupMs));
    using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
    connection.Open();
    using var cmd = connection.CreateCommand();
    cmd.CommandText = "CREATE TABLE t (x INTEGER); INSERT INTO t VALUES (1); PRAGMA user_version = 61;";
    cmd.ExecuteNonQuery();
  }
}
