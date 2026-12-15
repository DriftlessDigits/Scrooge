using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scrooge.Recording;

/// <summary>
/// The capsule's voice: an Info line at a begin (what the book copy cost) and at a close
/// (what the stream came to), a Warning for a torn record cut on continuation, and every
/// fault. Handed in, never reached for, so the capsule links into the tests; live it is the
/// plugin log (<c>RoundRecorder</c>).
/// </summary>
internal sealed record CapsuleLog(Action<string> Info, Action<string> Warning, Action<Exception, string> Error)
{
  /// <summary>Says nothing - the default when no log is handed in.</summary>
  internal static readonly CapsuleLog Silent = new(_ => { }, _ => { }, (_, _) => { });
}

/// <summary>What began the Round a capsule records - the first fact of its <c>round-start</c> record.</summary>
internal enum RoundStartedBy
{
  /// <summary>The player's Start Round press (<see cref="PlayerChoice.StartRound"/>).</summary>
  Press,

  /// <summary>A Round restored after a reload, with no capsule of its own standing to continue.</summary>
  Restore,
}

/// <summary>
/// Everything a capsule's begin is handed: whether the player records Rounds, where the
/// book lives (<paramref name="Home"/>, the folder the capsule sits in), the Round's run id
/// and the clock it is stamped by, the book backup (handed the path to write the copy to),
/// the settings and the label's two outside facts, and how the Round began. The settings
/// and the game version are asked for only once recording is known to be on, so off reads
/// and serializes nothing.
/// </summary>
/// <param name="Recording">The player's recording setting. Off, the begin touches nothing.</param>
/// <param name="Home">The folder beside the book; the capsule is <see cref="Capsule.FolderName"/> inside it.</param>
/// <param name="RunId">The Round's banked run id (<c>round_runs.id</c>): the capsule's identity.</param>
/// <param name="Clock">The one clock, as the Round reads it. Every record is stamped by it.</param>
/// <param name="BackUpBook">Writes a copy of the book to the path it is handed (live, <see cref="BookCopy.Backup"/>).</param>
/// <param name="Settings">The live settings, serialized the way Dalamud saves them.</param>
/// <param name="GameVersion">The installed game's version.</param>
/// <param name="RunLog">
/// The run log's text as Copy All pastes it (live, the Ledger's <c>CopyAllText</c>), written
/// as <c>run-log.txt</c> at every stage completion and at the end. Asked for only while the
/// capsule is open.
/// </param>
/// <param name="Build">The plugin's build stamp line.</param>
/// <param name="StartedBy">What began the Round: the press, or a restore. Rides the <c>round-start</c> record.</param>
/// <param name="Mode">Which Round launch mode began (<see cref="RoundMode.FullRound"/> or <see cref="RoundMode.RepriceListings"/>).</param>
/// <param name="Log">Where the Info and Warning lines and the faults go; silent when null.</param>
internal sealed record CapsuleRequest(
  bool Recording,
  string Home,
  long RunId,
  IClock Clock,
  Action<string> BackUpBook,
  Func<string> Settings,
  Func<string> GameVersion,
  Func<string> RunLog,
  string Build,
  RoundStartedBy StartedBy,
  RoundMode Mode = RoundMode.FullRound,
  CapsuleLog? Log = null);

/// <summary>
/// The capsule's label (<c>label.json</c>): what a replay needs to know before it reads a
/// record - the stream's format, the book copy's schema, the game and the build that
/// recorded it, the Round's run id and when the capsule began, in both clock readings.
/// </summary>
/// <param name="StreamFormat">The record stream's format version (<see cref="Capsule.StreamFormat"/>).</param>
/// <param name="BookSchemaVersion">The book copy's <c>PRAGMA user_version</c>.</param>
/// <param name="GameVersion">The installed game's version.</param>
/// <param name="Build">The plugin's build stamp line.</param>
/// <param name="RunId">The Round's run id.</param>
/// <param name="BeganUtcMs">The clock's wall time at the begin, unix milliseconds.</param>
/// <param name="BeganMs">The clock's steady millisecond count at the begin.</param>
internal sealed record CapsuleLabel(
  [property: JsonPropertyName("streamFormat")] int StreamFormat,
  [property: JsonPropertyName("bookSchemaVersion")] long BookSchemaVersion,
  [property: JsonPropertyName("gameVersion")] string GameVersion,
  [property: JsonPropertyName("build")] string Build,
  [property: JsonPropertyName("runId")] long RunId,
  [property: JsonPropertyName("beganUtcMs")] long BeganUtcMs,
  [property: JsonPropertyName("beganMs")] long BeganMs);

