#if DEBUG
using System;
using System.Collections.Generic;
using System.Text.Json;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// ONE ROUND, REPLAYED: a recorded capsule read back whole, and the one
/// position every replay door answers from. The position is a record of the stream, from the
/// first (the Round's start) on: the clock reads that record's time, the Viewer answers the
/// latest state recorded by the position's moment (see <see cref="Horizon"/>), and
/// the doors that answer by order (the Actor, the dice, the network) take the next recorded
/// answer they have not taken yet. Moving the position is the replay's only motion; nothing
/// else moves the clock, so a replay is deterministic on its capsule.
///
/// <para><b>A question the capsule never saw stops the replay</b>: the door throws a
/// <see cref="ReplayGapException"/> naming the door, the question, and the Round time, and the
/// session keeps it as <see cref="Stopped"/>, so a stop thrown on a worker thread (such as a
/// Universalis fetch) is not lost. A door never guesses.</para>
///
/// <para>Debug-only: Release builds contain no replay support. Dalamud-free and linked into the
/// tests; the plugin opens one from <see cref="ReplaySwitch"/>.</para>
/// </summary>
internal sealed class ReplaySession
{
  private readonly object _gate = new();
  private readonly bool[] _taken;
  private readonly int[] _horizon;
  private readonly int _horizonBeforeStream;
  private readonly List<string> _divergences = [];
  private readonly List<(int At, DataCenterRecord.Answer Answer)> _dataCenters = [];
  private int _at;
  private ReplayGapException? _stopped;

  internal ReplaySession(string folder, CapsuleLabel label, IReadOnlyList<CapsuleRecord> records)
  {
    Folder = folder;
    Label = label;
    Records = records;
    _taken = new bool[records.Count];
    _horizon = new int[records.Count];
    for (var i = 0; i < records.Count; i++) _horizon[i] = HorizonFrom(records, i);
    _horizonBeforeStream = HorizonFrom(records, -1);
    for (var i = 0; i < records.Count; i++)
      if (DataCenterRecord.Is(records[i]))
        _dataCenters.Add((i, Payload<DataCenterRecord.Answer>(records[i])));
    // A replay begins on the Round's first record (the capsule's own round-start, written at the
    // begin), so the plugin's startup reads the Round as it began, never an empty game.
    _at = records.Count > 0 ? 0 : -1;
    Clock = new ReplayClock(this);
    Game = new ReplayGame(this);
    Actor = new ReplayActor(this);
    Dice = new ReplayDice(this);
    Network = new ReplayNetwork(this);
  }

  /// <summary>Reads the capsule in <paramref name="folder"/> through the one reader (it refuses another stream format).</summary>
  internal static ReplaySession Open(string folder)
    => new(folder, CapsuleReader.ReadLabel(folder), CapsuleReader.ReadRecords(folder));

  /// <summary>The capsule folder this replay reads.</summary>
  internal string Folder { get; }

  /// <summary>The capsule's label: its Round, its start times, the build that recorded it.</summary>
  internal CapsuleLabel Label { get; }

  /// <summary>Every record of the stream, in stream order.</summary>
  internal IReadOnlyList<CapsuleRecord> Records { get; }

  /// <summary>The one clock's twin: the Round's time at the position.</summary>
  internal ReplayClock Clock { get; }

  /// <summary>
  /// The waits asked of the replay's clock: each completes when a step moves the
  /// Round's steady milliseconds past its due, inside <see cref="Step"/>, on the stepping thread.
  /// </summary>
  internal ClockWaits Waits { get; } = new();

  /// <summary>The Viewer's twin: the recorded game state by moment.</summary>
  internal ReplayGame Game { get; }

  /// <summary>The Actor's twin: each act answered as recorded, in order.</summary>
  internal ReplayActor Actor { get; }

  /// <summary>The dice's twin: the recorded rolls, in order.</summary>
  internal ReplayDice Dice { get; }

  /// <summary>The network's twin: the recorded replies, by url, at once.</summary>
  internal ReplayNetwork Network { get; }

  /// <summary>The index of the record the replay stands on: 0 (the Round's start) when it opens; -1 only for an empty stream.</summary>
  internal int At
  {
    get { lock (_gate) return _at; }
  }

  /// <summary>
  /// The last record that still belongs to the position's moment: every answer recorded after the
  /// position, up to the next record that is a moment of its own. An answer (a Viewer state, a roll,
  /// a reply, the Actor's busy flag) is written AFTER the code asked for it, so the reads the Round
  /// made while handling one record (the board feed reading the proxy and the roster as it takes an
  /// offerings page) are recorded just after it. A moment is any other record: a board record, an
  /// act, a pricing pass, a choice, a completion, the capsule's own. A second change of a domain
  /// ends the moment just before it (see <see cref="HorizonFrom"/>): it was read
  /// on a later frame.
  /// </summary>
  internal int Horizon
  {
    get { lock (_gate) return _at >= 0 ? _horizon[_at] : _horizonBeforeStream; }
  }

