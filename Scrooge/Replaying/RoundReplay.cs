#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// What the stepped replay asks of the plugin it runs in: the Round's own
/// machinery, reached through the plugin's real objects. Live on the Bench it is
/// <c>RoundReplayHost</c>; tests pass a fake host that records calls.
/// </summary>
internal interface IRoundReplayHost
{
  /// <summary>
  /// The Round as its first record stands: the plugin's startup restored it from the capsule's
  /// book and settings, and a Round the player's press began is stood where the press left it
  /// (no restore hold).
  /// </summary>
  void Begin(RoundStartedBy startedBy);

  /// <summary>A recorded board record, fed to the pricing pipeline's real board feed.</summary>
  void Board(CapsuleRecord record);

  /// <summary>A settings save the Round made, replacing the settings.</summary>
  void Settings(CapsuleRecord record);

  /// <summary>
  /// A retainer's sale history as the game handed it over, passed to the
  /// same processing the live hook calls so the Round's last-sale prices update as they do live.
  /// </summary>
  void SaleHistory(SaleHistoryRecorder.HandOff handOff);

  /// <summary>
  /// A recorded pricing pass, decided and carried out by the current code. Returns the pass's
  /// decision lines: its outcome and the formatted sentences shown to the player.
  /// </summary>
  IReadOnlyList<string> Pass(RecordedPass pass);

  /// <summary>The live rows a recorded choice names by key.</summary>
  IChoiceRows Rows { get; }

  /// <summary>
  /// Readies the screen a choice is pressed on, just before the replay's own <see cref="Choose"/>
  /// makes it or as the player's press is heard (<see cref="Pressed"/>, before its apply), and
  /// answers decision lines of its own, said after the choice's line and before the acts its apply
  /// asks, so a press like the Round's says what Step says. A melt's Run sets the preview's checks
  /// to the Run's rows (<see cref="MeltChecks"/>); every other choice answers none and changes nothing.
  /// </summary>
  IReadOnlyList<string> Readying(PlayerChoice choice);

  /// <summary>
  /// Turns the Review view to the row <paramref name="rowKey"/> when paginated, returning the new
  /// page position when the view moved; returns null when no page turn was needed or available
  /// (under single-screen Review, <see cref="RoundReplay.CaseKey"/> returns null so this is not
  /// called).
  /// </summary>
  CaseTurn? TurnToCase(string rowKey);

  /// <summary>Makes a choice through the Round's one choice point, as its press would.</summary>
  void Choose(PlayerChoice choice);

  /// <summary>
  /// Every choice the Round's choice point makes, raised before it applies: a press in the window,
  /// and the replay's own <see cref="Choose"/> too (the stepper tells them apart).
  /// </summary>
  event Action<PlayerChoice>? Pressed;

  /// <summary>
  /// The Actor took a recorded act (every act but the busy read): the host knows which acts
  /// start a stage, and opens that stage's run where its executor would open it.
  /// </summary>
  void Acted(CapsuleRecord act);

  /// <summary>A stage's recorded end, just before it is reported: its run closes, where its executor would close it.</summary>
  void StageEnding(RunCompletion completion);

  /// <summary>One framework tick: the completion hub's pump, then the Round's flow.</summary>
  void Tick();
}

/// <summary>One step of a stepped replay: the record it stood on, what it was, the decision lines it made, and whether it is a picture step.</summary>
/// <param name="Pressed">
/// Hand-stepped replay: the player's press this step finished in saved shape (from the live
/// window's choice point or carried back as a given choice); null on any other step. Used by
/// the Bench when replaying a hand-stepped run.
/// </param>
/// <param name="Held">
/// How long the game held this step's screen: from its record to the next record that changes the
/// screen (an act the Round took, a choice, a stage's end, the Round's end), on the recorded clock;
/// null when none follows. The hand-stepped window pauses only where a screen held still.
/// </param>
internal sealed record ReplayStep(long Seq, string What, IReadOnlyList<string> Lines, bool Picture, bool Stopped, string? Pressed = null, TimeSpan? Held = null);

/// <summary>Page position returned when turning to a paginated Review row: item <paramref name="Case"/> of <paramref name="Of"/>, from 1.</summary>
internal sealed record CaseTurn(int Case, int Of);

