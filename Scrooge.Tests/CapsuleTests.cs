using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using Scrooge.Recording;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE CAPSULE'S BEGIN AND CLOSE (round capsule 7, part 1): the one seam the capsule is
/// tested at, over the recording tests' one fixture (<see cref="TestCapsule"/>): a temp folder
/// standing in for the folder beside <c>scrooge.db</c>, a <see cref="FakeClock"/>, and a book
/// backup that writes a small real SQLite file (its <c>user_version</c> 61) and counts its
/// calls - so "off copies no book" is a count of zero, not a missing file. Capsules are read
/// back through <see cref="CapsuleReader"/>, never by poking the files.
/// </summary>
public sealed class CapsuleTests : IDisposable
{
  private readonly TestCapsule _capsule = new(utcMs: 1_800_000_000_123, nowMs: 5_000);

  public void Dispose() => _capsule.Dispose();

  private string CapsuleDir => _capsule.Folder;

  private string StreamPath => Path.Combine(CapsuleDir, Capsule.StreamFile);

  private CapsuleRequest Request(bool recording, long runId = 42, string settings = "{\"RecordRounds\":true}")
    => _capsule.Request(recording, runId, settings);

  [Fact]
  public void Off_WritesNothing_CopiesNoBook_AndReadsNeitherTheSettingsNorTheGame()
  {
    var settingsReads = 0;
    var gameReads = 0;
    var runLogReads = 0;
    var openings = 0;
    var request = Request(recording: false) with
    {
      Settings = () => { settingsReads++; return "{}"; },
      GameVersion = () => { gameReads++; return "2026.10.21.0000.0000"; },
      RunLog = () => { runLogReads++; return "the run log"; },
    };

    Assert.Null(Capsule.Begin(request));
    var slot = new CapsuleSlot();
    slot.Begin(request, () => openings++); // the recorder's begin: the capsule's, the hold, the opening state

    Assert.False(slot.IsOpen);
    Assert.False(Directory.Exists(CapsuleDir));
    Assert.Empty(Directory.GetFileSystemEntries(_capsule.Home));
    Assert.Equal(0, _capsule.Backups);
    Assert.Equal(0, settingsReads); // off serializes no settings
    Assert.Equal(0, gameReads);     // and reads no game version
    Assert.Equal(0, openings);      // and no game state (round capsule 7f)
    // An off Round's completions and end find no capsule open: no run log is ever built.
    Assert.False(slot.RecordRunLog());
    slot.End();
    Assert.Equal(0, runLogReads);
    Assert.Equal(0, _capsule.Backups); // and no book after it
    Assert.Empty(Directory.GetFileSystemEntries(_capsule.Home));
    Assert.Empty(_capsule.Errors);
  }

  [Fact]
  public void On_WritesTheBookTheSettingsTheLabelAndTheStream()
  {
    using var capsule = Capsule.Begin(Request(recording: true));

    Assert.NotNull(capsule);
    Assert.Equal(
      new[] { "book.db", "label.json", "settings.json", "stream.jsonl" },
      Names(CapsuleDir));
    Assert.Equal(1, _capsule.Backups);
    Assert.Equal("{\"RecordRounds\":true}", File.ReadAllText(Path.Combine(CapsuleDir, "settings.json")));
    Assert.Empty(_capsule.Errors);
    // The begin's one Info line names what the copy cost.
    var info = Assert.Single(_capsule.Infos);
    Assert.StartsWith("[Capsule]", info);
    Assert.Contains(" ms", info);
    Assert.Contains(" bytes", info);
  }

  [Fact]
  public void TheLabel_CarriesItsFacts()
  {
    using var capsule = Capsule.Begin(Request(recording: true, runId: 42));

    var label = CapsuleReader.ReadLabel(CapsuleDir);
    Assert.Equal(1, label.StreamFormat);
    Assert.Equal(61, label.BookSchemaVersion);
    Assert.Equal("2026.10.21.0000.0000", label.GameVersion);
    Assert.Equal("test build", label.Build);
    Assert.Equal(42, label.RunId);
    Assert.Equal(1_800_000_000_123, label.BeganUtcMs);
    Assert.Equal(5_000, label.BeganMs);
  }