  /// <summary>The record the replay stands on, or null before the stream.</summary>
  internal CapsuleRecord? Current
  {
    get { lock (_gate) return _at >= 0 ? Records[_at] : null; }
  }

  /// <summary>The Round's wall time at the position (unix ms): the record's, or the label's start before the stream.</summary>
  internal long UtcMs
  {
    get { lock (_gate) return _at >= 0 ? Records[_at].UtcMs : Label.BeganUtcMs; }
  }

  /// <summary>The Round's steady milliseconds at the position: the record's, or the label's start before the stream.</summary>
  internal long Ms
  {
    get { lock (_gate) return _at >= 0 ? Records[_at].Ms : Label.BeganMs; }
  }

  /// <summary>
  /// The data center community history asks about, as the Round's begin resolved it: the latest
  /// <see cref="DataCenterRecord"/> answer at or before the horizon that resolved something (a
  /// name or a refusal), as written - so a replay standing on <c>round-start</c> already has it,
  /// and one past a reload has the reloaded begin's. A begin that resolved none (for instance, no
  /// player loaded yet on restore) never overrides an earlier begin's answer; when only empty
  /// answers exist, returns the latest empty one. Null for a capsule without that record: the
  /// caller falls back to today's game files and logs the fallback (<see cref="ReplayDataCenter"/>).
  /// </summary>
  internal DataCenterRecord.Answer? DataCenter
  {
    get
    {
      var horizon = Horizon;
      DataCenterRecord.Answer? resolved = null;
      DataCenterRecord.Answer? empty = null;
      foreach (var (at, answer) in _dataCenters)
      {
        if (at > horizon) break;
        if (answer is { Name: null, Refusal: null }) empty = answer;
        else resolved = answer;
      }
      return resolved ?? empty;
    }
  }

  /// <summary>The first stop a door raised, or null while the replay can go on.</summary>
  internal ReplayGapException? Stopped
  {
    get { lock (_gate) return _stopped; }
  }

  /// <summary>
  /// What the replay did differently from the Round without stopping: an act asked with other
  /// arguments than recorded, a roll asked in another shape, a recorded answer passed without
  /// being taken. Each names its record. Read whole; it only grows.
  /// </summary>
  internal IReadOnlyList<string> Divergences
  {
    get { lock (_gate) return _divergences.ToArray(); }
  }

  /// <summary>
  /// Steps onto the next record: the clock and the Viewer move to it, and a recorded session
  /// event (logout, territory change) is raised. False at the end of the stream, or once the
  /// replay has stopped.
  /// </summary>
  internal bool Step()
  {
    CapsuleRecord record;
    lock (_gate)
    {
      if (_stopped is not null || _at + 1 >= Records.Count) return false;
      _at++;
      record = Records[_at];
    }
    if (record.Door == RecordingGame.Door) Game.Passed(record);
    // The clock moved: every wait it now passes completes, here, before the step's own work.
    Waits.Due(record.Ms);
    return true;
  }

  /// <summary>Steps until the replay stands on the record numbered <paramref name="seq"/> (or the stream ends).</summary>
  internal void MoveTo(long seq)
  {
    while (Current is not { } current || current.Seq < seq)
      if (!Step()) return;
  }

  /// <summary>
  /// The first record after the position that <paramref name="match"/> accepts and nobody has
  /// taken yet; null when none. A step that took records ahead of the position (an act its own
  /// choice asked) has already shown them, so they are passed over.
  /// </summary>
  internal CapsuleRecord? NextUntaken(Func<CapsuleRecord, bool> match)
  {
    lock (_gate)
    {
      for (var i = _at + 1; i < Records.Count; i++)
        if (!_taken[i] && match(Records[i])) return Records[i];
      return null;
    }
  }

  /// <summary>
  /// Takes the next recorded answer of <paramref name="door"/> that <paramref name="match"/>
  /// accepts and nobody has taken, at or after the position (answers can be asked ahead of
  /// the record that carries them: the record is written after the inner door answered).
  /// None left stops the replay, naming <paramref name="question"/>.
  /// </summary>
  internal CapsuleRecord Take(string door, Func<CapsuleRecord, bool> match, string question, bool lookBack = false)
  {
    lock (_gate)
    {
      for (var i = Math.Max(_at, 0); i < Records.Count; i++)
      {
        var r = Records[i];
        if (_taken[i] || r.Door != door || !match(r)) continue;
        _taken[i] = true;
        return r;
      }
      // An answer the Round got before the position and nobody has taken: the replay asked the
      // same question later than the Round did (such as network requests whose asks follow what
      // windows drew, which the capsule does not record frame by frame).
      if (lookBack)
        for (var i = Math.Min(_at, Records.Count - 1); i >= 0; i--)
        {
          var r = Records[i];
          if (_taken[i] || r.Door != door || !match(r)) continue;
          _taken[i] = true;
          return r;
        }
    }
    throw Stop(door, question);
  }