/// <summary>
/// THE STEPPED REPLAY: a recorded Round run again, record by record, on the current code. Driven
/// by tests directly and by the Bench via reflection over its replay hooks (<see cref="Open"/>,
/// <see cref="Step"/>, <see cref="RunTo"/>, <see cref="Waiting"/>, <see cref="WaitingWords"/>,
/// <see cref="IntoTheRound"/>, <see cref="PressHeard"/>, and <see cref="Session"/>). Each step
/// advances the replay to the next record (<see cref="ReplaySession.Step"/>, the replay's only
/// motion), executes what that record represents - a board answer fed to the board feed, a settings
/// save applied, a pricing pass decided and carried out, a choice made through the choice point, a
/// stage's end reported through the completion hub - and then ticks the plugin once, as the game's
/// framework does every frame, so the Round's flow fires what it would fire. A stage the flow fires
/// asks the Actor, whose twin answers as recorded; the stage's run opens then
/// (<see cref="IRoundReplayHost.Acted"/>) and closes at its recorded end. No executor runs: stages
/// that drive the game complete with what the capsule recorded.
///
/// <para><b>The decision log</b> is the replay's record of what it decided: every pass's outcome
/// and its formatted sentences, every act the replayed code asked for, every choice and every
/// stage end, every divergence from the Round, and the stop, each line headed by its record's
/// number. It depends only on the capsule and current decisions, so step N is reached
/// deterministically by replaying from the start to N.</para>
///
/// <para><b>A choice can be given</b> in place of the recorded one (or the recorded one dropped):
/// the replay applies it and says so, and what follows from it is the replay's to report - an act
/// asked with other arguments diverges, an act the Round never made stops.</para>
///
/// <para><b>Stepped by hand</b> (used by the Bench's live hand-stepped window): a recorded choice
/// is not made automatically but waits (<see cref="Waiting"/>, a step of its own with no tick and
/// no picture). The player's press in the Rounds window is the choice: the window makes it through
/// its choice point as in game, the replay hears it there (<see cref="IRoundReplayHost.Pressed"/>),
/// and the next step finishes the choice, logged as the Round's when identical and as a departure
/// when different. Calling <see cref="Step"/> on a waiting choice takes the recorded one. A press
/// where no choice waits is applied the same way and logged as unrecorded. Taking every recorded
/// choice by hand produces the same decision log and pictures as auto-stepping.</para>
///
/// <para>Debug-only; Dalamud-free and linked into the tests.</para>
/// </summary>
internal sealed class RoundReplay
{
  private readonly ReplaySession _session;
  private readonly IRoundReplayHost _host;
  private readonly IReadOnlyDictionary<long, string?> _given;
  private readonly bool _hand;
  private readonly List<string> _lines = [];
  private CapsuleRecord? _waiting;
  private readonly Queue<(CapsuleRecord On, string What, string Shape)> _presses = new();
  private bool _choosing;
  private string? _pressedThisStep;
  private long? _turnTakenFor;
  private long _seq;
  private long _startMs;
  private int _divergencesSaid;
  private bool _opened;
  private bool _stopSaid;

  /// <summary>A stepped replay of <paramref name="session"/> through <paramref name="host"/>.</summary>
  /// <param name="given">
  /// Choices given in place of the recorded ones, by the record number of the recorded choice, each
  /// in the recorder's saved shape (<see cref="ChoiceRecorder.SavedShape"/>) and read against the
  /// replayed Round's rows when the replay reaches it; a null value drops the recorded choice.
  /// None: every recorded choice is taken.
  /// </param>
  /// <param name="hand">
  /// Hand-stepped mode (for the Bench's live window): a recorded choice not present in
  /// <paramref name="given"/> waits for manual input (<see cref="Waiting"/>) instead of applying
  /// automatically, and a subsequent <see cref="Step"/> takes the recorded one.
  /// </param>
  internal RoundReplay(ReplaySession session, IRoundReplayHost host, IReadOnlyDictionary<long, string?>? given = null, bool hand = false)
  {
    _session = session ?? throw new ArgumentNullException(nameof(session));
    _host = host ?? throw new ArgumentNullException(nameof(host));
    _given = given ?? new Dictionary<long, string?>();
    _hand = hand;
    if (hand) _host.Pressed += OnPressed;
    foreach (var seq in _given.Keys)
      if (!session.Records.Any(r => r.Seq == seq && r.Door == ChoiceRecorder.Door))
        throw new ArgumentException($"a choice was given at record {seq}, which is not a choice the Round recorded", nameof(given));
    _session.Actor.Acted += OnActed;
    _session.Network.Answered += (url, reply) => Say($"network: {url} answered by record {reply.Seq}");
  }