  [Fact]
  public void EveryRecord_IsOnDiskBeforeClose_StampedByTheRoundsClock()
  {
    var capsule = Capsule.Begin(Request(recording: true, runId: 42))!;
    _capsule.Clock.Advance(TimeSpan.FromMilliseconds(250));
    Assert.True(capsule.Append("dice", "roll", new { max = 3, rolled = 2 }));

    // Read back while the capsule is still open: a crash here keeps both records.
    var records = CapsuleReader.ReadRecords(CapsuleDir);

    Assert.Collection(records,
      start =>
      {
        Assert.Equal(1, start.Seq);
        Assert.Equal(1_800_000_000_123, start.UtcMs);
        Assert.Equal(5_000, start.Ms);
        Assert.Equal("capsule", start.Door);
        Assert.Equal("round-start", start.Kind);
        Assert.Equal("{\"runId\":42,\"startedBy\":\"Press\",\"mode\":\"FullRound\"}", start.Payload.GetRawText());
      },
      roll =>
      {
        Assert.Equal(2, roll.Seq);
        Assert.Equal(1_800_000_000_373, roll.UtcMs);
        Assert.Equal(5_250, roll.Ms);
        Assert.Equal("dice", roll.Door);
        Assert.Equal("roll", roll.Kind);
        Assert.Equal(2, roll.Payload.GetProperty("rolled").GetInt32());
      });

    capsule.Close();
    capsule.Close(); // twice is safe
    Assert.False(capsule.Append("dice", "roll", new { max = 3, rolled = 1 })); // a closed capsule takes none
    Assert.Equal(2, CapsuleReader.ReadRecords(CapsuleDir).Count);
    Assert.Empty(_capsule.Errors);
  }

  /// <summary>
  /// The press that starts a Round is heard before its capsule exists (the choice point tells
  /// the recorder, then the apply begins the capsule), and the plan screen's skips are set
  /// before the press and never persisted - so the round-start record carries both.
  /// </summary>
  [Fact]
  public void TheRoundStart_CarriesWhatBeganTheRound_AndTheMode()
  {
    using var capsule = Capsule.Begin(_capsule.Request(runId: 42, startedBy: RoundStartedBy.Restore,
      mode: RoundMode.RepriceListings))!;

    var start = Assert.Single(CapsuleReader.ReadRecords(CapsuleDir));
    Assert.Equal("round-start", start.Kind);
    Assert.Equal("{\"runId\":42,\"startedBy\":\"Restore\",\"mode\":\"RepriceListings\"}", start.Payload.GetRawText());
  }

  /// <summary>
  /// A capsule may be replayed long after it was recorded, so an enum is written as its name:
  /// a reordered enum would turn a recorded number into the wrong value without a sound,
  /// where a renamed one fails loud on read. Both ways in are pinned - a door's write
  /// (through <see cref="CapsuleWrites"/>) and a plain object appended straight to the capsule.
  /// </summary>
  [Fact]
  public void AnEnum_IsWrittenAsItsName_NeverItsNumber()
  {
    using var capsule = Capsule.Begin(Request(recording: true))!;
    var slot = new CapsuleSlot();
    slot.Hold(capsule);

    CapsuleWrites.Write(slot, "flow", "completed", RunCompletion.Died(RunKind.TurnIn, "the supply list closed"));
    capsule.Append("choice", "made", new { stage = RoundStage.Desynth, exit = (RoutingExit?)RoutingExit.Vendor });

    var records = CapsuleReader.ReadRecords(CapsuleDir);
    Assert.Equal(
      "{\"kind\":\"TurnIn\",\"outcome\":\"Aborted\",\"reason\":\"the supply list closed\",\"facts\":{\"desynthRunId\":null,\"itemsProcessed\":0}}",
      records[1].Payload.GetRawText());
    Assert.Equal("{\"stage\":\"Desynth\",\"exit\":\"Vendor\"}", records[2].Payload.GetRawText());
    Assert.Empty(_capsule.Errors);
  }

  [Fact]
  public void Append_FromManyThreads_KeepsEveryRecordWholeAndInOrder()
  {
    using var capsule = Capsule.Begin(Request(recording: true))!;

    System.Threading.Tasks.Parallel.For(0, 200, i => capsule.Append("network", "reply", new { i }));

    var records = CapsuleReader.ReadRecords(CapsuleDir);
    Assert.Equal(201, records.Count);
    for (var n = 0; n < records.Count; n++) Assert.Equal(n + 1, records[n].Seq);
  }

