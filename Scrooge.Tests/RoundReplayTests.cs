using System.Text.Json;
using Scrooge.Recording;
using Scrooge.Replaying;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The stepped replay (round capsule 8c) on a small capsule made here through the REAL recording
/// doors (never a real one: spec ruling 16), stepped through a fake host that writes down what
/// it was asked. The host's work is the plugin's own (the bench proves it on a real Round); what
/// these pin is the stepper: what each record makes it ask, in what order, through the real
/// completion hub, with which pictures, and that the same capsule gives the same decision log.
/// </summary>
[Collection(RunFlowHubCollection.Name)]
public sealed class RoundReplayTests : IDisposable
{
  private const string Row = "bag:Inventory1:3:5057:False";

  private readonly TestCapsule _capsule = new();
  private readonly List<string> _heard = [];

  public RoundReplayTests()
  {
    RunFlow.Clear();
    RunFlow.Completed += Heard;
  }

  public void Dispose()
  {
    RunFlow.Completed -= Heard;
    RunFlow.Clear();
    _capsule.Dispose();
  }

  private void Heard(RunCompletion c) => _heard.Add($"heard {c.Kind} {c.Outcome}");

  /// <summary>
  /// One small Round: started by the press with Recon skipped, a pinch started by the flow, one
  /// pricing pass that wrote its ask and closed the panel, the pinch's end, a ruling, the hinge
  /// commit (whose apply clears the bags' occupancy, as the real one asks the Actor while it
  /// applies), and the Round's end.
  /// </summary>
  private void RecordRound(TimeSpan? beforeRuling = null, TimeSpan? beforeEnd = null)
  {
    var actor = new RecordingActor(new FakeActor { PanelReady = true }, _capsule.Slot);
    var choices = new ChoiceRecorder(_capsule.Slot);
    var completions = new CompletionRecorder(_capsule.Slot);
    _capsule.Begin(42, mode: RoundMode.RepriceListings);
    actor.StartPinch();
    CapsuleWrites.Write(_capsule.Slot, PricingRecorder.Door, PricingRecorder.PassKind, new
    {
      mode = RunMode.Pinch, rawName = "Darksteel Ore", cleanName = "Darksteel Ore", panel = (object?)null,
      panelAsk = 1_500, item = (object?)null, hotKeyPrice = (int?)null, boardTotal = (int?)null, roundRunId = 42L,
    });
    actor.WriteAsk(1_499);
    actor.ClosePanel(true);
    completions.Hear(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 1)));
    if (beforeRuling is { } wait)
    {
      // A settings save halfway through the wait: a record that does not end the screen.
      _capsule.Clock.Advance(wait / 2);
      CapsuleWrites.Write(_capsule.Slot, Capsule.CapsuleDoor, Capsule.SettingsKind, new { });
      _capsule.Clock.Advance(wait - wait / 2);
    }
    choices.Hear(new PlayerChoice.RuleRow(Row, RoutingExit.List));
    choices.Hear(new PlayerChoice.CommitHinge());
    actor.ClearOccupancyThen("melt", () => { }, _ => { });
    if (beforeEnd is { } tail) _capsule.Clock.Advance(tail);
    _capsule.Slot.End();
  }

  private (RoundReplay Replay, FakeReplayHost Host) Replay(IReadOnlyDictionary<long, string?>? given = null, Action<ReplaySession>? firstTick = null, bool hand = false)
  {
    var session = ReplaySession.Open(_capsule.Folder);
    var host = new FakeReplayHost(session, firstTick ?? (s => s.Actor.StartPinch()), _heard);
    return (new RoundReplay(session, host, given, hand), host);
  }

  /// <summary>Every step of a hand replay to its end, Step pressed at each wait (nothing else pressed).</summary>
  private static List<ReplayStep> AllByHand(RoundReplay replay)
  {
    var steps = new List<ReplayStep> { replay.Open() };
    while (replay.Step() is { } step) steps.Add(step);
    return steps;
  }

  private static List<ReplayStep> All(RoundReplay replay)
  {
    var steps = new List<ReplayStep> { replay.Open() };
    steps.AddRange(replay.RunTo(null));
    return steps;
  }

  private long SeqOf(string choice)
    => _capsule.Records(ChoiceRecorder.Door).Single(r => r.Payload.GetProperty("choice").GetString() == choice).Seq;

  [Fact]
  public void EachRecord_AsksTheHostWhatItWas_InStreamOrder_AndEachEndIsReportedThroughTheHub()
  {
    RecordRound();
    var (replay, host) = Replay();

    var steps = All(replay);

    // One tick per step, after the step's own work: the open's tick fires the pinch (the flow
    // asks the Actor, and the host hears every act it takes, the stage's start opening its run);
    // the pass applies on its record, its ask and close through the Actor; the end closes the
    // run, and the hub raises it at the next pump, which is that same step's tick.
    Assert.Equal(
    [
      "begin Press", "tick", "acted start-pinch",
      "tick",
      "pass Darksteel Ore", "acted write-ask", "acted close-panel", "tick",
      "tick",
      "tick",
      "ending Pinch Complete 1", "tick", "heard Pinch Complete",
      $"choose {{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"List\"}}", "tick",
      "choose {\"choice\":\"CommitHinge\"}", "acted clear-occupancy", "tick",
      "tick",
      "tick",
    ], host.Asked);
    Assert.Null(replay.Step());
    Assert.DoesNotContain(steps, s => s.Stopped);
  }

  [Fact]
  public void APicture_IsTakenAtTheStart_AtEachChoice_AtEachStagesEnd_AndAtTheRoundsEnd()
  {
    RecordRound();
    var (replay, _) = Replay();

    var pictures = All(replay).Where(s => s.Picture).Select(s => s.What).ToList();

    Assert.Equal(["start", "completed-Pinch", "choice-RuleRow", "choice-CommitHinge", "end"], pictures);
  }

  [Fact]
  public void TheDecisionLog_NamesEachActThePass_TheChoices_AndTheEnd_HeadedByItsRecord()
  {
    RecordRound();
    var (replay, _) = Replay();

    var lines = All(replay).SelectMany(s => s.Lines).ToList();
    var pinch = _capsule.Records(RecordingActor.Door).Single(r => r.Kind == RecordingActor.StartPinchKind).Seq;
    var pass = _capsule.Records(PricingRecorder.Door).Single().Seq;

    Assert.Equal("#1 round-start: Round 42, started by Press, mode RepriceListings", lines[0]);
    Assert.Contains($"#1 act: start-pinch {{}} (record {pinch})", lines);
    Assert.Contains($"#{pass} pass Darksteel Ore: decided", lines);
    Assert.Contains($"#{pass} act: write-ask {{\"price\":1499,\"answer\":true}} (record {pass + 1})", lines);
    Assert.Contains(lines, l => l.EndsWith("completed: Pinch Complete, 1 items"));
    Assert.Contains($"#{SeqOf("RuleRow")} choice: {{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"List\"}}", lines);
    Assert.EndsWith("round-end: Round 42", lines[^1]);
  }

  [Fact]
  public void ARetainersSaleHistory_IsHandedToTheHost_AtItsPlace_AfterThePassesAtThatRetainer_AndSaid()
  {
    // As the pinch does it: the retainer's pass, then its Sale History opens and the game hands
    // the sales over (Draw and Drive ticket 2), then the pinch ends.
    var actor = new RecordingActor(new FakeActor { PanelReady = true }, _capsule.Slot);
    var sales = new SaleHistoryRecorder(_capsule.Slot);
    var completions = new CompletionRecorder(_capsule.Slot);
    _capsule.Begin(42);
    actor.StartPinch();
    CapsuleWrites.Write(_capsule.Slot, PricingRecorder.Door, PricingRecorder.PassKind, new
    {
      mode = RunMode.Pinch, rawName = "Darksteel Ore", cleanName = "Darksteel Ore", panel = (object?)null,
      panelAsk = 1_500, item = (object?)null, hotKeyPrice = (int?)null, boardTotal = (int?)null, roundRunId = 42L,
    });
    actor.WriteAsk(1_499);
    actor.ClosePanel(true);
    sales.Handed("Retainer A", [new SaleHistoryEntry(5057, true, 2, 2_198, 1_794_160_949, "Rich Buyer", false)]);
    completions.Hear(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 1)));
    _capsule.Slot.End();
    var (replay, host) = Replay();

    var lines = All(replay).SelectMany(s => s.Lines).ToList();

    Assert.Equal(
    [
      "begin Press", "tick", "acted start-pinch",
      "tick",
      "pass Darksteel Ore", "acted write-ask", "acted close-panel", "tick",
      "tick",
      "tick",
      "sale history Retainer A [5057 True 2 2198 1794160949 Rich Buyer False]", "tick",
      "ending Pinch Complete 1", "tick", "heard Pinch Complete",
      "tick",
    ], host.Asked);
    var seq = _capsule.Records(SaleHistoryRecorder.Door).Single().Seq;
    Assert.Contains($"#{seq} sale history: Retainer A, 1 sale handed over", lines);
  }

  [Fact]
  public void TheSameCapsule_ReplayedTwice_GivesTheSameDecisionLog_StepForStep()
  {
    RecordRound();

    var first = All(Replay().Replay).Select(s => (s.Seq, s.What, string.Join("\n", s.Lines), s.Picture)).ToList();
    var second = All(Replay().Replay).Select(s => (s.Seq, s.What, string.Join("\n", s.Lines), s.Picture)).ToList();

    Assert.Equal(first, second);
  }

  [Fact]
  public void AGivenChoice_IsMadeInPlaceOfTheRecordedOne_AndSaidSo_AndANullDropsOne()
  {
    RecordRound();
    var given = new Dictionary<long, string?>
    {
      [SeqOf("RuleRow")] = $"{{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"Gc\"}}",
      [SeqOf("CommitHinge")] = null,
    };
    var (replay, host) = Replay(given);

    var steps = All(replay);

    Assert.Contains($"choose {{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"Gc\"}}", host.Asked);
    Assert.DoesNotContain(host.Asked, a => a.Contains("CommitHinge"));
    var lines = steps.SelectMany(s => s.Lines).ToList();
    Assert.Contains(lines, l => l.Contains("\"exit\":\"Gc\"} given, in place of the recorded") && l.Contains("\"exit\":\"List\""));
    Assert.Contains(lines, l => l.Contains("the recorded {\"choice\":\"CommitHinge\"} is dropped (given)"));
    Assert.Equal(["start", "completed-Pinch", "choice-RuleRow", "choice-dropped", "end"],
      steps.Where(s => s.Picture).Select(s => s.What).ToList());
  }

  [Fact]
  public void ByHand_ARecordedChoiceWaits_MakingNothing_AndStepThereTakesTheRecordedOne_AsTheRunDoes()
  {
    RecordRound();
    var (run, runHost) = Replay();
    var runSteps = All(run);
    var (hand, host) = Replay(hand: true);

    hand.Open();
    var asked = host.Asked.Count;
    ReplayStep? waiting;
    while ((waiting = hand.Step()) is { } step && !step.What.StartsWith("waiting-")) asked = host.Asked.Count;

    // Standing on the ruling: the step that waits asks the host nothing (no choice, no tick), draws
    // no picture of its own, and the replay says what the Round chose there.
    Assert.Equal(("waiting-RuleRow", false), (waiting!.What, waiting.Picture));
    Assert.Equal(asked, host.Asked.Count);
    Assert.Empty(waiting.Lines);
    Assert.Equal($"{{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"List\"}}", hand.Waiting);

    // Step at each wait: the same asks, the same pictures and the same decision log as the run.
    var (again, againHost) = Replay(hand: true);
    var handSteps = AllByHand(again);
    Assert.Equal(runHost.Asked, againHost.Asked);
    Assert.Equal(runSteps.Where(s => s.Picture).Select(s => (s.Seq, s.What)), handSteps.Where(s => s.Picture).Select(s => (s.Seq, s.What)));
    Assert.Equal(runSteps.SelectMany(s => s.Lines), handSteps.SelectMany(s => s.Lines));
    Assert.Null(again.Waiting);
  }

  [Fact]
  public void ByHand_APressWhileAChoiceWaits_IsTheChoice_AndAPressUnlikeTheRoundsIsSaidAsADeparture()
  {
    RecordRound();
    var (hand, host) = Replay(hand: true);
    hand.Open();
    while (hand.Step() is { } step && !step.What.StartsWith("waiting-")) { }

    host.Press(new PlayerChoice.RuleRow(Row, RoutingExit.Gc));
    var pressed = hand.Step()!;

    // The window made it (its own press); the replay made nothing of its own, ticked once, and the
    // step finishes the choice as the run's would, a picture on the recorded choice's record.
    Assert.Equal([$"pressed {{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"Gc\"}}", "tick"], host.Asked.TakeLast(2));
    Assert.DoesNotContain(host.Asked, a => a.StartsWith("choose"));
    Assert.Equal((SeqOf("RuleRow"), "choice-RuleRow", true), (pressed.Seq, pressed.What, pressed.Picture));
    Assert.Equal(
      $"#{SeqOf("RuleRow")} choice: {{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"Gc\"}} pressed, departing from the recorded {{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"List\"}}",
      Assert.Single(pressed.Lines));
    Assert.Null(hand.Waiting);
    // The step names the press, so a hand replay can carry it when it is replayed again (Back).
    Assert.Equal($"{{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"Gc\"}}", pressed.Pressed);
  }

  [Fact]
  public void ByHand_TheWaitingChoice_IsSaidInWords_ByTheRowsDrawnName_AndHowFarIntoTheRoundItStands()
  {
    RecordRound(beforeRuling: TimeSpan.FromSeconds(161));
    var (hand, host) = Replay(hand: true);
    ((FakeChoiceRows)host.Rows).Names[Row] = "Darksteel Ore";
    hand.Open();
    Assert.Null(hand.WaitingWords);
    Assert.Equal(TimeSpan.Zero, hand.IntoTheRound);
    while (hand.Step() is { } step && !step.What.StartsWith("waiting-")) { }

    // The player's words: the row by the name the window draws, the exit by its column's word;
    // the decision log's shape is untouched (the run compares it byte for byte).
    Assert.Equal("Darksteel Ore -> List", hand.WaitingWords);
    Assert.Equal($"{{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"List\"}}", hand.Waiting);
    Assert.Equal(TimeSpan.FromSeconds(161), hand.IntoTheRound);

    hand.Step();
    Assert.Null(hand.WaitingWords);
  }

  [Fact]
  public void EachStep_SaysHowLongTheGameHeldItsScreen_UntilTheNextActChoiceOrEnd()
  {
    RecordRound(beforeRuling: TimeSpan.FromSeconds(161), beforeEnd: TimeSpan.FromSeconds(30));
    var (replay, _) = Replay();

    var held = All(replay).Where(s => s.Picture).ToDictionary(s => s.What, s => s.Held);

    // The pinch's end sat until the ruling (the settings save between does not end a screen); the
    // ruling until the hinge commit, the same instant; the commit asks its own occupancy clear, which
    // its step takes and already shows, so its screen sat until the Round's end; the end has no next.
    Assert.Equal(TimeSpan.FromSeconds(161), held["completed-Pinch"]);
    Assert.Equal(TimeSpan.Zero, held["choice-RuleRow"]);
    Assert.Equal(TimeSpan.FromSeconds(30), held["choice-CommitHinge"]);
    Assert.Null(held["end"]);
  }

  [Fact]
  public void ByHand_AWaitingChoiceOnARowTheBoardDoesNotHold_IsSaidAsMissing_WithItsKey()
  {
    RecordRound();
    var (hand, _) = Replay(hand: true);
    hand.Open();
    while (hand.Step() is { } step && !step.What.StartsWith("waiting-")) { }

    Assert.Equal($"a row the board does not hold now ({Row}) -> List", hand.WaitingWords);
  }

  [Fact]
  public void EveryChoiceKind_IsSaidInWords_NeverAsItsSavedShape_NorByARowKey()
  {
    var rows = new FakeChoiceRows();
    foreach (var choice in ChoicePointTests.OneOfEach())
    {
      var saved = JsonSerializer.SerializeToElement(ChoiceRecorder.SavedShape(choice), CapsuleWrites.Json);
      if (saved.TryGetProperty("rowKey", out var key)) rows.Names[key.GetString()!] = "Some Item @ Some Retainer";

      var words = ChoiceWords.Say(saved, rows.RowName);

      Assert.NotEqual(saved.GetRawText(), words);
      Assert.DoesNotContain("{", words);
      Assert.DoesNotContain(":", words);
      if (saved.TryGetProperty("rowKey", out _)) Assert.StartsWith("Some Item @ Some Retainer -> ", words);
    }
  }

  [Fact]
  public void AKnownChoiceMissingAField_IsSaidAsItsSavedShape_AndWhy_NeverSilently()
  {
    var saved = JsonSerializer.SerializeToElement(new { choice = "RuleRow", rowKey = Row }, CapsuleWrites.Json);

    var words = ChoiceWords.Say(saved, _ => "Darksteel Ore");

    Assert.StartsWith($"{saved.GetRawText()} (not said in words: ", words);
  }

  [Fact]
  public void AChoiceOfNoKnownKind_IsSaidAsItsSavedShape()
  {
    var saved = JsonSerializer.SerializeToElement(new { choice = "PressTheBigRedButton" }, CapsuleWrites.Json);

    Assert.Equal(saved.GetRawText(), ChoiceWords.Say(saved, _ => null));
  }

  [Fact]
  public void LegacyStartRoundChoice_WithoutMode_ReadsAsFullRound_AndWordsAreStartRound()
  {
    var saved = JsonSerializer.SerializeToElement(new { choice = "StartRound" }, CapsuleWrites.Json);

    var choice = RecordedChoice.Read(saved, new FakeChoiceRows());

    Assert.Equal(new PlayerChoice.StartRound(RoundMode.FullRound), choice);
    Assert.Equal("Start Round", ChoiceWords.Say(saved, _ => null));
  }

  [Fact]
  public void Open_ToleratesLegacyRoundStartPayload_WithSkippedAndNoMode()
  {
    RecordRound();
    var streamPath = Path.Combine(_capsule.Folder, Capsule.StreamFile);
    var lines = File.ReadAllLines(streamPath);
    lines[0] = lines[0].Replace("\"mode\":\"RepriceListings\"", "\"skipped\":[\"Recon\"]");
    File.WriteAllLines(streamPath, lines);

    var (replay, host) = Replay();
    var open = replay.Open();

    Assert.Equal("start", open.What);
    Assert.Contains("#1 round-start: Round 42, started by Press, mode FullRound, skipped Recon", open.Lines);
    Assert.Equal(["begin Press", "tick", "acted start-pinch"], host.Asked);
  }

  [Fact]
  public void APeeksUnknownRowKey_IsRefusedListingEveryRowTheBoardHolds_ByKeyAndDrawnName_SortedByName()
  {
    var refusal = ChoiceWords.NoRow("bag:Inventory2:5:4811:False",
    [
      ("bag:Inventory2:5:48112:False", "Hingan Wall Cabinet"),
      ("bag:Inventory1:3:5057:True", "Darksteel Ore HQ"),
      ("bag:Inventory1:2:5057:False", "Darksteel Ore"),
    ]);

    Assert.Equal(
      new[]
      {
        "no board row bag:Inventory2:5:4811:False on the board the Rounds window last drew; it holds 3 rows:",
        "  bag:Inventory1:2:5057:False  Darksteel Ore",
        "  bag:Inventory1:3:5057:True  Darksteel Ore HQ",
        "  bag:Inventory2:5:48112:False  Hingan Wall Cabinet",
      },
      refusal.Split(Environment.NewLine));
  }

  [Fact]
  public void APeeksRowKey_OnAnEmptyBoard_IsRefusedSayingWhereBoardRowsDraw()
  {
    Assert.Equal(
      "no board row bag:Inventory1:3:5057:False on the board the Rounds window last drew; it holds none (board rows draw only during Review)",
      ChoiceWords.NoRow(Row, []));
  }

  [Fact]
  public void ByHand_APressCarriedBack_IsMadeOnItsRecordAndSaidAsThePlayersDeparture_WithoutWaiting()
  {
    RecordRound();
    var departure = $"{{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"Gc\"}}";
    var (hand, host) = Replay(new Dictionary<long, string?> { [SeqOf("RuleRow")] = departure }, hand: true);

    var steps = AllByHand(hand);

    // The carried press is made where it was pressed, with no wait there; the hinge still waits.
    Assert.DoesNotContain(steps, s => s.What == "waiting-RuleRow");
    Assert.Contains(steps, s => s.What == "waiting-CommitHinge");
    var made = steps.Single(s => s.What == "choice-RuleRow");
    Assert.Equal(SeqOf("RuleRow"), made.Seq);
    Assert.Equal(departure, made.Pressed);
    Assert.Contains($"choose {departure}", host.Asked);
    Assert.Equal(
      $"#{SeqOf("RuleRow")} choice: {departure} pressed, departing from the recorded {{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"List\"}}",
      Assert.Single(made.Lines));
  }

  [Fact]
  public void ByHand_PressesCarriedBack_ThatMatchTheRounds_GiveTheRunsDecisionLogAndPictures()
  {
    RecordRound();
    var runSteps = All(Replay().Replay);
    var carried = new Dictionary<long, string?>
    {
      [SeqOf("RuleRow")] = $"{{\"choice\":\"RuleRow\",\"rowKey\":\"{Row}\",\"exit\":\"List\"}}",
      [SeqOf("CommitHinge")] = "{\"choice\":\"CommitHinge\"}",
    };

    var handSteps = AllByHand(Replay(carried, hand: true).Replay);

    Assert.Equal(runSteps.SelectMany(s => s.Lines), handSteps.SelectMany(s => s.Lines));
    Assert.Equal(runSteps.Where(s => s.Picture).Select(s => (s.Seq, s.What)), handSteps.Where(s => s.Picture).Select(s => (s.Seq, s.What)));
  }

  [Fact]
  public void ByHand_PressingWhatTheRoundPressed_GivesTheRunsDecisionLogAndPictures()
  {
    RecordRound();
    var runSteps = All(Replay().Replay);
    var (hand, host) = Replay(hand: true);

    var handSteps = new List<ReplayStep> { hand.Open() };
    while (hand.Step() is { } step)
    {
      handSteps.Add(step);
      if (step.What == "waiting-RuleRow") host.Press(new PlayerChoice.RuleRow(Row, RoutingExit.List));
      if (step.What == "waiting-CommitHinge") host.Press(new PlayerChoice.CommitHinge());
    }

    Assert.Equal(runSteps.SelectMany(s => s.Lines), handSteps.SelectMany(s => s.Lines));
    Assert.Equal(runSteps.Where(s => s.Picture).Select(s => (s.Seq, s.What)), handSteps.Where(s => s.Picture).Select(s => (s.Seq, s.What)));
  }

  [Fact]
  public void ByHand_PressingWhatTheRoundPressed_SaysTheHostsReadyingLines_AsTheRunDoes()
  {
    // A melt's Run says the preview's checks against Scrooge's pre-selection whether the replay
    // makes it or the player presses it: a press like the Round's gives the run's decision log.
    RecordRound();
    var (run, runHost) = Replay();
    runHost.ReadyingSays["CommitHinge"] = ["readied: the screen the hinge commit is pressed on"];
    var runLines = All(run).SelectMany(s => s.Lines).ToList();
    var (hand, host) = Replay(hand: true);
    host.ReadyingSays["CommitHinge"] = ["readied: the screen the hinge commit is pressed on"];

    var handSteps = new List<ReplayStep> { hand.Open() };
    while (hand.Step() is { } step)
    {
      handSteps.Add(step);
      if (step.What == "waiting-RuleRow") host.Press(new PlayerChoice.RuleRow(Row, RoutingExit.List));
      if (step.What == "waiting-CommitHinge") host.Press(new PlayerChoice.CommitHinge());
    }

    Assert.Contains(runLines, l => l.EndsWith("readied: the screen the hinge commit is pressed on"));
    Assert.Equal(runLines, handSteps.SelectMany(s => s.Lines));
  }

  [Fact]
  public void ByHand_APressWhereNoChoiceWaits_IsAppliedAndSaidAsOneTheRoundNeverMade()
  {
    RecordRound();
    var (hand, host) = Replay(hand: true);
    hand.Open();

    host.Press(new PlayerChoice.PauseRound());
    Assert.True(hand.PressHeard);
    var pressed = hand.Step()!;

    Assert.Equal(["pressed {\"choice\":\"PauseRound\"}", "tick"], host.Asked.TakeLast(2));
    Assert.Equal((1L, "press-PauseRound", true), (pressed.Seq, pressed.What, pressed.Picture));
    Assert.Equal("#1 choice: {\"choice\":\"PauseRound\"} pressed where the Round made no choice", Assert.Single(pressed.Lines));
    Assert.False(hand.PressHeard);

    // The replay goes on from where it stood: the next step is the record after the start.
    Assert.Equal(2L, hand.Step()!.Seq);
  }

  [Fact]
  public void ByHand_APressPastTheRoundsEnd_IsStillSaid()
  {
    RecordRound();
    var (hand, host) = Replay(hand: true);
    AllByHand(hand);

    host.Press(new PlayerChoice.DismissReport());
    var pressed = hand.Step();

    Assert.NotNull(pressed);
    Assert.Equal("press-DismissReport", pressed!.What);
    Assert.EndsWith("choice: {\"choice\":\"DismissReport\"} pressed where the Round made no choice", Assert.Single(pressed.Lines));
    Assert.Null(hand.Step());
  }

  [Fact]
  public void AChoiceGivenWhereTheRoundMadeNone_IsRefusedBeforeTheReplayOpens()
  {
    RecordRound();
    var session = ReplaySession.Open(_capsule.Folder);

    var ex = Assert.Throws<ArgumentException>(() => new RoundReplay(session, new FakeReplayHost(session, _ => { }, _heard),
      new Dictionary<long, string?> { [1] = "{\"choice\":\"CommitHinge\"}" }));

    Assert.Contains("record 1, which is not a choice the Round recorded", ex.Message);
  }

  [Fact]
  public void AnActTheRoundNeverMade_StopsTheReplay_TheStepSaysSo_AndNothingStepsAfter()
  {
    RecordRound();
    var (replay, host) = Replay(firstTick: s => s.Actor.StartRecon(bypassFreshness: false));

    var steps = All(replay);

    var stop = Assert.Single(steps, s => s.Stopped);
    Assert.Same(stop, steps[^1]);
    Assert.True(stop.Picture);
    Assert.Contains(stop.Lines, l => l.StartsWith("#1 STOPPED: The replay stopped at Round time") && l.Contains("the actor door was asked to start-recon"));
    Assert.Null(replay.Step());
    Assert.DoesNotContain(host.Asked, a => a.StartsWith("pass"));
  }

  [Fact]
  public void AHostCallThatThrows_IsADecisionLine_AndTheReplayGoesOn()
  {
    RecordRound();
    var (replay, host) = Replay();
    host.ChooseThrows = "a press named board row " + Row + ", which this frame's board does not hold";

    var steps = All(replay);

    var lines = steps.SelectMany(s => s.Lines).ToList();
    Assert.Contains(lines, l => l.Contains("the recorded RuleRow threw: InvalidOperationException: a press named board row"));
    Assert.Equal("end", steps[^1].What);
  }

  [Fact]
  public void TheHostsReadyingLines_AreSaidAfterTheChoice_AndBeforeTheActsItsApplyAsks()
  {
    // A melt's Run readies the preview's checks before it is made (MeltChecks): its lines belong
    // to the press, so they come between the choice's line and the acts the apply asks.
    RecordRound();
    var (replay, host) = Replay();
    host.ReadyingSays["CommitHinge"] = ["readied: the screen the hinge commit is pressed on"];

    var commit = All(replay).Single(s => s.What == "choice-CommitHinge");

    var choice = commit.Lines.ToList().FindIndex(l => l.EndsWith("choice: {\"choice\":\"CommitHinge\"}"));
    Assert.True(choice >= 0, string.Join(" | ", commit.Lines));
    Assert.EndsWith("readied: the screen the hinge commit is pressed on", commit.Lines[choice + 1]);
    Assert.Contains("act: clear-occupancy", commit.Lines[choice + 2]);
  }

  [Fact]
  public void EveryChoiceKind_ReadsBackFromItsSavedShape_AsTheChoiceItWas_AskingTheRowsForTheLiveObjects()
  {
    var samples = ChoicePointTests.OneOfEach();
    var rows = new FakeChoiceRows();
    foreach (var choice in samples)
    {
      if (choice is PlayerChoice.StageVerb s) rows.Items[BoardKeys.Listed(s.Item)] = s.Item;
      if (choice is PlayerChoice.UnstageVerb u) rows.Items[BoardKeys.Listed(u.Item)] = u.Item;
    }

    foreach (var choice in samples)
    {
      var saved = JsonSerializer.SerializeToElement(ChoiceRecorder.SavedShape(choice), CapsuleWrites.Json);
      var read = RecordedChoice.Read(saved, rows);

      Assert.Equal(choice.GetType(), read.GetType());
      Assert.Equal(saved.GetRawText(), JsonSerializer.Serialize(ChoiceRecorder.SavedShape(read), CapsuleWrites.Json));
      if (choice is PlayerChoice.StageVerb sv) Assert.Same(sv.Item, ((PlayerChoice.StageVerb)read).Item);
      if (choice is PlayerChoice.UnstageVerb uv) Assert.Same(uv.Item, ((PlayerChoice.UnstageVerb)read).Item);
    }
  }

  [Fact]
  public void ARecordedChoiceOfNoKnownKind_IsRefusedNamingItsRecord()
  {
    _capsule.Begin(42);
    CapsuleWrites.Write(_capsule.Slot, ChoiceRecorder.Door, ChoiceRecorder.Kind, new { choice = "PressTheBigRedButton" });
    var record = _capsule.Records(ChoiceRecorder.Door).Single();

    var ex = Assert.Throws<InvalidOperationException>(() => RecordedChoice.Read(record, new FakeChoiceRows()));

    Assert.Equal($"record {record.Seq}: the choice {{\"choice\":\"PressTheBigRedButton\"}} does not read back as a choice: no choice is named 'PressTheBigRedButton'", ex.Message);
  }

  private const string Case = "bag:Inventory2:0:46524:False";
  private const string HeldCase = "bag:Inventory2:1:34836:False";

  [Theory]
  [InlineData("Melt", "Desynth")]
  [InlineData("PullAndVendor", "Vendor")]
  [InlineData("Churn", "Gc")]
  [InlineData("List", "List")]
  public void LegacyWalkVerdict_ReadsBackAsRuleRow_AndWordsHaveCleanExit(string legacyPile, string expectedExitName)
  {
    var expectedExit = Enum.Parse<RoutingExit>(expectedExitName);
    var saved = JsonSerializer.SerializeToElement(
      new { choice = "WalkVerdict", rowKey = Case, pile = legacyPile }, CapsuleWrites.Json);

    var choice = RecordedChoice.Read(saved, new FakeChoiceRows());

    var rule = Assert.IsType<PlayerChoice.RuleRow>(choice);
    Assert.Equal(Case, rule.RowKey);
    Assert.Equal(expectedExit, rule.Exit);

    var words = ChoiceWords.Say(saved, _ => "Historia Robe of Healing");
    Assert.StartsWith("Historia Robe of Healing -> ", words);
    Assert.DoesNotContain("{", words);
  }

  [Fact]
  public void LegacyStageVerb_WithPileField_ReadsBackIntoStandingCall()
  {
    var item = new PricingItem { ItemId = 5057, RetainerName = "RetainerA" };
    var rows = new FakeChoiceRows();
    rows.Items[Row] = item;

    var saved = JsonSerializer.SerializeToElement(
      new { choice = "StageVerb", rowKey = Row, action = "Vendor", pile = "PullAndVendor" },
      CapsuleWrites.Json);

    var choice = RecordedChoice.Read(saved, rows);

    var staged = Assert.IsType<PlayerChoice.StageVerb>(choice);
    Assert.Same(item, staged.Item);
    Assert.Equal(StandingAction.Vendor, staged.Action);
    Assert.Equal(StandingCall.PullToVendor, staged.Call);
  }

  [Fact]
  public void SingleScreenReview_NeedsNoCasePageTurns()
  {
    RecordRound();
    var (replay, host) = Replay();

    var steps = All(replay);

    Assert.DoesNotContain(steps, s => s.What.StartsWith("case-"));
    Assert.DoesNotContain(host.Asked, a => a.StartsWith("turn"));
    Assert.Null(RoundReplay.CaseKey(new PlayerChoice.RuleRow(Case, RoutingExit.List)));
    Assert.Null(RoundReplay.CaseKey(new PlayerChoice.Hold(HeldCase)));
  }

  /// <summary>Writes down what the stepper asks; its pass asks the Actor what a real apply asks (the ask, the close).</summary>
  private sealed class FakeReplayHost(ReplaySession session, Action<ReplaySession> firstTick, List<string> heard) : IRoundReplayHost
  {
    private bool _ticked;

    internal List<string> Asked { get; } = [];

    internal string? ChooseThrows { get; set; }

    public IChoiceRows Rows { get; } = new FakeChoiceRows();

    public void Begin(RoundStartedBy startedBy)
      => Asked.Add($"begin {startedBy}");

    public void Board(CapsuleRecord record) => Asked.Add("board");

    public void Settings(CapsuleRecord record) => Asked.Add("settings");

    public void SaleHistory(SaleHistoryRecorder.HandOff handOff)
      => Asked.Add($"sale history {handOff.Retainer} [{string.Join("; ", handOff.Sales.Select(s => $"{s.ItemId} {s.IsHq} {s.Quantity} {s.TotalGil} {s.SoldAt} {s.Buyer} {s.Mannequin}"))}]");

    public IReadOnlyList<string> Pass(RecordedPass pass)
    {
      Asked.Add($"pass {pass.CleanName}");
      session.Actor.WriteAsk(1_499);
      session.Actor.ClosePanel(true);
      return [$"pass {pass.CleanName}: decided"];
    }

    /// <summary>Every choice the choice point makes, the replay's own included, as the window's point raises it.</summary>
    public event Action<PlayerChoice>? Pressed;

    /// <summary>
    /// A press in the window: the choice point hears it, then applies it right there, in the
    /// window's frame (which this host writes down, and which asks the Actor what the apply asks).
    /// </summary>
    internal void Press(PlayerChoice choice)
    {
      Pressed?.Invoke(choice);
      Asked.Add($"pressed {JsonSerializer.Serialize(ChoiceRecorder.SavedShape(choice), CapsuleWrites.Json)}");
      Apply(choice);
    }

    /// <summary>The lines <see cref="Readying"/> answers for a choice of the kind named; none for any other.</summary>
    internal Dictionary<string, IReadOnlyList<string>> ReadyingSays { get; } = [];

    public IReadOnlyList<string> Readying(PlayerChoice choice)
      => ReadyingSays.TryGetValue(choice.GetType().Name, out var lines) ? lines : [];

    /// <summary>The cases not on screen, by row key, each with where it stands; a turn puts it on screen.</summary>
    internal Dictionary<string, CaseTurn> OffScreen { get; } = [];

    public CaseTurn? TurnToCase(string rowKey)
    {
      Asked.Add($"turn {rowKey}");
      return OffScreen.Remove(rowKey, out var turn) ? turn : null;
    }

    public void Choose(PlayerChoice choice)
    {
      if (ChooseThrows is { } message) throw new InvalidOperationException(message);
      Pressed?.Invoke(choice);
      Asked.Add($"choose {JsonSerializer.Serialize(ChoiceRecorder.SavedShape(choice), CapsuleWrites.Json)}");
      Apply(choice);
    }

    /// <summary>What a choice's apply asks the Actor, as a real one does while it applies: the hinge commit clears the bags' occupancy.</summary>
    private void Apply(PlayerChoice choice)
    {
      if (choice is PlayerChoice.CommitHinge) session.Actor.ClearOccupancyThen("melt", () => { }, _ => { });
    }

    public void Acted(CapsuleRecord act) => Asked.Add($"acted {act.Kind}");

    public void StageEnding(RunCompletion completion)
      => Asked.Add($"ending {completion.Kind} {completion.Outcome} {completion.Facts.ItemsProcessed}");

    public void Tick()
    {
      Asked.Add("tick");
      var before = heard.Count;
      RunFlow.Pump();
      Asked.AddRange(heard.Skip(before));
      if (_ticked) return;
      _ticked = true;
      firstTick(session);
    }
  }

  private sealed class FakeChoiceRows : IChoiceRows
  {
    internal Dictionary<string, PricingItem> Items { get; } = [];

    public PricingItem StandingItem(string rowKey) => Items[rowKey];

    internal Dictionary<string, string> Names { get; } = [];

    public string? RowName(string rowKey) => Names.GetValueOrDefault(rowKey);
  }
}