  /// <summary>Bench reflection hook: the underlying replay session being stepped.</summary>
  internal ReplaySession Session => _session;

  /// <summary>
  /// Bench reflection hook (hand-stepped mode): the recorded choice waiting for manual input in
  /// its saved JSON shape, or null when no choice is waiting.
  /// </summary>
  internal string? Waiting => _waiting is { } waiting ? Shape(waiting.Payload) : null;

  /// <summary>
  /// Bench reflection hook (hand-stepped mode): the waiting choice rendered in words for display
  /// (<see cref="ChoiceWords"/>: row name from the window, exit in button wording), or null when no
  /// choice waits. The decision log keeps the saved JSON shape.
  /// </summary>
  internal string? WaitingWords => _waiting is { } waiting ? ChoiceWords.Say(waiting.Payload, _host.Rows.RowName) : null;

  /// <summary>
  /// Bench reflection hook: elapsed steady-clock time from the Round's first record to the
  /// current record, or zero before <see cref="Open"/>. (Distinct from the stop message's wall-clock
  /// "Round time".)
  /// </summary>
  internal TimeSpan IntoTheRound => _opened && _session.Current is { } current
    ? TimeSpan.FromMilliseconds(current.Ms - _startMs)
    : TimeSpan.Zero;

  /// <summary>Bench reflection hook (hand-stepped mode): true when a live window press was heard and awaits the next <see cref="Step"/>.</summary>
  internal bool PressHeard => _presses.Count > 0;

  /// <summary>
  /// Bench reflection hook: opens the Round on its first record (<c>round-start</c>), initializes
  /// host state, and executes one framework tick. Returns the initial picture step.
  /// </summary>
  internal ReplayStep Open()
  {
    if (_opened) throw new InvalidOperationException("the replay is already open");
    _opened = true;
    var start = _session.Current
      ?? throw new InvalidOperationException("the capsule's stream is empty: there is no Round to replay");
    if (start.Door != Capsule.CapsuleDoor || start.Kind != Capsule.RoundStartKind)
      throw new InvalidOperationException($"the capsule's first record is {start.Door} {start.Kind}, not its round-start");
    _seq = start.Seq;
    _startMs = start.Ms;
    var startedBy = start.Payload.GetProperty("startedBy").Deserialize<RoundStartedBy>(CapsuleWrites.Json);
    var mode = start.Payload.TryGetProperty("mode", out var modeEl)
      ? modeEl.Deserialize<RoundMode>(CapsuleWrites.Json)
      : RoundMode.FullRound;
    var legacySkipped = start.Payload.TryGetProperty("skipped", out var skipEl)
      ? skipEl.Deserialize<List<RoundStage>>(CapsuleWrites.Json) ?? []
      : [];
    var skipNote = legacySkipped.Count == 0 ? "" : $", skipped {string.Join(", ", legacySkipped)}";
    Say($"round-start: Round {_session.Label.RunId}, started by {startedBy}, mode {mode}{skipNote}");
    Guard(() => _host.Begin(startedBy), "the Round's start");
    Guard(_host.Tick, "the tick");
    return Finish(start, "start", picture: true);
  }