  [Fact]
  public void ASecondRound_ReplacesTheFirstWhole()
  {
    var first = Capsule.Begin(Request(recording: true, runId: 42, settings: "{\"first\":1}"))!;
    first.Append("dice", "roll", new { rolled = 1 });
    first.Close();
    // Something only the first capsule holds: if any of its files survived, this would.
    File.WriteAllText(Path.Combine(CapsuleDir, "first-only.txt"), "the first Round's");

    using var second = Capsule.Begin(Request(recording: true, runId: 43, settings: "{\"second\":2}"))!;

    Assert.Equal(new[] { "book.db", "label.json", "settings.json", "stream.jsonl" }, Names(CapsuleDir));
    Assert.Equal(43, CapsuleReader.ReadLabel(CapsuleDir).RunId);
    Assert.Equal("{\"second\":2}", File.ReadAllText(Path.Combine(CapsuleDir, "settings.json")));
    var only = Assert.Single(CapsuleReader.ReadRecords(CapsuleDir));
    Assert.Equal("round-start", only.Kind);
    Assert.Equal(43, only.Payload.GetProperty("runId").GetInt64());
    // Only one capsule stands: no staging or retired folder is left beside it.
    Assert.Equal(new[] { "capsule" }, Array.ConvertAll(Directory.GetFileSystemEntries(_capsule.Home), e => Path.GetFileName(e)!));
    Assert.Equal(2, _capsule.Backups);
    Assert.Empty(_capsule.Errors);
  }

  [Fact]
  public void TheSameRound_AfterAReload_KeepsItsRecords_AndAddsAReloadedMarker()
  {
    var before = Capsule.Begin(Request(recording: true, runId: 42))!;
    before.Append("dice", "roll", new { rolled = 1 });
    before.Close(); // the plugin went down

    _capsule.Clock.Advance(TimeSpan.FromSeconds(30));
    using var after = Capsule.Begin(_capsule.Request(runId: 42, settings: "{\"RecordRounds\":true}", startedBy: RoundStartedBy.Restore))!;
    after.Append("dice", "roll", new { rolled = 2 });

    Assert.Equal(new[] { "round-start", "roll", "reloaded", "roll" },
      Array.ConvertAll([.. CapsuleReader.ReadRecords(CapsuleDir)], r => r.Kind));
    var records = CapsuleReader.ReadRecords(CapsuleDir);
    Assert.Equal(new long[] { 1, 2, 3, 4 }, Array.ConvertAll([.. records], r => r.Seq));
    Assert.Equal(35_000, records[2].Ms);
    Assert.Equal("{\"runId\":42,\"tornBytesCut\":0}", records[2].Payload.GetRawText());
    // A continuation is not a new capsule: the book is not copied again and the begin's settings and label stand.
    Assert.Equal(1, _capsule.Backups);
    Assert.Equal("{\"RecordRounds\":true}", File.ReadAllText(Path.Combine(CapsuleDir, "settings.json")));
    Assert.Equal(5_000, CapsuleReader.ReadLabel(CapsuleDir).BeganMs);
    Assert.Empty(_capsule.Warnings);
    Assert.Empty(_capsule.Errors);
  }

  // ==========================================================================
  // The settings, recorded again
  // ==========================================================================

  /// <summary>
  /// A save while the capsule is open records the settings again only when they changed from
  /// the last recorded - the begin's copy first - compared as data, not as text: the same
  /// settings written with other whitespace are the same settings.
  /// </summary>
  [Fact]
  public void ASettingsSave_IsRecordedOnlyWhenTheSettingsChanged()
  {
    using var capsule = Capsule.Begin(Request(recording: true, settings: "{\n  \"HQ\": true,\n  \"Floor\": 40\n}"))!;

    Assert.False(capsule.RecordSettings("{\"HQ\":true,\"Floor\":40}")); // the begin's settings, saved again
    Assert.True(capsule.RecordSettings("{\n  \"HQ\": true,\n  \"Floor\": 55\n}"));
    Assert.False(capsule.RecordSettings("{\n  \"HQ\": true,\n  \"Floor\": 55\n}"));
    Assert.True(capsule.RecordSettings("{\"HQ\":true,\"Floor\":40}")); // changed back is a change

    var records = CapsuleReader.ReadRecords(CapsuleDir);
    Assert.Equal(new[] { "round-start", "settings", "settings" }, Array.ConvertAll([.. records], r => r.Kind));
    Assert.Equal("{\"HQ\":true,\"Floor\":55}", records[1].Payload.GetRawText());
    Assert.Equal("{\"HQ\":true,\"Floor\":40}", records[2].Payload.GetRawText());
    Assert.Empty(_capsule.Errors);
  }

