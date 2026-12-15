using System;
using System.Collections.Generic;
using System.IO;
using ECommons.DalamudServices;
using Newtonsoft.Json;

namespace Scrooge.Recording;

/// <summary>
/// THE ONE OWNER OF THE ROUND'S CAPSULE, live at <c>Plugin.Recorder</c>: it
/// holds the capsule of the Round underway, if it is being recorded, and is the one place the
/// rest of the plugin appends to it. The conductor begins it when a Round starts or is restored
/// and ends it when the Round ends (<see cref="End"/>: a <c>round-end</c> record, then the close);
/// the plugin's dispose closes it with no end, since a restore after the reload continues it.
///
/// <para>It is the recording doors' sink (<see cref="ICapsuleSink"/>): the recording
/// Viewer, Actor, dice and network (<c>Plugin.Game</c>, <c>Plugin.Actor</c>, <c>Plugin.Dice</c>,
/// <c>Plugin.Network</c>) and the board feed write through it, and so do the player's choices
/// and the stage completions (<see cref="ChoiceRecorder"/> on the Accountant's choice
/// point, <see cref="CompletionRecorder"/> on the completion hub) - only while a capsule is
/// open. The run log comes through it as well: at every stage completion
/// (<see cref="RecordRunLog"/>, the hub's last listener) and at the end, the capsule writes the
/// Ledger's Copy All text to <c>run-log.txt</c>. The settings come through it too: every save while a capsule is open
/// (<see cref="SettingsSaved"/>, from <c>Configuration.Save</c>) records them again when they
/// changed. The open capsule is held in a <see cref="CapsuleSlot"/> (test-linked), which moves
/// its generation at every begin.</para>
///
/// <para>The capsule itself (<see cref="Capsule"/>) is test-linked; this is its wiring - the
/// player's setting, the folder beside the book, the one clock, the book's own connection for
/// the backup, the settings as Dalamud saves them, the game and build versions, and the plugin
/// log. Off, a begin is one check and nothing else (recording off costs the player nothing).
/// A capsule that cannot be written never stops the Round: the fault is logged and the Round
/// runs unrecorded.</para>
/// </summary>
internal sealed class RoundRecorder : ICapsuleSink
{
  /// <summary>
  /// How Dalamud writes the plugin config (Newtonsoft, class identities as <c>$type</c> with
  /// the simple assembly name, two-space indent - checked against the saved file), so a replay
  /// reads the settings back with the same serializer the plugin loads them with.
  /// </summary>
  private static readonly JsonSerializerSettings DalamudSave = new()
  {
    TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
    TypeNameHandling = TypeNameHandling.Objects,
  };

  private static readonly CapsuleLog Log = new(m => Svc.Log.Info(m), m => Svc.Log.Warning(m), (ex, m) => Svc.Log.Error(ex, m));

  private readonly object _gate = new();
  private readonly CapsuleSlot _slot = new();

  /// <summary>
  /// Begins the capsule of the Round with run id <paramref name="runId"/> - fresh, or continued
  /// when it is the standing capsule's Round coming back after a reload. Closes whatever capsule
  /// was open first. With recording off that close is all it does: no settings serialized, no
  /// game version read. Runs on the framework thread, where the Round's press and its restore
  /// run; the book's backup runs there, and so does the opening state of the game
  /// (<see cref="OpeningState"/>): every Viewer domain and the Actor's busy flag, read once
  /// through <c>Plugin.Game</c> and <c>Plugin.Actor</c> right after the capsule is held, then the
  /// data center community history resolved (<see cref="DataCenterRecord"/>).
  /// </summary>
  /// <param name="runId">The Round's banked run id.</param>
  /// <param name="startedBy">What began the Round: the Start Round press, or a restore after a reload.</param>
  /// <param name="mode">Which Round launch mode began.</param>
  internal void Begin(long runId, RoundStartedBy startedBy, RoundMode mode = RoundMode.FullRound)
  {
    lock (_gate)
    {
      _slot.Close();
      var config = Plugin.Configuration;
      if (!config.RecordRounds) return;
#if DEBUG
      // Replays do not record: their inputs are the capsule they replay, and a Round restored
      // during replay must not copy the run's book or overwrite the standing capsule.
      if (Plugin.Replay is not null) return;
#endif
      try
      {
        // The slot begins and holds the capsule, then records the opening state through the
        // recording doors: every domain and the busy flag as the Round begins, followed by the
        // resolved community history data center (DataCenterRecord).
        _slot.Begin(new CapsuleRequest(
          Recording: true,
          Home: Home,
          RunId: runId,
          Clock: Plugin.Clock,
          BackUpBook: path => BookCopy.Backup(GilStorage.Connection, path),
          Settings: () => Serialize(config),
          GameVersion: GameDataFiles.InstalledVersion,
          RunLog: () => Plugin.RunLog.CopyAllText(),
          Build: BuildStamp.Line,
          StartedBy: startedBy,
          Mode: mode,
          Log: Log),
          () =>
          {
            OpeningState.Record(Plugin.Game, Plugin.Actor, Log);
            DataCenterRecord.Record(this, UniversalisHistory.ResolveFromGame, Log);
          });
      }
      catch (Exception ex)
      {
        Log.Error(ex, Capsule.Unrecorded(runId, ex));
      }
    }
  }