/// <summary>
/// ONE ROUND'S CAPSULE: a folder beside the book holding a copy of the opening book
/// (<c>book.db</c>, an SQLite online backup - a file copy misses the WAL), the settings
/// (<c>settings.json</c>), the label (<c>label.json</c>, <see cref="CapsuleLabel"/>), one
/// append-only record stream (<c>stream.jsonl</c>), and the Round outputs - the run log as
/// Copy All pastes it (<c>run-log.txt</c>, rewritten at every stage completion and at the end)
/// and the book as the Round left it (<c>book-after.db</c>, the same online backup, at the end
/// only) - so the Round can be replayed out of game.
///
/// <para><b>The stream</b>: one JSON object per line, each an envelope - <c>seq</c> (1, 2, 3...
/// in write order), <c>utcMs</c> (the clock's wall time, unix milliseconds), <c>ms</c> (its
/// steady count), <c>door</c>, <c>kind</c> and <c>payload</c>, every payload written by the
/// capsule's one serializer (<see cref="CapsuleWrites.Json"/>: enums as their names). Every
/// record is flushed as it is written, so a crash leaves every record written so far; <see cref="Append"/> is safe from
/// any thread (records arrive from tasks and network threads).</para>
///
/// <para><b>Begin</b> (<see cref="Begin"/>): off, it touches nothing and answers null. On,
/// a Round whose run id matches the standing capsule's label CONTINUES it (a restore after a
/// reload: the stream reopens for append and takes a <c>reloaded</c> marker); any other
/// Round gets a fresh capsule, written whole into <c>capsule.new</c> and then swapped in - the
/// old folder goes only after the new one is complete. So only one capsule ever stands. A
/// fresh capsule's first record is <c>round-start</c>: <c>{runId, startedBy, mode}</c> -
/// what began the Round and which Round launch mode started.</para>
///
/// <para><b>The settings</b> are copied whole at a fresh begin (<c>settings.json</c>) and
/// recorded again (<see cref="RecordSettings"/>, a <c>settings</c> record) whenever a save
/// while the capsule is open changes them.</para>
///
/// <para><b>A torn record</b> - the last line of a stream a crash cut short mid-write - is
/// cut on continuation only, with a Warning naming its bytes; anywhere else a line that is
/// not a record fails loud (<see cref="CapsuleReader"/>).</para>
///
/// <para><b>The end</b> (<see cref="End"/>) writes, in order, <c>run-log.txt</c>,
/// <c>book-after.db</c> and <c>round-end</c>, then closes. A close with no end (the plugin's
/// dispose) writes neither file anew: the last completion's run log stands, and there is no
/// book after it.</para>
///
/// <para><b>The measure</b>: an end or a close logs one Info line - the records in the
/// stream, its bytes, the capsule's bytes, and how long the Round ran; an end's also names
/// what the book after it cost.</para>
///
/// <para><b>Faults never stop the Round</b>: a begin or an append that cannot write says so
/// through the <see cref="CapsuleLog"/> it was handed and the Round carries on unrecorded -
/// the begin answers null, a failed append closes the stream and every later one is refused.
/// Recording never changes what the Round decides.</para>
///
/// <para>Dalamud-free and linked into the tests; it takes the clock, never the plugin's.</para>
/// </summary>
internal sealed class Capsule : IDisposable
{
  /// <summary>The capsule's folder, beside the book.</summary>
  internal const string FolderName = "capsule";

  /// <summary>The book's copy.</summary>
  internal const string BookFile = "book.db";

  /// <summary>The settings, as Dalamud saves them.</summary>
  internal const string SettingsFile = "settings.json";

  /// <summary>The label.</summary>
  internal const string LabelFile = "label.json";

  /// <summary>The record stream.</summary>
  internal const string StreamFile = "stream.jsonl";

  /// <summary>The run log as Copy All pastes it: rewritten whole at every stage completion and at the end.</summary>
  internal const string RunLogFile = "run-log.txt";

  /// <summary>The book as the Round left it: the same online backup as <see cref="BookFile"/>, at the end only.</summary>
  internal const string BookAfterFile = "book-after.db";

