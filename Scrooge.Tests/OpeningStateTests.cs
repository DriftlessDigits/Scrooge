using System.Text.RegularExpressions;
using Scrooge.Recording;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE OPENING STATE (round capsule 7f), at the slot's begin: a real capsule begun through
/// <see cref="CapsuleSlot.Begin"/>, handed <see cref="OpeningState.Record"/> over the recording
/// Viewer and Actor (each over the tests' own fake, writing into the same slot), read back only
/// through <see cref="CapsuleReader"/>.
/// </summary>
public sealed class OpeningStateTests : IDisposable
{
  /// <summary>Every Viewer domain's record kind, in the order the Viewer declares them.</summary>
  private static readonly string[] EveryDomain =
  [
    "gil", "venture-tokens", "seals", "bag", "gearset-item-ids", "retainers", "salvage", "board-list",
    "gc-supply-tab", "territory", "conditions", "windows", "teleport-status", "teleport-list",
    "event-objects", "player-available", "player", "character",
  ];

  /// <summary>The opening state's records as door/kind, in the order a begin writes them.</summary>
  private static readonly string[] TheOpeningState = [.. EveryDomain.Select(k => $"viewer/{k}"), "actor/busy"];

  private readonly TestCapsule _capsule = new();
  private readonly FakeGame _game = new();
  private readonly FakeActor _actor = new();
  private readonly RecordingGame _viewer;
  private readonly RecordingActor _recordingActor;

  public OpeningStateTests()
  {
    _viewer = new RecordingGame(_game, _capsule.Slot);
    _recordingActor = new RecordingActor(_actor, _capsule.Slot);
  }

  public void Dispose() => _capsule.Dispose();

  /// <summary>Begins Round <paramref name="runId"/> the way the recorder does: the begin, the hold, then the opening state.</summary>
  private void Begin(long runId = 42, string settings = "{}")
    => _capsule.Begin(_capsule.Request(runId: runId, settings: settings), RecordTheOpening);

  private void RecordTheOpening() => OpeningState.Record(_viewer, _recordingActor, _capsule.Log);

  private static string[] Doors(IEnumerable<CapsuleRecord> records) => records.Select(r => $"{r.Door}/{r.Kind}").ToArray();

  /// <summary>The records after a fresh capsule's round-start and its opening state: what the Round itself wrote.</summary>
  private static List<CapsuleRecord> AfterTheOpening(List<CapsuleRecord> records) => records.Skip(1 + TheOpeningState.Length).ToList();

  [Fact]
  public void ABegin_WritesEveryDomainAndTheBusyFlagOnce_RightAfterTheRoundStart()
  {
    _game.Gil = 1_234_567;
    _game.VentureTokens = 88;
    _actor.Busy = true;

    Begin();

    var records = _capsule.All();
    Assert.Equal("capsule/round-start", Doors(records)[0]);
    Assert.Equal(TheOpeningState, Doors(records.Skip(1)));
    Assert.Equal("1234567", records.Single(r => r.Kind == "gil").Payload.GetRawText());
    Assert.Equal("88", records.Single(r => r.Kind == "venture-tokens").Payload.GetRawText());
    Assert.Equal("true", records.Single(r => r.Kind == "busy").Payload.GetRawText());
    Assert.Empty(_capsule.Warnings);
    Assert.Empty(_capsule.Errors);
  }

  /// <summary>
  /// The list is complete against the Viewer and the Actor themselves: every state either
  /// interface answers (read off the interface, so a domain added later is on this side without
  /// anyone touching the test) is written by a begin. A record kind is its member's name in
  /// kebab case, the recording doors' naming (<c>GearsetItemIds</c> is <c>gearset-item-ids</c>).
  /// </summary>
  [Fact]
  public void ABegin_WritesEveryStateTheViewerAndTheActorAnswer()
  {
    Begin();

    Assert.Equal(Kinds(typeof(IGame)), _capsule.Records("viewer").Select(r => r.Kind).Order());
    Assert.Equal(Kinds(typeof(IActor)), _capsule.Records("actor").Select(r => r.Kind).Order());
  }

  [Fact]
  public void AfterTheBegin_TheRoundsOwnReadsRecordOnlyWhatChanged()
  {
    _game.VentureTokens = 88;
    Begin();

    _ = _viewer.Gil;          // unchanged since the begin: nothing
    _ = _viewer.VentureTokens; // unchanged: nothing
    _game.VentureTokens = 87;
    _ = _viewer.VentureTokens; // changed: one record
    _ = _recordingActor.Busy; // unchanged: nothing

    var after = AfterTheOpening(_capsule.All());
    Assert.Equal(["viewer/venture-tokens"], Doors(after));
    Assert.Equal("87", after[0].Payload.GetRawText());
  }

  [Fact]
  public void ARoundRestoredAfterAReload_WritesTheGameDownAgain_AsItStandsThen()
  {
    _game.Gil = 1_000;
    Begin(42);
    _capsule.Slot.Close(); // the plugin's dispose: no end, so the restore continues this capsule
    _game.Gil = 2_500;     // the game moved on while the plugin was down

    Begin(42);

    var records = _capsule.All();
    var reloaded = records.FindIndex(r => r.Kind == "reloaded");
    Assert.Equal(1 + TheOpeningState.Length, reloaded); // the first begin's opening state, then the marker
    Assert.Equal(TheOpeningState, Doors(records.Skip(reloaded + 1)));
    Assert.Equal("2500", records.Skip(reloaded).Single(r => r.Kind == "gil").Payload.GetRawText());
  }

  /// <summary>
  /// Settings changed while the plugin was down: the continuation's own <c>settings</c> record
  /// comes right after <c>reloaded</c>, then the opening state - so to a replay the reloaded game
  /// answers from the <c>settings</c> moment on, and the <c>reloaded</c> moment still answers the
  /// game as it stood before the reload.
  /// </summary>
  [Fact]
  public void ARoundRestoredWithChangedSettings_WritesTheSettingsThenTheGame()
  {
    Begin(42, settings: "{\"floor\":100}");
    _capsule.Slot.Close();

    Begin(42, settings: "{\"floor\":250}");

    var records = _capsule.All();
    var reloaded = records.FindIndex(r => r.Kind == "reloaded");
    Assert.Equal(["capsule/reloaded", "capsule/settings", .. TheOpeningState], Doors(records.Skip(reloaded)));
  }

  [Fact]
  public void ADomainWhoseReadThrows_IsSkippedWithAWarningNamingIt_AndTheRestAreStillWritten()
  {
    _game.BoardListFault = new InvalidOperationException("the proxy is gone");

    Begin();

    Assert.True(_capsule.Slot.IsOpen); // the Round begins, recorded
    Assert.Equal(TheOpeningState.Where(k => k != "viewer/board-list"), Doors(_capsule.All().Skip(1)));
    Assert.Equal(
      ["[Capsule] The begin could not read 'board-list' (InvalidOperationException: the proxy is gone) - the capsule holds it from the Round's first read of it"],
      _capsule.Warnings);
    Assert.Empty(_capsule.Errors);
  }

  [Fact]
  public void ABeginThatFails_ReadsNothing()
  {
    var openings = 0;
    var request = _capsule.Request() with { BackUpBook = _ => throw new IOException("the disk is full") };

    _capsule.Begin(request, () => openings++);

    Assert.False(_capsule.Slot.IsOpen); // the Round runs unrecorded
    Assert.Equal(0, openings);
  }

  private static string[] Kinds(Type door)
    => door.GetProperties().Select(p => Regex.Replace(p.Name, "(?<!^)([A-Z])", "-$1").ToLowerInvariant()).Order().ToArray();
}
