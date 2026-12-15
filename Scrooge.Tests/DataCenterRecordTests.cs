using Scrooge.Recording;
using Scrooge.Replaying;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE RESOLVED DATA CENTER (the Draw and Drive chart's ticket 1): a recorded Round's begin writes
/// down which data center community history resolved for the player's home world, right after the
/// opening state, and a replay answers that name instead of today's game files. On a small capsule
/// made here by hand, read back only through <see cref="CapsuleReader"/> and the replay session.
/// </summary>
public sealed class DataCenterRecordTests : IDisposable
{
  private readonly TestCapsule _capsule = new();
  private readonly FakeGame _game = new();
  private readonly FakeActor _actor = new();
  private readonly RecordingGame _viewer;
  private readonly RecordingActor _recordingActor;

  public DataCenterRecordTests()
  {
    _viewer = new RecordingGame(_game, _capsule.Slot);
    _recordingActor = new RecordingActor(_actor, _capsule.Slot);
  }

  public void Dispose() => _capsule.Dispose();

  /// <summary>Begins Round 42 as the recorder does: the opening state, then the resolved data center.</summary>
  private void Begin(Func<DataCenterRecord.Answer> resolve, long runId = 42)
    => _capsule.Begin(_capsule.Request(runId: runId), () =>
    {
      OpeningState.Record(_viewer, _recordingActor, _capsule.Log);
      DataCenterRecord.Record(_capsule.Slot, resolve, _capsule.Log);
    });

  private static string Door(CapsuleRecord r) => $"{r.Door}/{r.Kind}";

  [Fact]
  public void ABegin_WritesTheResolvedDataCenter_RightAfterTheOpeningState()
  {
    Begin(() => new DataCenterRecord.Answer("Primal", null));

    var records = _capsule.All();
    var busy = records.FindIndex(r => Door(r) == "actor/busy");
    Assert.Equal("community/data-center", Door(records[busy + 1]));
    Assert.Equal("""{"name":"Primal","refusal":null}""", records[busy + 1].Payload.GetRawText());
    Assert.Empty(_capsule.Warnings);
  }

  [Fact]
  public void ARefusal_IsRecordedAsTheRefusal_WithNoName()
  {
    Begin(() => new DataCenterRecord.Answer(null, "world 55 names data center 9, which the game data does not hold"));

    var record = _capsule.Records(DataCenterRecord.Door).Single();
    Assert.Equal("""{"name":null,"refusal":"world 55 names data center 9, which the game data does not hold"}""", record.Payload.GetRawText());
  }

  [Fact]
  public void AResolveThatThrows_IsSkippedAtWarning_AndTheCapsuleRecordsOn()
  {
    Begin(() => throw new InvalidOperationException("the World sheet is not loaded"));
    _game.Gil = 77;
    _ = _viewer.Gil; // the Round's own read after the begin still records

    Assert.Empty(_capsule.Records(DataCenterRecord.Door));
    Assert.Equal(DataCenterRecord.SkippedWarning(new InvalidOperationException("the World sheet is not loaded")), _capsule.Warnings.Single());
    Assert.Equal("77", _capsule.Records(RecordingGame.Door).Last(r => r.Kind == RecordingGame.GilKind).Payload.GetRawText());
  }

  [Fact]
  public void WithNoCapsuleOpen_TheResolveIsNeverAsked()
  {
    var asked = false;
    DataCenterRecord.Record(_capsule.Slot, () => { asked = true; return new("Primal", null); }, _capsule.Log);

    Assert.False(asked);
  }

  [Fact]
  public void AReplay_AnswersTheRecordedName_FromTheRoundsFirstRecord()
  {
    Begin(() => new DataCenterRecord.Answer("Primal", null));

    var replay = ReplaySession.Open(_capsule.Folder);

    Assert.Equal(Capsule.RoundStartKind, replay.Current!.Kind);
    Assert.Equal(new DataCenterRecord.Answer("Primal", null), replay.DataCenter);
    replay.MoveTo(replay.Records[^1].Seq);
    Assert.Equal(new DataCenterRecord.Answer("Primal", null), replay.DataCenter);
  }

  [Fact]
  public void ACapsuleRecordedBeforeTheRecord_AnswersNone()
  {
    _capsule.Begin(_capsule.Request(runId: 42), () => OpeningState.Record(_viewer, _recordingActor, _capsule.Log));

    var replay = ReplaySession.Open(_capsule.Folder);
    replay.MoveTo(replay.Records[^1].Seq);

    Assert.Null(replay.DataCenter);
  }

  [Fact]
  public void AfterAReload_TheReloadedBeginsAnswerWins_OnlyPastTheReload()
  {
    Begin(() => new DataCenterRecord.Answer("Primal", null));
    _capsule.Slot.Close(); // the plugin's dispose: no end, so the restore continues this capsule
    Begin(() => new DataCenterRecord.Answer("Crystal", null));

    var replay = ReplaySession.Open(_capsule.Folder);
    Assert.Equal("Primal", replay.DataCenter!.Name);
    var reloaded = replay.Records.Single(r => r.Kind == Capsule.ReloadedKind);
    replay.MoveTo(reloaded.Seq);
    Assert.Equal("Crystal", replay.DataCenter!.Name);
  }

  /// <summary>A restore can begin before a player is loaded: its empty answer never overrides the Round's first.</summary>
  [Fact]
  public void AReloadedBeginThatResolvedNone_LeavesTheEarlierAnswerStanding()
  {
    Begin(() => new DataCenterRecord.Answer("Primal", null));
    _capsule.Slot.Close();
    Begin(() => new DataCenterRecord.Answer(null, null));

    var replay = ReplaySession.Open(_capsule.Folder);
    replay.MoveTo(replay.Records[^1].Seq);

    Assert.Equal(new DataCenterRecord.Answer("Primal", null), replay.DataCenter);
  }

  [Fact]
  public void OnlyBeginsThatResolvedNone_AnswerTheEmptyOne()
  {
    Begin(() => new DataCenterRecord.Answer(null, null));

    var replay = ReplaySession.Open(_capsule.Folder);

    Assert.Equal(new DataCenterRecord.Answer(null, null), replay.DataCenter);
  }

  [Fact]
  public void TheReplayChooses_TheRecordedName_WithoutAskingToday()
  {
    var (answer, line) = ReplayDataCenter.Choose(new("Primal", null), () => throw new InvalidOperationException("today's files were asked"));

    Assert.Equal("Primal", answer.Name);
    Assert.Equal("[Replay] community history asks the data center the Round's begin recorded, Primal (its community/data-center record), not today's game files", line);
  }

  [Fact]
  public void TheReplayChooses_TheRecordedRefusal_WithoutAskingToday()
  {
    var (answer, line) = ReplayDataCenter.Choose(new(null, "world 55 names no data center of its own"), () => throw new InvalidOperationException("today's files were asked"));

    Assert.Null(answer.Name);
    Assert.Equal("[Replay] community history is off, as the Round's begin recorded it (its community/data-center record): world 55 names no data center of its own", line);
  }

  /// <summary>Rounds 128 and 129: no record, so today's game files, and the line names the missing record (the chart's ruling 13).</summary>
  [Fact]
  public void ACapsuleWithoutTheRecord_FallsBackToTodaysFiles_AndNamesTheMissingRecord()
  {
    var (answer, line) = ReplayDataCenter.Choose(null, () => new("Primal", null));

    Assert.Equal("Primal", answer.Name);
    Assert.Equal("[Replay] this capsule holds no community/data-center record (recorded before that record existed): community history's data center comes from today's game files, Primal", line);
  }

  [Fact]
  public void ABeginThatResolvedNone_FallsBackToTodaysFiles_AndSaysSo()
  {
    var (answer, line) = ReplayDataCenter.Choose(new(null, null), () => new(null, null));

    Assert.Null(answer.Name);
    Assert.Equal("[Replay] this capsule holds no community/data-center record (its begin resolved none): community history's data center comes from today's game files, none (no player loaded yet)", line);
  }

  /// <summary>
  /// The record is an ANSWER, like the opening state's reads: it belongs to the round-start's
  /// moment, so a replay standing on round-start still answers every domain read after it, and
  /// the record adds no moment of its own between the begin and the Round's first act.
  /// </summary>
  [Fact]
  public void TheRecord_BelongsToTheRoundStartsMoment()
  {
    _game.Gil = 100;
    Begin(() => new DataCenterRecord.Answer("Primal", null));

    var replay = ReplaySession.Open(_capsule.Folder);
    var record = replay.Records.Single(r => r.Door == DataCenterRecord.Door);

    Assert.Equal(Capsule.RoundStartKind, replay.Current!.Kind);
    Assert.True(replay.Horizon >= replay.Records.ToList().IndexOf(record));
    Assert.Equal(100, replay.Game.Gil);
  }
}