  /// <summary>The record stream's format version; a reader refuses a capsule it does not know.</summary>
  internal const int StreamFormat = 1;

  /// <summary>The door the capsule's own records come through.</summary>
  internal const string CapsuleDoor = "capsule";

  /// <summary>The first record of a fresh capsule: <c>{runId, startedBy, mode}</c>.</summary>
  internal const string RoundStartKind = "round-start";

  /// <summary>The record a continued capsule takes when its Round comes back after a reload: <c>{runId, tornBytesCut}</c>.</summary>
  internal const string ReloadedKind = "reloaded";

  /// <summary>The last record of a capsule whose Round ended, so its stream says it ended rather than stopped.</summary>
  internal const string RoundEndKind = "round-end";

  /// <summary>The settings, recorded again after a save changed them (the payload is the settings whole).</summary>
  internal const string SettingsKind = "settings";

  private const string StagingSuffix = ".new";
  private const string RetiredSuffix = ".old";

  /// <summary>The label's serializer: the capsule's one serializer (<see cref="CapsuleWrites.Json"/>), indented.</summary>
  private static readonly JsonSerializerOptions LabelJson = new(CapsuleWrites.Json) { WriteIndented = true };

  /// <summary>How <c>run-log.txt</c> is written: UTF-8 with no byte-order mark, the bytes of the text Copy All pastes.</summary>
  private static readonly UTF8Encoding RunLogEncoding = new(encoderShouldEmitUTF8Identifier: false);

  private readonly object _gate = new();
  private readonly IClock _clock;
  private readonly CapsuleLog _log;
  private readonly long _beganUtcMs;
  private readonly Action<string> _backUpBook;
  private readonly Func<string> _runLog;
  private FileStream? _stream;
  private long _nextSeq;

  /// <summary>The settings as the capsule last recorded them, in the stream's own compact form.</summary>
  private string _lastSettings;

  private Capsule(string folder, CapsuleRequest request, CapsuleLog log, long nextSeq, long beganUtcMs, string lastSettings)
  {
    Folder = folder;
    RunId = request.RunId;
    _clock = request.Clock;
    _log = log;
    _backUpBook = request.BackUpBook;
    _runLog = request.RunLog;
    _nextSeq = nextSeq;
    _beganUtcMs = beganUtcMs;
    _lastSettings = lastSettings;
  }

  /// <summary>The capsule's folder.</summary>
  internal string Folder { get; private set; }

  /// <summary>The run id of the Round it records.</summary>
  internal long RunId { get; }

  /// <summary>The capsule folder inside <paramref name="home"/>.</summary>
  internal static string FolderIn(string home) => Path.Combine(home, FolderName);

  /// <summary>The one sentence for a Round whose capsule could not be begun (the capsule's own catch, and the recorder's around it).</summary>
  internal static string Unrecorded(long runId, Exception error)
    => $"[Capsule] Round {runId} could not be recorded - it runs unrecorded: {error.Message}";

  /// <summary>
  /// Begins the Round's capsule: null when recording is off (nothing touched, nothing read)
  /// or when the capsule cannot be written (the fault is logged and the Round runs
  /// unrecorded); otherwise the open capsule, fresh or continued (see the class summary).
  /// </summary>
  internal static Capsule? Begin(CapsuleRequest request)
  {
    if (!request.Recording) return null;
    var log = request.Log ?? CapsuleLog.Silent;

    try
    {
      if (request.RunId <= 0)
        throw new InvalidOperationException(
          "the Round has no run id (its banked run did not open), so its capsule could not be told from another Round's");
      return StandingRunId(request, log) == request.RunId
        ? Continue(request, log)
        : Fresh(request, log);
    }
    catch (Exception ex)
    {
      log.Error(ex, Unrecorded(request.RunId, ex));
      return null;
    }
  }

  /// <summary>
  /// The run id on the standing capsule's label, or null when no capsule stands. A label that
  /// cannot be read is said out loud and answers null: that capsule cannot be continued, and
  /// the fresh one replaces it.
  /// </summary>
  private static long? StandingRunId(CapsuleRequest request, CapsuleLog log)
  {
    var folder = FolderIn(request.Home);
    if (!File.Exists(Path.Combine(folder, LabelFile))) return null;
    try
    {
      return CapsuleReader.ReadLabel(folder).RunId;
    }
    catch (Exception ex)
    {
      log.Error(ex, $"[Capsule] The standing capsule's label could not be read ({ex.Message}) - Round {request.RunId} replaces it");
      return null;
    }
  }