  /// <summary>
  /// The recorded answers of <paramref name="door"/> the replay has stepped past without any
  /// code asking for them: the Round asked, the replayed code did not. A replay that runs only
  /// part of the Round (the pricing check decides, it never applies) reads only the doors it ran.
  /// </summary>
  internal IReadOnlyList<CapsuleRecord> Unasked(string door)
  {
    lock (_gate)
    {
      var unasked = new List<CapsuleRecord>();
      for (var i = 0; i <= _at; i++)
        if (!_taken[i] && Records[i].Door == door && HandedOutOnce(Records[i])) unasked.Add(Records[i]);
      return unasked;
    }
  }

  /// <summary>Names a difference that does not stop the replay.</summary>
  internal void Diverged(string what)
  {
    lock (_gate) _divergences.Add(what);
  }

  /// <summary>Builds the stop for <paramref name="door"/> asked <paramref name="question"/> at the position, and keeps the first.</summary>
  internal ReplayGapException Stop(string door, string question)
  {
    lock (_gate)
    {
      var seq = _at >= 0 ? Records[_at].Seq : 0;
      var gap = new ReplayGapException(door, question, RoundTime(_at >= 0 ? Records[_at].UtcMs : Label.BeganUtcMs), seq);
      _stopped ??= gap;
      return gap;
    }
  }

  /// <summary>A record's payload read back as <typeparamref name="T"/> through the capsule's one serializer.</summary>
  internal static T Payload<T>(CapsuleRecord record) => record.Payload.Deserialize<T>(CapsuleWrites.Json)!;

  /// <summary>A Round time in the stop's words: UTC, to the millisecond.</summary>
  internal static string RoundTime(long utcMs)
    => DateTimeOffset.FromUnixTimeMilliseconds(utcMs).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff") + " UTC";

  /// <summary>
  /// The last record that belongs to the moment of the record at <paramref name="at"/> (-1: before
  /// the stream): the answers that follow it, up to the next moment, up to the first state of a
  /// domain already answered since <paramref name="at"/>, or up to a read asked more than
  /// <see cref="SameHandlingMs"/> after the one before it, whichever comes first. A domain is
  /// recorded only when it changes, and one handling reads each domain once per frame; a second
  /// change of the same domain belongs to a later frame, so it and what follows are excluded from
  /// this moment (for example, a teleport spans multiple frames of reads without an intervening
  /// moment; without this cut, the Viewer would answer the arrival state on the cast frame).
  /// </summary>
  private static int HorizonFrom(IReadOnlyList<CapsuleRecord> records, int at)
  {
    var seen = new HashSet<string>();
    if (at >= 0 && ReadsByState(records[at])) seen.Add(records[at].Kind);
    var horizon = at;
    for (var j = at + 1; j < records.Count && IsAnswer(records[j]); j++)
    {
      if (ReadsByState(records[j]) && !seen.Add(records[j].Kind)) break;
      if (j > 0 && records[j].Ms - records[j - 1].Ms > SameHandlingMs) break;
      horizon = j;
    }
    return horizon;
  }

  /// <summary>
  /// Maximum gap in milliseconds between two reads belonging to one handling frame; reads further
  /// apart than this belong to a later frame.
  /// </summary>
  private const long SameHandlingMs = 100;

  /// <summary>A record the doors answer from by state, up to the horizon (a Viewer domain, the Actor's busy), keyed by its kind.</summary>
  private static bool ReadsByState(CapsuleRecord r)
    => r.Door == RecordingGame.Door || (r.Door == RecordingActor.Door && r.Kind == RecordingActor.BusyKind);

  /// <summary>
  /// An answer: a record of what a door answered when asked, written after the asking - a Viewer
  /// state, a roll, a network reply, the Actor's busy flag, the begin's resolved data center.
  /// Everything else is a moment (see <see cref="Horizon"/>).
  /// </summary>
  private static bool IsAnswer(CapsuleRecord r)
    => r.Door is RecordingGame.Door or RecordingDice.Door or RecordingNetwork.Door
       || (r.Door == RecordingActor.Door && r.Kind == RecordingActor.BusyKind)
       || DataCenterRecord.Is(r);

  /// <summary>A record a door hands out by order and only once (see <see cref="Take"/>): an act of the Actor, a roll, a reply.</summary>
  private static bool HandedOutOnce(CapsuleRecord r)
    => r.Door is RecordingActor.Door or RecordingDice.Door or RecordingNetwork.Door
       && r.Kind != RecordingActor.BusyKind;
}

/// <summary>
/// The replay stopped: the code asked a door something the capsule never recorded. Names the
/// door, the question and the Round time, so the gap is a plain sentence, never a guess.
/// </summary>
internal sealed class ReplayGapException(string door, string question, string roundTime, long seq)
  : Exception($"The replay stopped at Round time {roundTime} (record {seq}): the {door} door was asked {question}, which the capsule never recorded.")
{
  internal string Door { get; } = door;
  internal string Question { get; } = question;
  internal string RoundTime { get; } = roundTime;
  internal long Seq { get; } = seq;
}
#endif