  [Fact]
  public void SettingsThatAreNotJson_StopTheStream_AndNeverThrow()
  {
    using var capsule = Capsule.Begin(Request(recording: true))!;

    Assert.False(capsule.RecordSettings("not settings"));

    Assert.False(capsule.IsOpen);
    Assert.StartsWith("[Capsule] Round 42's stream stopped taking records (settings from capsule)", Assert.Single(_capsule.Errors));
  }

  /// <summary>
  /// After a reload the capsule knows the last settings it recorded (its last settings record,
  /// or its settings.json), so settings saved before the plugin went down are not recorded
  /// again - and settings changed while it was down are recorded after the reloaded marker.
  /// </summary>
  [Fact]
  public void AContinuation_RecordsTheSettingsOnlyWhenTheyChangedSinceTheLastRecorded()
  {
    var first = Capsule.Begin(Request(recording: true, settings: "{\"Floor\":40}"))!;
    first.RecordSettings("{\"Floor\":55}");
    first.Close();

    var same = Capsule.Begin(_capsule.Request(settings: "{\"Floor\":55}", startedBy: RoundStartedBy.Restore))!;
    same.Close();
    using var changed = Capsule.Begin(_capsule.Request(settings: "{\"Floor\":70}", startedBy: RoundStartedBy.Restore))!;

    var records = CapsuleReader.ReadRecords(CapsuleDir);
    Assert.Equal(new[] { "round-start", "settings", "reloaded", "reloaded", "settings" }, Array.ConvertAll([.. records], r => r.Kind));
    Assert.Equal("{\"Floor\":70}", records[^1].Payload.GetRawText());
    Assert.Equal("{\"Floor\":40}", File.ReadAllText(Path.Combine(CapsuleDir, "settings.json"))); // the begin's copy stands
  }

  // ==========================================================================
  // The measure
  // ==========================================================================

  /// <summary>
  /// The end's measure line names the stream and the capsule, how long the Round ran, and what
  /// the book after it cost: the copy's milliseconds on the clock's steady count (the fixture's
  /// copy takes 30) and <c>book-after.db</c>'s bytes (the fixture's one-table book is two
  /// 4,096-byte pages).
  /// </summary>
  [Fact]
  public void AnEnd_LogsTheStreamsMeasure_AndWhatTheBookAfterItCost()
  {
    var capsule = Capsule.Begin(Request(recording: true))!;
    capsule.Append("dice", "roll", new { rolled = 1 });
    _capsule.Clock.Advance(TimeSpan.FromSeconds(754));
    _capsule.BackupMs = 30;

    capsule.End();

    var bytes = new FileInfo(StreamPath).Length;
    var folder = 0L;
    foreach (var file in Directory.GetFiles(CapsuleDir)) folder += new FileInfo(file).Length;
    Assert.Equal(8192, new FileInfo(Path.Combine(CapsuleDir, "book-after.db")).Length);
    Assert.Equal($"[Capsule] Round 42's capsule ended: 3 records, the stream {bytes} bytes, the capsule {folder} bytes, the Round ran 754 s, "
      + "the book after it copied in 30 ms (book-after.db 8192 bytes)",
      _capsule.Infos[^1]);
    capsule.End(); // a second end writes and measures nothing
    Assert.Equal(2, _capsule.Infos.Count); // the begin's line and the end's
  }