  /// <summary>
  /// Reopens the standing capsule of the same Round, after a reload: every record kept, the
  /// sequence carried on from the last one, and a <c>reloaded</c> marker written
  /// (<c>{runId, tornBytesCut}</c>). The book, <c>settings.json</c> and the label stay as the
  /// begin wrote them; settings that differ from the last the capsule recorded are recorded
  /// after the marker, as a save would have.
  ///
  /// <para>A crash mid-write can leave the stream's last line torn. That one line is cut
  /// (<c>tornBytesCut</c> its length, said at Warning) and the Round goes on recording; a bad
  /// line anywhere before it still fails the continuation, and the Round runs unrecorded.</para>
  /// </summary>
  private static Capsule Continue(CapsuleRequest request, CapsuleLog log)
  {
    var folder = FolderIn(request.Home);
    var read = CapsuleReader.ReadForContinuation(folder);
    if (read.TornBytes > 0)
    {
      using (var file = new FileStream(Path.Combine(folder, StreamFile), FileMode.Open, FileAccess.Write, FileShare.Read))
        file.SetLength(read.KeptBytes);
      log.Warning($"[Capsule] Round {request.RunId}'s stream ended in a torn record ({read.TornBytes} bytes, "
        + "a write the crash cut short) - it was cut, and recording continues");
    }

    var kept = read.Records;
    var lastSettings = kept.LastOrDefault(r => r.Door == CapsuleDoor && r.Kind == SettingsKind)?.Payload.GetRawText()
      ?? Compact(File.ReadAllText(Path.Combine(folder, SettingsFile))).Text;
    var capsule = new Capsule(folder, request, log,
      nextSeq: kept.Count == 0 ? 1 : kept[^1].Seq + 1,
      beganUtcMs: CapsuleReader.ReadLabel(folder).BeganUtcMs,
      lastSettings: lastSettings);
    capsule.OpenStream();
    try
    {
      capsule.Write(CapsuleDoor, ReloadedKind, new { runId = request.RunId, tornBytesCut = read.TornBytes });
      capsule.WriteSettingsIfChanged(request.Settings());
    }
    catch
    {
      capsule.CloseStream();
      throw;
    }
    log.Info($"[Capsule] Recording Round {request.RunId} again after a reload: {kept.Count} records kept");
    return capsule;
  }

  /// <summary>Writes a fresh capsule into the staging folder, swaps it in, and reopens its stream there.</summary>
  private static Capsule Fresh(CapsuleRequest request, CapsuleLog log)
  {
    var final = FolderIn(request.Home);
    var staging = final + StagingSuffix;
    var retired = final + RetiredSuffix;
    // Leftover .new or .old folders indicate an interrupted swap; neither is a valid capsule.
    DeleteFolder(staging);
    DeleteFolder(retired);
    Directory.CreateDirectory(staging);

    try
    {
      var clock = request.Clock;
      var began = clock.UtcNow.ToUnixTimeMilliseconds();
      var beganMs = clock.NowMs;

      var book = Path.Combine(staging, BookFile);
      var copyStartMs = clock.NowMs;
      request.BackUpBook(book);
      var copyMs = clock.NowMs - copyStartMs;
      if (!File.Exists(book))
        throw new InvalidOperationException("the book backup wrote no file");

      var settings = request.Settings();
      File.WriteAllText(Path.Combine(staging, SettingsFile), settings);
      var label = new CapsuleLabel(StreamFormat, BookCopy.SchemaVersion(book), request.GameVersion(),
        request.Build, request.RunId, began, beganMs);
      File.WriteAllText(Path.Combine(staging, LabelFile), JsonSerializer.Serialize(label, LabelJson));

      // The first record is written before the swap, so the capsule swapped in is complete;
      // the stream closes for the move (an open file pins its folder) and reopens after.
      var capsule = new Capsule(staging, request, log, nextSeq: 1, beganUtcMs: began,
        lastSettings: Compact(settings).Text);
      capsule.OpenStream();
      capsule.Write(CapsuleDoor, RoundStartKind, new
      {
        runId = request.RunId,
        startedBy = request.StartedBy,
        mode = request.Mode,
      });
      capsule.CloseStream();

      if (Directory.Exists(final)) Directory.Move(final, retired);
      Directory.Move(staging, final);
      DeleteFolder(retired);

      capsule.Folder = final;
      capsule.OpenStream();
      log.Info($"[Capsule] Recording Round {request.RunId}: the book copied in {copyMs} ms, "
        + $"the capsule is {FolderBytes(final)} bytes");
      return capsule;
    }
    catch
    {
      try { DeleteFolder(staging); } catch { /* the failure that matters is the one on its way out */ }
      throw;
    }
  }