  /// <summary>
  /// Bench reflection hook: steps onto the next record (or finishes a queued hand press or waiting
  /// choice), executes its action, and ticks once. Returns null at the end of the stream and after
  /// the step that reported a stop.
  /// </summary>
  internal ReplayStep? Step()
  {
    if (!_opened) throw new InvalidOperationException("open the replay before stepping it");
    if (_presses.TryDequeue(out var press))
    {
      _pressedThisStep = press.Shape;
      return Ticked(press.On, press.What);
    }
    if (_waiting is { } waiting)
    {
      // Step on a waiting choice takes the Round's: the step the run makes there, finished.
      _waiting = null;
      return Ticked(waiting, "choice-" + ChooseAt(waiting));
    }
    if (TurnBefore() is { } turn) return turn;
    if (!_session.Step())
    {
      if (_session.Stopped is not null && !_stopSaid) return Finish(_session.Current!, "stopped", picture: true);
      return null;
    }
    var record = _session.Current!;
    _seq = record.Seq;
    var what = "record";
    var picture = false;
    switch (record.Door)
    {
      case BoardFeed.Door:
        Guard(() => _host.Board(record), "the board feed");
        break;
      case Capsule.CapsuleDoor when record.Kind == Capsule.SettingsKind:
        Guard(() => _host.Settings(record), "the settings save");
        break;
      case SaleHistoryRecorder.Door when record.Kind == SaleHistoryRecorder.SaleHistoryKind:
        Guard(() =>
        {
          var handOff = ReplaySaleHistory.Read(record);
          Say(ReplaySaleHistory.Said(handOff));
          _host.SaleHistory(handOff);
        }, "the sale history");
        break;
      case Capsule.CapsuleDoor when record.Kind == Capsule.ReloadedKind:
        // The plugin reloaded mid-Round here; its restore held the Round until the player's
        // Resume, which the capsule holds as a choice. The replayed plugin never went down.
        Say("reloaded: the plugin reloaded here; the replay runs on without a restart, so its Round is not holding for the Resume that follows");
        break;
      case Capsule.CapsuleDoor when record.Kind == Capsule.RoundEndKind:
        Say($"round-end: Round {_session.Label.RunId}");
        what = "end";
        picture = true;
        break;
      case PricingRecorder.Door when record.Kind == PricingRecorder.PassKind:
        Guard(() =>
        {
          foreach (var line in _host.Pass(RecordedPass.Read(record))) Say(line);
        }, "the pricing pass");
        what = "pass";
        break;
      case ChoiceRecorder.Door when _hand && !_given.ContainsKey(record.Seq):
        // The player's to make: nothing is chosen and nothing ticks until the press or the Step.
        _waiting = record;
        return new ReplayStep(record.Seq, "waiting-" + KindOf(record), [], Picture: false, Stopped: false, Held: HeldAt(record));
      case ChoiceRecorder.Door:
        what = "choice-" + ChooseAt(record);
        picture = true;
        break;
      case CompletionRecorder.Door:
        var completion = ReadCompletion(record);
        Say($"completed: {completion.Kind} {completion.Outcome}{(completion.Reason is { } r ? $" ({r})" : "")}, {completion.Facts.ItemsProcessed} items");
        Guard(() => _host.StageEnding(completion), "the stage's end");
        RunFlow.Report(completion);
        what = $"completed-{completion.Kind}";
        picture = true;
        break;
    }
    Guard(_host.Tick, "the tick");
    return Finish(record, what, picture || _session.Stopped is not null);
  }

  /// <summary>
  /// Optionally turns to a paginated Review row before the next screen-changing choice step when
  /// <see cref="CaseKey"/> returns a row key; under single-screen Review <see cref="CaseKey"/>
  /// returns null so no page turn is issued.
  /// </summary>
  private ReplayStep? TurnBefore()
  {
    if (_session.Stopped is not null || _session.NextUntaken(ChangesTheScreen) is not { Door: ChoiceRecorder.Door } next || _turnTakenFor == next.Seq) return null;
    _turnTakenFor = next.Seq;
    PlayerChoice choice;
    try
    {
      if (!_given.TryGetValue(next.Seq, out var givenJson)) choice = RecordedChoice.Read(next, _host.Rows);
      else if (givenJson is null) return null;
      else choice = ReadGiven(givenJson);
    }
    catch (Exception)
    {
      // Reading a choice asks no door; whatever it threw, the press's own step reads it again and says it.
      return null;
    }
    if (CaseKey(choice) is not { } rowKey) return null;
    CaseTurn? turn = null;
    var said = _lines.Count;
    Guard(() => turn = _host.TurnToCase(rowKey), "turning to the case");
    // Nothing moved and nothing was said (a throw is a line): no step.
    if (turn is null && _lines.Count == said) return null;
    var kind = choice.GetType().Name;
    if (turn is { } t)
      Say($"case: turned to case {t.Case} of {t.Of} ({_host.Rows.RowName(rowKey) ?? rowKey}), the case the {kind} at record {next.Seq} is pressed on; the Round's page turns are not recorded");
    return Finish(_session.Current!, "case-" + kind, picture: false);
  }

  /// <summary>
  /// Single-screen Review renders all rows on one screen without pagination,
  /// so no page turns are needed before any choice.
  /// </summary>
  internal static string? CaseKey(PlayerChoice choice) => null;

  /// <summary>A given choice, in the recorder's saved shape, read against the replayed Round's rows.</summary>
  private PlayerChoice ReadGiven(string json)
  {
    using var doc = JsonDocument.Parse(json);
    return RecordedChoice.Read(doc.RootElement, _host.Rows);
  }