  [Fact]
  public void AClose_LogsTheStreamsMeasure_SayingItHasNoEnd()
  {
    var capsule = Capsule.Begin(Request(recording: true))!;
    _capsule.Clock.Advance(TimeSpan.FromSeconds(61));

    capsule.Close();
    capsule.Close();

    Assert.Equal(2, _capsule.Infos.Count);
    Assert.StartsWith("[Capsule] Round 42's capsule closed with no end (a reload continues it): 1 record, the stream ", _capsule.Infos[^1]);
    Assert.EndsWith(" bytes, the Round ran 61 s", _capsule.Infos[^1]);
  }

  // ==========================================================================
  // What the Round left: the run log and the book after it
  // ==========================================================================

  [Fact]
  public void ACompletion_WritesTheRunLog_AndTheNextReplacesItWhole()
  {
    using var capsule = Capsule.Begin(Request(recording: true))!;

    _capsule.RunLog = "--- Pinch Run Complete ---\n";
    Assert.True(capsule.RecordRunLog());
    Assert.Equal("--- Pinch Run Complete ---\n", File.ReadAllText(RunLogPath));

    _capsule.RunLog = "--- Pinch Run Complete ---\n--- Recon Run Complete ---\n";
    Assert.True(capsule.RecordRunLog());

    Assert.Equal("--- Pinch Run Complete ---\n--- Recon Run Complete ---\n", File.ReadAllText(RunLogPath));
    // Written beside and swapped in: nothing half-written is left next to it.
    Assert.Equal(new[] { "book.db", "label.json", "run-log.txt", "settings.json", "stream.jsonl" }, Names(CapsuleDir));
    // A file, not a record: the stream holds only its start.
    Assert.Equal("round-start", Assert.Single(CapsuleReader.ReadRecords(CapsuleDir)).Kind);
    Assert.Equal(2, _capsule.RunLogReads);
    Assert.Empty(_capsule.Errors);
  }