  /// <summary>
  /// Appends one record (see the class summary for the envelope). Answers whether it was
  /// written: a closed capsule takes none, and a write that fails is logged once, closes the
  /// stream, and refuses every record after it - the Round carries on unrecorded.
  /// </summary>
  internal bool Append(string door, string kind, object? payload)
  {
    lock (_gate)
    {
      if (_stream is null) return false;
      try
      {
        Write(door, kind, payload);
        return true;
      }
      catch (Exception ex)
      {
        Stop(ex, door, kind);
        return false;
      }
    }
  }

  /// <summary>Whether the stream still takes records: false once closed or stopped by a fault.</summary>
  internal bool IsOpen
  {
    get
    {
      lock (_gate) return _stream is not null;
    }
  }

  /// <summary>
  /// A record that could not be made before it reached <see cref="Append"/> (a door's payload
  /// that would not serialize, a sink that threw): the same fault path as a failed append -
  /// logged once, the stream closed, every later record refused. A capsule already closed
  /// takes no report.
  /// </summary>
  internal void Refuse(Exception error, string door, string kind)
  {
    lock (_gate)
    {
      if (_stream is null) return;
      Stop(error, door, kind);
    }
  }

  /// <summary>Logs the fault and closes the stream for good. Callers hold the gate.</summary>
  private void Stop(Exception error, string door, string kind)
  {
    _log.Error(error, $"[Capsule] Round {RunId}'s stream stopped taking records ({kind} from {door}): "
      + $"{error.Message} - the Round carries on unrecorded");
    try { _stream?.Dispose(); } catch { /* already reported */ }
    _stream = null;
  }

  /// <summary>
  /// The settings were saved while this capsule is open: records them (<c>settings</c>, the
  /// settings whole as the payload) when they differ from the last the capsule recorded - its
  /// <c>settings.json</c>, or the last <c>settings</c> record - and answers whether it did. The
  /// change-only rule the Viewer keeps: a save that changed nothing writes nothing. A closed
  /// capsule takes none; settings that cannot be read or written are the fault path, as a
  /// failed append. Never throws.
  /// </summary>
  internal bool RecordSettings(string settingsJson)
  {
    lock (_gate)
    {
      if (_stream is null) return false;
      try
      {
        return WriteSettingsIfChanged(settingsJson);
      }
      catch (Exception ex)
      {
        Stop(ex, CapsuleDoor, SettingsKind);
        return false;
      }
    }
  }

  /// <summary>
  /// Writes a <c>settings</c> record when <paramref name="settingsJson"/> differs from the last
  /// recorded, and answers whether it did; throws on any failure. Callers hold the gate or own
  /// the capsule alone.
  /// </summary>
  private bool WriteSettingsIfChanged(string settingsJson)
  {
    var (element, text) = Compact(settingsJson);
    if (text == _lastSettings) return false;
    Write(CapsuleDoor, SettingsKind, element);
    _lastSettings = text;
    return true;
  }

  /// <summary>
  /// Settings text as the stream holds it: parsed, and written back compact by the capsule's
  /// serializer - the very text a <c>settings</c> record's payload is, so the last record's
  /// raw payload and a new save compare as text.
  /// </summary>
  private static (JsonElement Element, string Text) Compact(string settingsJson)
  {
    using var doc = JsonDocument.Parse(settingsJson);
    var element = doc.RootElement.Clone();
    return (element, JsonSerializer.Serialize(element, CapsuleWrites.Json));
  }