  /// <summary>Bench reflection hook: yields steps until record <paramref name="seq"/> (or stream end when null).</summary>
  internal IEnumerable<ReplayStep> RunTo(long? seq)
  {
    while (seq is null || _seq < seq)
    {
      if (Step() is not { } step) yield break;
      yield return step;
    }
  }

  /// <summary>The recorded choice at <paramref name="record"/>, or the one given in its place, made through the host. Answers its kind.</summary>
  private string ChooseAt(CapsuleRecord record)
  {
    var recordedKind = KindOf(record);
    if (_given.TryGetValue(record.Seq, out var givenJson))
    {
      if (givenJson is null)
      {
        Say($"choice: the recorded {Shape(record.Payload)} is dropped (given)");
        return "dropped";
      }
      PlayerChoice given;
      try
      {
        given = ReadGiven(givenJson);
      }
      catch (Exception ex) when (ex is not ReplayGapException)
      {
        Say($"choice: the given {givenJson} could not be made, in place of the recorded {Shape(record.Payload)}: {ex.Message}");
        return "given";
      }
      if (_hand)
      {
        // In hand-stepped mode, a given choice represents a player press carried back across a
        // Bench rewind, logged as recorded when identical or as a departure when changed.
        var shape = Shape(given);
        var recorded = Shape(record.Payload);
        Say(shape == recorded ? $"choice: {recorded}" : Departure(shape, recorded));
        _pressedThisStep = shape;
      }
      else Say($"choice: {Shape(given)} given, in place of the recorded {Shape(record.Payload)}");
      Make(given, $"the given {given.GetType().Name}");
      return given.GetType().Name;
    }
    PlayerChoice choice;
    try
    {
      choice = RecordedChoice.Read(record, _host.Rows);
    }
    catch (Exception ex) when (ex is not ReplayGapException)
    {
      Say($"choice: the recorded {Shape(record.Payload)} could not be made again: {ex.Message}");
      return recordedKind;
    }
    Say($"choice: {Shape(record.Payload)}");
    Make(choice, $"the recorded {recordedKind}");
    return recordedKind;
  }

  /// <summary>The replay's own choice, made through the host; the choice point's report of it is not a press.</summary>
  private void Make(PlayerChoice choice, string what)
  {
    _choosing = true;
    try
    {
      SayReadying(choice, what);
      Guard(() => _host.Choose(choice), what);
    }
    finally
    {
      _choosing = false;
    }
  }

  /// <summary>
  /// Hears the choice point. A choice the replay is not making itself is the player's press, said
  /// as it is heard, before its apply runs (the point tells its listeners first), so the acts the
  /// press asks are said after it, as they follow a recorded choice in the run. On a waiting choice
  /// it is that choice: said as the Round's own when it is the same and as a departure when not.
  /// With none waiting it is a choice the Round never made there, on the record the replay stands
  /// on. The step that follows (<see cref="Step"/>) ticks and finishes it.
  /// </summary>
  private void OnPressed(PlayerChoice choice)
  {
    if (_choosing) return;
    var shape = Shape(choice);
    var kind = choice.GetType().Name;
    if (_waiting is { } waiting)
    {
      _waiting = null;
      var recorded = Shape(waiting.Payload);
      Say(shape == recorded ? $"choice: {recorded}" : Departure(shape, recorded));
      SayReadying(choice, $"the pressed {kind}");
      _presses.Enqueue((waiting, "choice-" + kind, shape));
      return;
    }
    Say($"choice: {shape} pressed where the Round made no choice");
    SayReadying(choice, $"the pressed {kind}");
    _presses.Enqueue((_session.Current!, "press-" + kind, shape));
  }

  /// <summary>The host readies the screen a choice is pressed on (<see cref="IRoundReplayHost.Readying"/>); its lines are said here.</summary>
  private void SayReadying(PlayerChoice choice, string what)
    => Guard(() => { foreach (var line in _host.Readying(choice)) Say(line); }, $"readying {what}");

  /// <summary>A step that ends in a tick and a picture on <paramref name="record"/>: a choice made, or a press heard.</summary>
  private ReplayStep Ticked(CapsuleRecord record, string what)
  {
    Guard(_host.Tick, "the tick");
    return Finish(record, what, picture: true);
  }

  /// <summary>The line for the player's press unlike the Round's: heard in the window, or carried back as a given choice.</summary>
  private static string Departure(string pressed, string recorded) => $"choice: {pressed} pressed, departing from the recorded {recorded}";

  /// <summary>A recorded choice's kind, as its saved shape names it.</summary>
  private static string KindOf(CapsuleRecord record) => record.Payload.GetProperty("choice").GetString() ?? "unknown";