  /// <summary>
  /// The run log in the capsule is the text Copy All pastes, byte for byte: the one builder's
  /// text for the sample transcript (<see cref="RunLogTextTests"/>), written as UTF-8 with no
  /// byte-order mark.
  /// </summary>
  [Fact]
  public void TheRunLog_IsByteForByteWhatCopyAllPastes()
  {
    var text = RunLogText.Build(RunLogTextTests.SampleRail, RunLogTextTests.SampleHalt,
      RunLogTextTests.SampleEntries(), rulingsOwed: 3);
    _capsule.RunLog = text;
    using var capsule = Capsule.Begin(Request(recording: true))!;

    capsule.RecordRunLog();

    var bytes = File.ReadAllBytes(RunLogPath);
    Assert.Equal(new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text), bytes);
    Assert.NotEqual(0xEF, bytes[0]); // no byte-order mark
  }

  /// <summary>
  /// The end writes the run log, then the book after the Round, then <c>round-end</c>: inside
  /// the end's copy the run log is already the end's and the stream has no <c>round-end</c>
  /// yet, and after it <c>round-end</c> is the last record.
  /// </summary>
  [Fact]
  public void TheEnd_WritesTheRunLogThenTheBookAfter_BeforeItsRoundEnd()
  {
    var capsule = Capsule.Begin(Request(recording: true))!;
    _capsule.RunLog = "at a completion\n";
    capsule.RecordRunLog();
    _capsule.RunLog = "at the end\n";
    string? runLogAtCopy = null;
    string? lastKindAtCopy = null;
    _capsule.DuringBackup = _ =>
    {
      runLogAtCopy = File.ReadAllText(RunLogPath);
      lastKindAtCopy = CapsuleReader.ReadRecords(CapsuleDir)[^1].Kind;
    };

    capsule.End();

    Assert.Equal("at the end\n", runLogAtCopy);
    Assert.Equal("round-start", lastKindAtCopy);
    Assert.Equal(2, _capsule.Backups); // the begin's copy and the end's
    Assert.Equal(new[] { "book-after.db", "book.db", "label.json", "run-log.txt", "settings.json", "stream.jsonl" }, Names(CapsuleDir));
    Assert.Equal("at the end\n", File.ReadAllText(RunLogPath));
    var last = CapsuleReader.ReadRecords(CapsuleDir)[^1];
    Assert.Equal("round-end", last.Kind);
    Assert.Equal("{\"runId\":42}", last.Payload.GetRawText());
    Assert.Equal(61, BookCopy.SchemaVersion(Path.Combine(CapsuleDir, "book-after.db")));
    Assert.Empty(_capsule.Errors);
  }

  /// <summary>
  /// The book after the Round is the same online backup as the start's copy, through the
  /// book's own connection: rows the Round wrote that still sit only in the WAL reach it, the
  /// start's copy stays as the book stood, and its <c>user_version</c> is the book's.
  /// </summary>
  [Fact]
  public void TheBookAfter_IsTheBookAsTheRoundLeftIt_RowsInTheWalIncluded()
  {
    using var book = new SqliteConnection($"Data Source={Path.Combine(_capsule.Home, "scrooge.db")};Pooling=False");
    book.Open();
    Exec(book, "PRAGMA journal_mode=WAL;");
    Exec(book, "PRAGMA wal_autocheckpoint=0;"); // nothing moves out of the WAL on its own
    Exec(book, "CREATE TABLE transactions (id INTEGER PRIMARY KEY, amount INTEGER); PRAGMA user_version = 62;");
    Exec(book, "INSERT INTO transactions (amount) VALUES (100);");
    Exec(book, "PRAGMA wal_checkpoint(TRUNCATE);");
    var capsule = Capsule.Begin(Request(recording: true) with { BackUpBook = path => BookCopy.Backup(book, path) })!;

    // What the Round wrote, after the start's copy: in the WAL only.
    Exec(book, "INSERT INTO transactions (amount) VALUES (250), (4000);");
    Assert.True(new FileInfo(Path.Combine(_capsule.Home, "scrooge.db-wal")).Length > 0, "the rows should be sitting in the WAL");
    capsule.End();

    var after = Path.Combine(CapsuleDir, "book-after.db");
    Assert.Equal(62, BookCopy.SchemaVersion(after));
    Assert.Equal((3, 4350), Sum(after));
    Assert.Equal((1, 100), Sum(Path.Combine(CapsuleDir, "book.db")));
    Assert.False(File.Exists(after + "-wal")); // one self-contained file
    Assert.Empty(_capsule.Errors);
  }

  /// <summary>
  /// A Round that stops (the plugin's dispose) writes neither file anew: the last completion's
  /// run log stands and there is no book after it. When the Round comes back after the reload,
  /// the continued capsule goes on rewriting the run log at its completions.
  /// </summary>
  [Fact]
  public void ACompletionThenAClose_LeavesThatRunLog_AndNoBookAfter_AndAContinuationRewritesIt()
  {
    var before = Capsule.Begin(Request(recording: true, runId: 42))!;
    _capsule.RunLog = "after the pinch\n";
    before.RecordRunLog();
    _capsule.RunLog = "never written\n";

    before.Close();

    Assert.Equal("after the pinch\n", File.ReadAllText(RunLogPath));
    Assert.False(File.Exists(Path.Combine(CapsuleDir, "book-after.db")));
    Assert.Equal(1, _capsule.Backups);
    Assert.Equal(1, _capsule.RunLogReads);
    Assert.False(before.RecordRunLog()); // a closed capsule takes no run log

    _capsule.RunLog = "after the recon\n";
    using var after = Capsule.Begin(_capsule.Request(runId: 42, settings: "{\"RecordRounds\":true}", startedBy: RoundStartedBy.Restore))!;
    Assert.True(after.RecordRunLog());

    Assert.Equal("after the recon\n", File.ReadAllText(RunLogPath));
    Assert.Empty(_capsule.Errors);
  }

  /// <summary>
  /// A run log that cannot be built or written is said at Error and stops nothing: the stream
  /// stays open, the end still copies the book and writes <c>round-end</c> last - a missing
  /// file is visible, a hole in the stream is not.
  /// </summary>
  [Fact]
  public void ARunLogThatThrows_IsLoggedAtError_AndTheRoundEndStillLands()
  {
    var capsule = Capsule.Begin(Request(recording: true) with { RunLog = () => throw new IOException("the disk is full") })!;

    Assert.False(capsule.RecordRunLog());
    Assert.True(capsule.IsOpen);
    Assert.True(capsule.Append("dice", "roll", new { rolled = 1 }));
    capsule.End();

    Assert.Equal(new[]
    {
      "[Capsule] Round 42's run log could not be written (the disk is full) - the Round carries on recording, and the last run log written stands",
      "[Capsule] Round 42's run log could not be written (the disk is full) - the Round carries on recording, and the last run log written stands",
    }, _capsule.Errors);
    Assert.False(File.Exists(RunLogPath));
    Assert.True(File.Exists(Path.Combine(CapsuleDir, "book-after.db")));
    Assert.Equal(new[] { "round-start", "roll", "round-end" }, Array.ConvertAll([.. CapsuleReader.ReadRecords(CapsuleDir)], r => r.Kind));
  }

  /// <summary>
  /// An end copy that fails is said at Error, leaves no file (not even a part of one), and the
  /// end goes on: the run log is written, <c>round-end</c> lands last, and the measure says
  /// there is no book after it.
  /// </summary>
  [Fact]
  public void ABookAfterCopyThatThrows_IsLoggedAtError_LeavesNoFile_AndTheRoundEndStillLands()
  {
    var copies = 0;
    var capsule = Capsule.Begin(Request(recording: true) with
    {
      BackUpBook = path =>
      {
        copies++;
        if (copies == 1)
        {
          using var start = new SqliteConnection($"Data Source={path};Pooling=False");
          start.Open();
          Exec(start, "PRAGMA user_version = 61;");
          return;
        }
        File.WriteAllText(path, "half a book");
        throw new IOException("the disk is full");
      },
    })!;
    _capsule.RunLog = "at the end\n";

    capsule.End();

    Assert.Equal("[Capsule] Round 42's book after the Round could not be copied (the disk is full) - the capsule ends without book-after.db",
      Assert.Single(_capsule.Errors));
    Assert.Equal(new[] { "book.db", "label.json", "run-log.txt", "settings.json", "stream.jsonl" }, Names(CapsuleDir));
    Assert.Equal("at the end\n", File.ReadAllText(RunLogPath));
    Assert.Equal("round-end", CapsuleReader.ReadRecords(CapsuleDir)[^1].Kind);
    Assert.EndsWith(" s, no book-after.db (its copy failed)", _capsule.Infos[^1]);
  }

  private string RunLogPath => Path.Combine(CapsuleDir, Capsule.RunLogFile);

  private static void Exec(SqliteConnection connection, string sql)
  {
    using var cmd = connection.CreateCommand();
    cmd.CommandText = sql;
    cmd.ExecuteNonQuery();
  }

  /// <summary>How many transactions a book file holds, and their sum.</summary>
  private static (long Count, long Sum) Sum(string path)
  {
    using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
    connection.Open();
    using var cmd = connection.CreateCommand();
    cmd.CommandText = "SELECT COUNT(*), SUM(amount) FROM transactions";
    using var reader = cmd.ExecuteReader();
    reader.Read();
    return (reader.GetInt64(0), reader.GetInt64(1));
  }

  // ==========================================================================
  // The torn record and the bad line
  // ==========================================================================

  /// <summary>
  /// A game crash mid-write leaves the stream's last line torn. The continuation cuts that one
  /// line, says so at Warning with its length, marks the reloaded record, and goes on recording;
  /// the stream it leaves reads back whole.
  /// </summary>
  [Fact]
  public void ATornLastLine_IsCutOnContinuation_AndTheRoundGoesOnRecording()
  {
    var before = Capsule.Begin(Request(recording: true, runId: 42))!;
    before.Append("dice", "roll", new { rolled = 1 });
    before.Close();
    const string torn = "{\"seq\":3,\"utcMs\":18000";
    File.AppendAllText(StreamPath, torn); // the crash: a record half-written, no newline

    // Read anywhere else, the torn line fails loud.
    var refused = Assert.Throws<InvalidDataException>(() => CapsuleReader.ReadRecords(CapsuleDir));
    Assert.Contains("line 3", refused.Message);

    using var after = Capsule.Begin(_capsule.Request(runId: 42, settings: "{\"RecordRounds\":true}", startedBy: RoundStartedBy.Restore))!;
    after.Append("dice", "roll", new { rolled = 2 });

    var warning = Assert.Single(_capsule.Warnings);
    Assert.Equal($"[Capsule] Round 42's stream ended in a torn record ({torn.Length} bytes, a write the crash cut short) - it was cut, and recording continues",
      warning);
    var records = CapsuleReader.ReadRecords(CapsuleDir);
    Assert.Equal(new[] { "round-start", "roll", "reloaded", "roll" }, Array.ConvertAll([.. records], r => r.Kind));
    Assert.Equal(new long[] { 1, 2, 3, 4 }, Array.ConvertAll([.. records], r => r.Seq));
    Assert.Equal($"{{\"runId\":42,\"tornBytesCut\":{torn.Length}}}", records[2].Payload.GetRawText());
    Assert.Empty(_capsule.Errors);
  }

  /// <summary>
  /// A blank line is not a record, and only the last line may be cut, only on continuation:
  /// a bad line before the last fails every read, and the continuation refuses the capsule
  /// out loud (the Round runs unrecorded) rather than skip it.
  /// </summary>
  [Fact]
  public void ABlankLine_FailsLoud_AndABadLineBeforeTheLastFailsTheContinuationLoud()
  {
    var before = Capsule.Begin(Request(recording: true, runId: 42))!;
    before.Append("dice", "roll", new { rolled = 1 });
    before.Close();
    var lines = File.ReadAllLines(StreamPath);
    File.WriteAllText(StreamPath, lines[0] + "\n\n" + lines[1] + "\n");

    var refused = Assert.Throws<InvalidDataException>(() => CapsuleReader.ReadRecords(CapsuleDir));
    Assert.Contains("line 2 is not a capsule record: the line is blank", refused.Message);

    Assert.Null(Capsule.Begin(_capsule.Request(runId: 42, startedBy: RoundStartedBy.Restore)));
    Assert.Contains("line 2 is not a capsule record", Assert.Single(_capsule.Errors));
    Assert.Empty(_capsule.Warnings);
  }

  // ==========================================================================
  // The faults
  // ==========================================================================

  [Fact]
  public void ABeginThatCannotWrite_ReachesTheLog_DoesNotThrow_AndLeavesTheStandingCapsuleWhole()
  {
    Capsule.Begin(Request(recording: true, runId: 42))!.Close();
    var failing = Request(recording: true, runId: 43) with
    {
      BackUpBook = _ => throw new IOException("the disk is full"),
    };

    var capsule = Capsule.Begin(failing);

    Assert.Null(capsule);
    var error = Assert.Single(_capsule.Errors);
    Assert.Equal("[Capsule] Round 43 could not be recorded - it runs unrecorded: the disk is full", error);
    // The old capsule goes only after the new one is complete - and this one never was.
    Assert.Equal(42, CapsuleReader.ReadLabel(CapsuleDir).RunId);
    Assert.Single(CapsuleReader.ReadRecords(CapsuleDir));
    Assert.Equal(new[] { "capsule" }, Array.ConvertAll(Directory.GetFileSystemEntries(_capsule.Home), e => Path.GetFileName(e)!));
  }

  [Fact]
  public void ARoundWithNoRunId_IsNotRecorded_AndSaysSo()
  {
    Assert.Null(Capsule.Begin(Request(recording: true, runId: 0)));

    Assert.Single(_capsule.Errors);
    Assert.Equal(0, _capsule.Backups);
    Assert.False(Directory.Exists(CapsuleDir));
  }

  [Fact]
  public void AnAppendThatCannotWrite_ReachesTheLog_DoesNotThrow_AndTheStreamTakesNoMore()
  {
    using var capsule = Capsule.Begin(Request(recording: true))!;

    Assert.False(capsule.Append("network", "reply", new Unwritable()));
    Assert.False(capsule.Append("network", "reply", new { fine = true }));

    var error = Assert.Single(_capsule.Errors);
    Assert.StartsWith("[Capsule]", error);
    // What was written before the fault stands; nothing after it was taken.
    Assert.Equal("round-start", Assert.Single(CapsuleReader.ReadRecords(CapsuleDir)).Kind);
  }

  /// <summary>A payload whose serialization throws - the stream's write failing mid-record.</summary>
  private sealed class Unwritable
  {
    public int Value => throw new IOException("the write failed");
  }

  private static string[] Names(string dir)
  {
    var names = Array.ConvertAll(Directory.GetFiles(dir), f => Path.GetFileName(f)!);
    Array.Sort(names, StringComparer.Ordinal);
    return names;
  }
}