  /// <summary>
  /// A stage completed (live, the last listener on the completion hub, so the conductor's own
  /// reaction - the rail's tick, a halt, a stage note - is already in the log): writes the run
  /// log as it stands to <c>run-log.txt</c>, replacing the last whole, and answers whether it
  /// did. A closed capsule takes none and asks for nothing. A run log that cannot be built or
  /// written is said at Error and stops nothing - the stream stays open. Never throws.
  /// </summary>
  internal bool RecordRunLog()
  {
    lock (_gate)
    {
      return _stream is not null && WriteRunLog();
    }
  }

  /// <summary>
  /// The Round ended: writes, in order, the run log (<c>run-log.txt</c>), the book as the Round
  /// left it (<c>book-after.db</c>, the request's book backup - the same online backup as the
  /// begin's copy) and the <c>round-end</c> record (<c>{runId}</c>), then closes the stream, so
  /// the stream says the Round ended rather than stopped, and logs what it came to (the measure,
  /// see <see cref="Close"/>, with what the book after it cost). A capsule already closed takes
  /// no end. A run log or a book copy that fails is said at Error and the end goes on -
  /// <c>round-end</c> is still written (a missing file is visible, a hole in the stream is not);
  /// a round-end that cannot be written is the fault path, as a failed append.
  /// </summary>
  internal void End()
  {
    lock (_gate)
    {
      if (_stream is null) return;
      WriteRunLog();
      var bookAfter = CopyBookAfter();
      try
      {
        Write(CapsuleDoor, RoundEndKind, new { runId = RunId });
      }
      catch (Exception ex)
      {
        Stop(ex, CapsuleDoor, RoundEndKind);
        return;
      }
      CloseStream();
      MeasureEnd(bookAfter);
    }
  }

  /// <summary>What the end's copy of the book cost: its milliseconds on the clock's steady count, and the file's bytes.</summary>
  private readonly record struct BookAfterCopy(long Ms, long Bytes);

  /// <summary>
  /// Writes the run log the request answers to <c>run-log.txt</c> (see <see cref="WriteSwapped"/>).
  /// Answers whether it was written; a failure leaves the last run log written standing. Never
  /// throws. Callers hold the gate.
  /// </summary>
  private bool WriteRunLog() =>
    WriteSwapped(RunLogFile, beside => File.WriteAllText(beside, _runLog(), RunLogEncoding),
      "run log could not be written", "the Round carries on recording, and the last run log written stands");

  /// <summary>
  /// Copies the book as the Round left it to <c>book-after.db</c> through the request's book
  /// backup (see <see cref="WriteSwapped"/>), timed on the clock's steady count as the begin's
  /// copy is. Answers what it cost, or null when it failed, with no file left behind. Never
  /// throws. Callers hold the gate.
  /// </summary>
  private BookAfterCopy? CopyBookAfter()
  {
    long ms = 0;
    var copied = WriteSwapped(BookAfterFile, beside =>
      {
        var startMs = _clock.NowMs;
        _backUpBook(beside);
        ms = _clock.NowMs - startMs;
      },
      "book after the Round could not be copied", $"the capsule ends without {BookAfterFile}");
    return copied ? new BookAfterCopy(ms, new FileInfo(Path.Combine(Folder, BookAfterFile)).Length) : null;
  }

  /// <summary>
  /// THE SWAP: writes one of the capsule's files beside its name (<paramref name="writeBeside"/>
  /// is handed that path), then moves it over the name, so a reader never sees half a file.
  /// Answers whether it landed. A failure - a throw, or a writer that left no file - is said at
  /// Error as "Round N's <paramref name="failed"/> (why) - <paramref name="without"/>", the
  /// half-written file is removed, and nothing throws. Callers hold the gate.
  /// </summary>
  private bool WriteSwapped(string file, Action<string> writeBeside, string failed, string without)
  {
    var path = Path.Combine(Folder, file);
    var beside = path + StagingSuffix;
    try
    {
      DeleteQuietly(beside);
      writeBeside(beside);
      if (!File.Exists(beside))
        throw new InvalidOperationException($"its writer left no {file}");
      File.Move(beside, path, overwrite: true);
      return true;
    }
    catch (Exception ex)
    {
      _log.Error(ex, $"[Capsule] Round {RunId}'s {failed} ({ex.Message}) - {without}");
      DeleteQuietly(beside);
      return false;
    }
  }

  /// <summary>Deletes a half-written file if one is there; a delete that fails changes nothing the caller reports.</summary>
  private static void DeleteQuietly(string path)
  {
    try
    {
      if (File.Exists(path)) File.Delete(path);
    }
    catch
    {
      // The failure that matters has been said; a stray file beside the capsule's is no capsule file.
    }
  }

