using System.Reflection;
using System.Text.Json;
using Scrooge.Recording;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE PLAYER'S CHOICES AND THE ROUND'S END, RECORDED (round capsule 7, part 3), at the seam
/// agreed for the recording doors: a real <see cref="ChoicePoint"/> with a test applier, the
/// <see cref="ChoiceRecorder"/> listening, writing a real capsule read back through
/// <see cref="CapsuleReader"/>.
/// </summary>
public sealed class RecordingChoicesTests : IDisposable
{
  private readonly TestCapsule _capsule = new();
  private readonly List<(Exception Error, string Message)> _logged = [];

  public void Dispose() => _capsule.Dispose();

  /// <summary>A point applied by <paramref name="apply"/>, its faults logged here, the recorder listening on <paramref name="sink"/>.</summary>
  private ChoicePoint Point(Action<PlayerChoice> apply, ICapsuleSink? sink = null)
  {
    var point = new ChoicePoint(apply, (ex, m) => _logged.Add((ex, m)));
    point.Made += new ChoiceRecorder(sink ?? _capsule.Slot).Hear;
    return point;
  }

  private List<CapsuleRecord> Choices() => _capsule.Records(ChoiceRecorder.Door);

  [Fact]
  public void AChoice_IsOnDiskBeforeItsApplyRuns()
  {
    _capsule.Begin(42);
    var recordedAtApply = new List<int>();
    var point = Point(_ => recordedAtApply.Add(Choices().Count));

    point.Make(new PlayerChoice.StartRound(RoundMode.RepriceListings));
    point.Make(new PlayerChoice.FireStage(RoundStage.BellRun));

    Assert.Equal(new[] { 1, 2 }, recordedAtApply);
    var records = Choices();
    Assert.All(records, r => Assert.Equal("made", r.Kind));
    Assert.Equal("{\"choice\":\"StartRound\",\"mode\":\"RepriceListings\"}", records[0].Payload.GetRawText());
    Assert.Equal("{\"choice\":\"FireStage\",\"stage\":\"BellRun\"}", records[1].Payload.GetRawText());
    Assert.Empty(_logged);
  }

  [Fact]
  public void AThrowingListener_IsLogged_AndTheChoiceIsStillAppliedAndRecorded()
  {
    _capsule.Begin(42);
    var applied = new List<PlayerChoice>();
    var point = new ChoicePoint(applied.Add, (ex, m) => _logged.Add((ex, m)));
    point.Made += _ => throw new IOException("a listener broke");
    point.Made += new ChoiceRecorder(_capsule.Slot).Hear;
    var choice = new PlayerChoice.PauseRound();

    point.Make(choice);

    Assert.Same(choice, Assert.Single(applied));
    var (error, message) = Assert.Single(_logged);
    Assert.IsType<IOException>(error);
    Assert.Equal("[Choice] A choice listener threw on PauseRound - the choice is applied anyway: a listener broke", message);
    Assert.Equal("{\"choice\":\"PauseRound\"}", Assert.Single(Choices()).Payload.GetRawText());
  }

  [Fact]
  public void AnApplyThatThrows_Propagates_AndTheChoiceIsStillRecorded()
  {
    _capsule.Begin(42);
    var point = Point(_ => throw new InvalidOperationException("the press body failed"));

    var ex = Assert.Throws<InvalidOperationException>(() => point.Make(new PlayerChoice.Hold("bag:Inventory1:3:5057:False")));

    Assert.Equal("the press body failed", ex.Message);
    Assert.Equal("{\"choice\":\"Hold\",\"rowKey\":\"bag:Inventory1:3:5057:False\"}", Assert.Single(Choices()).Payload.GetRawText());
    Assert.Empty(_logged);
  }