  /// <summary>Hears each act the replayed code asks for: a decision line, and the host's (a stage start opens its run).</summary>
  private void OnActed(CapsuleRecord act)
  {
    if (act.Kind == RecordingActor.BusyKind) return;
    Say($"act: {act.Kind} {Compact(act.Payload)} (record {act.Seq})");
    Guard(() => _host.Acted(act), $"the act {act.Kind}");
  }

  /// <summary>Runs one host call; a throw is a decision line naming it, and a stop is kept by the session.</summary>
  private void Guard(Action call, string what)
  {
    try
    {
      call();
    }
    catch (ReplayGapException)
    {
      // The session keeps the first stop; the step says it.
    }
    catch (Exception ex)
    {
      Say($"{what} threw: {ex.GetType().Name}: {ex.Message}");
    }
  }

  /// <summary>Closes a step: the divergences named since the last step, the stop if it came, then the lines.</summary>
  private ReplayStep Finish(CapsuleRecord record, string what, bool picture)
  {
    var divergences = _session.Divergences;
    for (; _divergencesSaid < divergences.Count; _divergencesSaid++) Say($"diverged: {divergences[_divergencesSaid]}");
    var stopped = false;
    if (_session.Stopped is { } stop && !_stopSaid)
    {
      _stopSaid = true;
      stopped = true;
      Say($"STOPPED: {stop.Message}");
    }
    var lines = _lines.ToArray();
    _lines.Clear();
    var pressed = _pressedThisStep;
    _pressedThisStep = null;
    return new ReplayStep(record.Seq, what, lines, picture, stopped, pressed, HeldAt(record));
  }

  /// <summary>
  /// How long the game held the screen this step shows, measured as the step finishes: from
  /// <paramref name="record"/> to the next record that changes the screen and that no step has
  /// taken yet (see <see cref="ReplayStep.Held"/>). An act this step's own choice asked was taken
  /// ahead of its record and is already on the screen, so it does not end it (a hinge commit's
  /// occupancy clear, a melt's start). Null when nothing after it changes the screen.
  /// </summary>
  private TimeSpan? HeldAt(CapsuleRecord record)
    => _session.NextUntaken(ChangesTheScreen) is { } next ? TimeSpan.FromMilliseconds(next.Ms - record.Ms) : null;

  /// <summary>
  /// A record that changes what the Rounds window shows: an act the Round took (not the Actor's busy
  /// read), a choice, a stage's end, the Round's end. Board answers, settings saves, pricing passes
  /// and window reads do not end a screen.
  /// </summary>
  private static bool ChangesTheScreen(CapsuleRecord r)
    => (r.Door == RecordingActor.Door && r.Kind != RecordingActor.BusyKind)
      || r.Door == ChoiceRecorder.Door
      || r.Door == CompletionRecorder.Door
      || (r.Door == Capsule.CapsuleDoor && r.Kind == Capsule.RoundEndKind);

  private void Say(string line) => _lines.Add($"#{_seq} {line}");

  /// <summary>A recorded completion read back (the shape <see cref="CompletionRecorder"/> writes: the <see cref="RunCompletion"/> whole).</summary>
  internal static RunCompletion ReadCompletion(CapsuleRecord record)
  {
    var p = record.Payload;
    var facts = p.GetProperty("facts");
    return new RunCompletion(
      p.GetProperty("kind").Deserialize<RunKind>(CapsuleWrites.Json),
      p.GetProperty("outcome").Deserialize<RunOutcome>(CapsuleWrites.Json),
      p.GetProperty("reason").GetString(),
      new RunFacts(facts.GetProperty("desynthRunId").Deserialize<long?>(CapsuleWrites.Json), facts.GetProperty("itemsProcessed").GetInt32()));
  }

  /// <summary>A choice as the decision log and <c>run --choose</c> write it: the recorder's saved shape, as JSON.</summary>
  internal static string Shape(PlayerChoice choice)
    => JsonSerializer.Serialize(ChoiceRecorder.SavedShape(choice), CapsuleWrites.Json);

  private static string Shape(JsonElement payload) => payload.GetRawText();

  /// <summary>An act's payload, cut for the log (a bell run's item list is long; its full text is in the capsule).</summary>
  private static string Compact(JsonElement payload)
  {
    var text = payload.GetRawText();
    return text.Length <= 200 ? text : text[..200] + "...";
  }
}
#endif