  /// <summary>
  /// Flushes and closes the stream with no <c>round-end</c> (the plugin's dispose: a restore
  /// continues it), then logs what it came to - one Info line: the records in the stream, the
  /// stream's bytes, the capsule's bytes, and how long the Round has run. Safe to call twice;
  /// a closed capsule takes no records and logs nothing more.
  /// </summary>
  internal void Close()
  {
    lock (_gate)
    {
      if (CloseStream()) Measure("closed with no end (a reload continues it)");
    }
  }

  /// <inheritdoc cref="Close"/>
  public void Dispose() => Close();

  /// <summary>Flushes and closes the stream, saying nothing; answers whether one was open. Callers hold the gate or own the capsule alone.</summary>
  private bool CloseStream()
  {
    if (_stream is null) return false;
    try
    {
      _stream.Flush();
      _stream.Dispose();
    }
    catch (Exception ex)
    {
      _log.Error(ex, $"[Capsule] Round {RunId}'s stream did not close cleanly: {ex.Message}");
    }
    _stream = null;
    return true;
  }

  /// <summary>The end's measure (see <see cref="Measure"/>), closing with what the book after the Round cost, or that its copy failed.</summary>
  private void MeasureEnd(BookAfterCopy? bookAfter) =>
    Measure("ended", bookAfter is { } copy
      ? $", the book after it copied in {copy.Ms} ms ({BookAfterFile} {copy.Bytes} bytes)"
      : $", no {BookAfterFile} (its copy failed)");

  /// <summary>
  /// THE STREAM'S MEASURE, at an end or a close: one Info line naming the records in the
  /// stream, the stream's bytes, the capsule's bytes, and how long the Round ran on the
  /// clock's wall time since the capsule began, then <paramref name="endClause"/> (only the
  /// end's, from <see cref="MeasureEnd"/>) - so a recorded Round says what it cost. A measure
  /// that cannot be read is said at Error and changes nothing.
  /// </summary>
  private void Measure(string how, string endClause = "")
  {
    try
    {
      var streamBytes = new FileInfo(Path.Combine(Folder, StreamFile)).Length;
      var ranSeconds = (_clock.UtcNow.ToUnixTimeMilliseconds() - _beganUtcMs) / 1000;
      var records = _nextSeq - 1;
      _log.Info($"[Capsule] Round {RunId}'s capsule {how}: {records} record{(records == 1 ? "" : "s")}, the stream {streamBytes} bytes, "
        + $"the capsule {FolderBytes(Folder)} bytes, the Round ran {ranSeconds} s{endClause}");
    }
    catch (Exception ex)
    {
      _log.Error(ex, $"[Capsule] Round {RunId}'s capsule could not be measured: {ex.Message}");
    }
  }

  private void OpenStream() =>
    _stream = new FileStream(Path.Combine(Folder, StreamFile), FileMode.Append, FileAccess.Write, FileShare.Read);

  /// <summary>Writes and flushes one envelope line; throws on any failure. Callers hold the gate or own the capsule alone.</summary>
  private void Write(string door, string kind, object? payload)
  {
    var stream = _stream ?? throw new InvalidOperationException("the capsule's stream is closed");
    var buffer = new MemoryStream();
    using (var json = new Utf8JsonWriter(buffer))
    {
      json.WriteStartObject();
      json.WriteNumber("seq", _nextSeq);
      json.WriteNumber("utcMs", _clock.UtcNow.ToUnixTimeMilliseconds());
      json.WriteNumber("ms", _clock.NowMs);
      json.WriteString("door", door);
      json.WriteString("kind", kind);
      json.WritePropertyName("payload");
      if (payload is null) json.WriteNullValue();
      else JsonSerializer.Serialize(json, payload, payload.GetType(), CapsuleWrites.Json);
      json.WriteEndObject();
    }
    buffer.WriteByte((byte)'\n');
    stream.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
    stream.Flush();
    _nextSeq++;
  }

  private static void DeleteFolder(string path)
  {
    if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
  }

  private static long FolderBytes(string path)
  {
    long bytes = 0;
    foreach (var file in Directory.GetFiles(path)) bytes += new FileInfo(file).Length;
    return bytes;
  }
}