  [Fact]
  public void AMelt_KeepsTheListItWasMadeWith_WhenTheCallersListIsEditedAfter()
  {
    _capsule.Begin(42);
    var callers = new List<DesynthItem> { new() { ItemId = 5063 }, new() { ItemId = 5064 } };
    var choice = new PlayerChoice.RunMelt(callers, allEligibleSelected: true);

    callers.Add(new DesynthItem { ItemId = 9999 });
    callers.RemoveAt(0);
    Point(_ => { }).Make(choice);

    Assert.Equal(new uint[] { 5063, 5064 }, choice.Items.Select(i => i.ItemId));
    Assert.False(choice.Items is List<DesynthItem>, "the saved list is a copy no caller can edit through");
    var payload = Assert.Single(Choices()).Payload;
    Assert.Equal("RunMelt", payload.GetProperty("choice").GetString());
    Assert.Equal(new uint[] { 5063, 5064 },
      payload.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("itemId").GetUInt32()));
    Assert.True(payload.GetProperty("allEligibleSelected").GetBoolean());
  }

  /// <summary>
  /// The walk over every sealed kind: each records a payload naming itself and holding one
  /// property per field the kind declares - so a kind added without its saved shape, or one
  /// that records as an empty object, fails here by name.
  /// </summary>
  [Fact]
  public void EveryKind_RecordsAPayload_NamingItself_AndOnePropertyPerField()
  {
    _capsule.Begin(42);
    var samples = ChoicePointTests.OneOfEach();
    var point = Point(_ => { });
    foreach (var choice in samples) point.Make(choice);

    // A kind with no saved shape stops the capsule, and the capsule's error names the kind.
    Assert.True(_capsule.Errors.Count == 0, string.Join("\n", _capsule.Errors));
    var records = Choices();
    Assert.Equal(samples.Count, records.Count);
    for (var i = 0; i < samples.Count; i++)
    {
      var kind = samples[i].GetType();
      var payload = records[i].Payload;
      Assert.Equal(JsonValueKind.Object, payload.ValueKind);
      Assert.Equal(kind.Name, payload.GetProperty("choice").GetString());
      var fields = kind.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Length;
      Assert.True(payload.EnumerateObject().Count() == 1 + fields,
        $"{kind.Name} declares {fields} fields and recorded {payload.GetRawText()}");
    }
    Assert.Equal(ChoicePointTests.Kinds().Where(k => k.IsSealed).OrderBy(k => k.Name).Select(k => k.Name),
      records.Select(r => r.Payload.GetProperty("choice").GetString()!).OrderBy(n => n, StringComparer.Ordinal));
  }

  [Fact]
  public void WithNoCapsuleOpen_NothingIsWritten_AndTheChoiceStillApplies()
  {
    var applied = 0;
    var point = Point(_ => applied++);

    point.Make(new PlayerChoice.StartRound());

    Assert.Equal(1, applied);
    Assert.Empty(Directory.GetFileSystemEntries(_capsule.Home));
    Assert.Empty(_logged);
  }

  // ==========================================================================
  // The Round's end
  // ==========================================================================

  [Fact]
  public void EndingTheCapsule_WritesRoundEndLast_AndTakesNoRecordAfter()
  {
    _capsule.Begin(42);
    Point(_ => { }).Make(new PlayerChoice.EndRound());

    _capsule.Slot.End();

    Assert.False(_capsule.Slot.IsOpen);
    Assert.False(_capsule.Slot.Append("dice", "roll", new { rolled = 1 }));
    var records = _capsule.All();
    Assert.Equal(new[] { "capsule/round-start", "choice/made", "capsule/round-end" }, records.Select(r => $"{r.Door}/{r.Kind}"));
    Assert.Equal("{\"runId\":42}", records[^1].Payload.GetRawText());
  }

  [Fact]
  public void ClosingTheCapsule_WithoutAnEnd_WritesNoRoundEnd()
  {
    _capsule.Begin(42);

    _capsule.Slot.Close(); // the plugin's dispose: the Round stops, and a restore continues it

    Assert.Equal(new[] { "round-start" }, _capsule.All().Select(r => r.Kind));
  }
}