  /// <summary>
  /// The settings were saved (<c>Configuration.Save</c>, the one hook): while a capsule is open
  /// they are serialized the way Dalamud saves them and recorded again as a <c>settings</c>
  /// record when they differ from the last the capsule recorded (see
  /// <see cref="Capsule.RecordSettings"/>). With none open, one check. Never throws into the save.
  /// </summary>
  internal void SettingsSaved(Configuration config)
  {
    if (!_slot.IsOpen) return;
    try
    {
      _slot.RecordSettings(Serialize(config));
    }
    catch (Exception ex)
    {
      CapsuleWrites.Fault(this, ex, Capsule.CapsuleDoor, Capsule.SettingsKind);
    }
  }

  /// <summary>
  /// A stage completed: while a capsule is open, the run log as it now stands (the Ledger's
  /// Copy All text) is written to its <c>run-log.txt</c> (see <see cref="Capsule.RecordRunLog"/>).
  /// With none open, one check. Never throws into the hub.
  ///
  /// <para><b>Subscribed LAST</b> on <see cref="RunFlow.Completed"/> in <c>Plugin.cs</c>, after
  /// the conductor and the standing feed: the stage's own lines are in the log before the
  /// completion is raised, but what the conductor does on hearing it - the rail's tick, a halt
  /// line, a stage note - comes after the subscribers before it, and the file should hold it. A
  /// conductor reaction that ended the Round in the same raise has already written the file and
  /// closed the capsule; this then finds none open.</para>
  /// </summary>
  /// <param name="completion">The completion raised; the run log already holds what it says.</param>
  internal void RecordRunLog(RunCompletion completion)
  {
    if (!_slot.IsOpen) return;
    _slot.RecordRunLog();
  }

  /// <summary>Whether a capsule is open and taking records (see <see cref="ICapsuleSink.IsOpen"/>).</summary>
  public bool IsOpen => _slot.IsOpen;

  /// <summary>Moves at every begin (see <see cref="ICapsuleSink.Generation"/>).</summary>
  public long Generation => _slot.Generation;

  /// <summary>
  /// Appends one record to the Round's capsule, from any thread. Answers whether it was written:
  /// false with no capsule open (recording off, no Round, or the capsule faulted).
  /// </summary>
  public bool Append(string door, string kind, object? payload) => _slot.Append(door, kind, payload);

  /// <summary>A record that could not be made: the capsule's fault path (see <see cref="ICapsuleSink.Fault"/>).</summary>
  public void Fault(Exception error, string door, string kind) => _slot.Fault(error, door, kind);

  /// <summary>
  /// The Round ended (the conductor's one teardown): its capsule, if one is open, writes the run
  /// log and the book after the Round (<c>book-after.db</c>, an online backup through the book's
  /// connection), takes the <c>round-end</c> record and closes, so its stream says it ended rather
  /// than stopped, and logs its measure. Safe to call when none is. Runs on the framework thread
  /// (every path into <c>RoundConductor.CancelRound</c> does), where the book's backup runs.
  /// </summary>
  internal void End()
  {
    lock (_gate) _slot.End();
  }

  /// <summary>
  /// Closes the Round's capsule, if one is open, with no <c>round-end</c>: the plugin's dispose,
  /// where the Round stops and a restore after the reload continues it. Logs its measure. Safe
  /// to call when none is.
  /// </summary>
  internal void Close()
  {
    lock (_gate) _slot.Close();
  }

  /// <summary>The settings as Dalamud saves them (see <see cref="DalamudSave"/>).</summary>
  private static string Serialize(Configuration config) => JsonConvert.SerializeObject(config, Formatting.Indented, DalamudSave);

  /// <summary>The folder beside the book, where the capsule and the saved capsules live.</summary>
  internal static string Home => Path.GetDirectoryName(GilStorage.DbPath)!;

  /// <summary>
  /// Whether a Round's capsule is held: the Round underway is being recorded (or was, and its
  /// capsule faulted - it is still that Round's, and not finished). A Save waits until it is not.
  /// </summary>
  internal bool Holding => _slot.Holds;

  /// <summary>
  /// SAVES the last recorded Round's capsule (<see cref="SavedCapsules.Save"/>)
  /// as <c>saved-capsules\round-&lt;run id&gt;</c>, with the game's sheet files when the installed
  /// game is the Round's. Refused while a Round's capsule is held. Under the recorder's own
  /// lock, so no Round's begin replaces the capsule mid-copy; runs on the framework thread (the
  /// player's press in the settings), where a begin runs too. Logs its outcome and what it cost.
  /// </summary>
  internal SaveOutcome SaveLast()
  {
    lock (_gate)
    {
      var started = Plugin.Clock.NowMs;
      var outcome = SavedCapsules.Save(Home, _slot.Holds, GameDataFiles.Installed());
      var took = Plugin.Clock.NowMs - started;
      if (outcome.Result == SaveResult.Failed)
        Svc.Log.Error($"[Capsule] Saving the last Round failed in {took} ms: {outcome.Why}");
      else
        Svc.Log.Info($"[Capsule] Save: {outcome.Result} {outcome.Name} ({outcome.Bytes} bytes, game data {(outcome.GameData ? "kept" : "not kept")}{(outcome.Why is null ? "" : $": {outcome.Why}")}) in {took} ms");
      return outcome;
    }
  }
}
