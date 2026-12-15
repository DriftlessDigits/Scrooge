using System.Text.Json;
using Scrooge.Recording;
using Scrooge.Rounds;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// RECORDING NEVER CHANGES A DECISION (round capsule 7, part 4 - seam 4, agreed with the
/// maintainer): the same Round driven twice through <see cref="RoundFlow"/> over the same
/// fakes - once plain, once with the Viewer and the Actor wrapped in their recording doors,
/// the choice and completion recorders listening, and the capsule begun the way the live
/// conductor begins it - asks the Actor for the same acts in the same order and leaves the
/// same marks, tally and ending. The plain run is the reference; the recorded run must match
/// it, and its capsule must actually hold the game state, the acts, the choices and the
/// completions, or the equality would prove nothing.
///
/// <para><b>The capsule opens at the start, not before the press</b>, as it does live: the
/// choice point tells the recorder before it applies, and applying Start Round is what begins
/// the capsule - so the press and the skips set before it never reach the choice stream, and
/// the capsule's round-start record carries them instead.</para>
///
/// <para>The completion hub is one static queue, so this shares the hub's non-parallel
/// collection. The choices go through a real <see cref="ChoicePoint"/> whose applier does
/// what the conductor's presses do to the flow's cursor, the skips and the Actor (the
/// conductor itself is not test-linked).</para>
/// </summary>
[Collection(RunFlowHubCollection.Name)]
public sealed class RecordedRoundFlowTests : IDisposable
{
  private readonly TestCapsule _capsule = new();

  public RecordedRoundFlowTests() => RunFlow.Clear();

  public void Dispose()
  {
    RunFlow.Clear();
    _capsule.Dispose();
  }

  /// <summary>One Round, its fakes, and (recorded) the doors wrapped and the recorders on.</summary>
  private sealed class RoundRun
  {
    private readonly RoundPlan _round = new();
    private readonly FakeActor _actor = new();
    private readonly FakeRoundHost _host = new();
    private readonly FakeRoundBoard _board = new();
    private readonly FakeGame _world = new() { GcSupplyTab = RoundLocation.ExpertDeliveryTab };
    private readonly RoundFlow _flow;
    private readonly ChoicePoint _choices;
    private readonly CompletionRecorder? _completions;
    private readonly TestCapsule? _capsule;

    /// <summary>The Actor the Round and its presses ask: the fake, or (recorded) the recording Actor over it - live, Plugin.Actor.</summary>
    private readonly IActor _acts;
    private readonly List<string> _trace = [];

    /// <summary>A Round over its fakes; recorded into <paramref name="capsule"/> when one is handed in.</summary>
    internal RoundRun(TestCapsule? capsule)
    {
      _capsule = capsule;
      var recorder = capsule?.Slot;
      IGame viewer = recorder is null ? _world : new RecordingGame(_world, recorder);
      _acts = recorder is null ? _actor : new RecordingActor(_actor, recorder);
      var hinge = new HingeCommit(() => _round.Active && _round.IsDone(RoundStage.Triage),
        () => null, _ => { }, _ => { });
      _flow = new RoundFlow(_round, hinge, _board, _acts, viewer, FakeClock.AtUnix(1_800_000_000), _host);
      _choices = new ChoicePoint(Apply, (ex, m) => _host.Called.Add($"choice fault: {m}"));
      if (recorder is null) return;
      _choices.Made += new ChoiceRecorder(recorder).Hear;
      _completions = new CompletionRecorder(recorder);
    }

    /// <summary>The conductor's presses, as far as the flow sees them.</summary>
    private void Apply(PlayerChoice choice)
    {
      switch (choice)
      {
        case PlayerChoice.StartRound start:
          _round.Start(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), runId: 7, mode: start.Mode);
          // As the conductor's StartRound: the Round stamped and persisted, then its capsule begun.
          _capsule?.Begin(7, RoundStartedBy.Press, start.Mode);
          _flow.PublishDeck(_board.ComputeDeck());
          break;
        case PlayerChoice.CommitHinge:
          _round.MarkDone(RoundStage.Triage);
          _host.PersistRound();
          break;
        case PlayerChoice.RunMelt melt:
          _acts.StartMelt([.. melt.Items], melt.AllEligibleSelected);
          break;
        default:
          throw new ArgumentOutOfRangeException(nameof(choice), choice, "not a press this Round makes");
      }
    }

    /// <summary>An executor's report, heard on the next framework tick.</summary>
    private static void Finish(RunCompletion completion)
    {
      RunFlow.Report(completion);
      RunFlow.Pump();
    }

    /// <summary>What the Round has decided so far, after <paramref name="step"/>.</summary>
    private void Mark(string step)
      => _trace.Add($"{step}: asked [{string.Join(", ", _actor.Asked)}]; "
        + $"done [{string.Join(", ", RoundPlan.Order.Where(_round.IsDone))}]; "
        + $"in flight {_flow.StageInFlight?.ToString() ?? "nothing"}; melt staged {_flow.MeltStaged}; "
        + $"halted {_round.HaltStage?.ToString() ?? "no"}; active {_round.Active}");

    /// <summary>
    /// The one Round both runs play: on the plan screen the player defers the turn-in and the
    /// bell (and takes the bell back), starts the Round away from the bell, walks to the roster,
    /// the pinch and recon run, he commits the hinge, the melt stages, he runs it, it completes,
    /// and nothing is left - the flow ends the Round. The skips name stages this deck has no
    /// work for, so they decide nothing here; they only have to be recorded.
    /// </summary>
    internal void Play()
    {
      if (_completions is not null) RunFlow.Completed += _completions.Hear;
      RunFlow.Completed += _flow.OnRunCompleted;
      try
      {
        _board.Deck = RoundFlowDecks.Empty(pinch: true, reconStale: 5, melt: 2);
        _board.MeltVariants.Add((5063u, false));
        _choices.Make(new PlayerChoice.StartRound());
        _flow.FlowTick();
        Mark("away from the bell");

        _world.Windows = new WindowState { RetainerList = WindowFacts.Shown, GrandCompanySupplyList = WindowFacts.Shown };
        _flow.FlowTick();
        Mark("at the roster");

        _board.Deck = RoundFlowDecks.Empty(pinch: false, reconStale: 5, melt: 2);
        Finish(RunCompletion.Done(RunKind.Pinch, new RunFacts(null, 12)));
        _flow.FlowTick();
        Mark("the pinch completed");

        _board.Deck = RoundFlowDecks.Empty(melt: 2);
        Finish(RunCompletion.Done(RunKind.Recon, new RunFacts(null, 87)));
        _flow.FlowTick();
        Mark("recon completed");

        _choices.Make(new PlayerChoice.CommitHinge());
        _flow.FlowTick();
        Mark("the hinge committed");

        _choices.Make(new PlayerChoice.RunMelt([new DesynthItem { ItemId = 5063 }, new DesynthItem { ItemId = 5064 }], true));
        _board.Deck = RoundFlowDecks.Empty();
        Finish(RunCompletion.Done(RunKind.Melt, new RunFacts(DesynthRunId: 41, ItemsProcessed: 2)));
        _flow.FlowTick();
        Mark("the melt completed");
      }
      finally
      {
        RunFlow.Completed -= _flow.OnRunCompleted;
        if (_completions is not null) RunFlow.Completed -= _completions.Hear;
        RunFlow.Clear();
      }
    }

    /// <summary>Every decision the Round made: the trace step by step, then the host's and the board's calls and the tally.</summary>
    internal List<string> Decisions() =>
    [
      .. _trace,
      .. _host.Called.Select(c => $"host: {c}"),
      .. _board.Handed.Select(h => $"board: {h}"),
      $"tally: {string.Join(", ", _flow.StageTally.OrderBy(t => t.Key).Select(t => $"{t.Key} {t.Value}"))}",
    ];

    internal List<string> Asked => _actor.Asked;
  }

  [Fact]
  public void ARecordedRound_DecidesExactlyWhatTheSameRoundUnrecordedDecides()
  {
    var plain = new RoundRun(capsule: null);
    plain.Play();

    var recorded = new RoundRun(_capsule); // its capsule begins inside the Start Round apply, as live
    recorded.Play();

    // The reference, written out: the plain Round's acts, as the script plays them.
    Assert.Equal(["pinch", "recon", "clear for melt", "coffers", "salvage", "melt 2"], plain.Asked);
    var reference = plain.Decisions();
    Assert.Contains("tally: Pinch 12, Desynth 2, Recon 87", reference);
    Assert.Equal("the melt completed: asked [pinch, recon, clear for melt, coffers, salvage, melt 2]; "
      + "done [Pinch, Recon, Triage, Desynth]; in flight nothing; melt staged False; halted no; active True",
      reference.Single(d => d.StartsWith("the melt completed", StringComparison.Ordinal)));
    Assert.Equal("end round", reference.Last(d => d.StartsWith("host: ", StringComparison.Ordinal))[6..]);

    // The recorded Round decided the same, step for step.
    Assert.Equal(reference, recorded.Decisions());

    // And it was recorded: how the Round began, game state, every act, every choice made once
    // the capsule stood, every completion.
    Assert.True(_capsule.Errors.Count == 0, string.Join("\n", _capsule.Errors));
    var start = _capsule.All()[0];
    Assert.Equal((Capsule.CapsuleDoor, Capsule.RoundStartKind), (start.Door, start.Kind));
    Assert.Equal("{\"runId\":7,\"startedBy\":\"Press\",\"mode\":\"FullRound\"}", start.Payload.GetRawText());
    var viewer = _capsule.Records(RecordingGame.Door);
    Assert.Contains(viewer, r => r.Kind == RecordingGame.WindowsKind);
    Assert.Contains(viewer, r => r.Kind == RecordingGame.ConditionsKind);
    Assert.Equal(
      [RecordingActor.StartPinchKind, RecordingActor.StartReconKind, RecordingActor.ClearOccupancyKind,
        RecordingActor.OpenCoffersKind, RecordingActor.OpenSalvageKind, RecordingActor.StartMeltKind],
      _capsule.Records(RecordingActor.Door).Select(r => r.Kind).Where(k => k != RecordingActor.BusyKind));
    Assert.Contains(_capsule.Records(RecordingActor.Door), r => r.Kind == RecordingActor.BusyKind);
    // The press and the skips came before the capsule: the choice stream starts after them.
    Assert.Equal(["CommitHinge", "RunMelt"],
      _capsule.Records(ChoiceRecorder.Door).Select(r => r.Payload.GetProperty("choice").GetString()));
    Assert.Equal(["Pinch", "Recon", "Melt"],
      _capsule.Records(CompletionRecorder.Door).Select(r => r.Payload.GetProperty("kind").GetString()));
  }
}

/// <summary>
/// RECORDING NEVER CHANGES A PRICE (round capsule 7, part 4 - seam 4): the same real board
/// and sale history fed as records through <see cref="BoardFeed"/> and priced by
/// <see cref="PricingPass.Decide"/> twice - once plain over scripted dice, once with the
/// Viewer and the dice wrapped in their recording doors over the same script, the feed's
/// recorder on, each pass deciding through the pricing door (<see cref="PricingRecorder"/>,
/// round capsule 7d) and a capsule open. The verdicts are compared whole (their serialized
/// form, every effect under its own type) for a Humanized undercut, where the dice are in
/// play, and a write the floor refuses; and the capsule must hold the rolls and both passes'
/// inputs.
///
/// <para>The board is <c>Fixtures/board-feed-replay.json</c> (item 35586's 22 rows and 20
/// sales, names stood in), the one <c>BoardFeedTests</c> prices.</para>
/// </summary>
public sealed class RecordedPricingTests : IDisposable
{
  private sealed record Row(long Price, int Quantity, bool Own, bool Hq, string Seller);
  private sealed record SaleRow(long Price, int Quantity, bool Hq, long Time);
  private sealed record Replay(uint Item, long SeenAt, List<Row> Board, List<SaleRow> Sales);

  private static readonly Replay Real = JsonSerializer.Deserialize<Replay>(
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "board-feed-replay.json")),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

  private const ulong OwnRetainer = 900;
  private const string Name = "Test Ore";

  /// <summary>
  /// The rolls both runs are handed: the first pass's Humanized write (0 = a pinch, then a
  /// 2-gil pinch), the undercut decide's (a pinch, of 1), the floored decide's (2 = Clean Numbers).
  /// </summary>
  private static readonly int[] Rolls = [0, 2, 0, 1, 2];

  /// <summary>
  /// The script each run's dice hold: <see cref="Rolls"/>, then spares no pass should reach -
  /// so a door that rolled more than the plain pass did is caught by the comparison, not by
  /// the script running out.
  /// </summary>
  private static readonly int[] Script = [.. Rolls, 1, 1, 1, 1];

  private readonly TestCapsule _capsule = new();

  public void Dispose() => _capsule.Dispose();

  private sealed class SheetStub : IItemFacts
  {
    public bool CanBeHq(uint itemId) => true;
    public long VendorPrice(uint itemId) => 40;
  }

  /// <summary>The knobs at Configuration's shipped defaults, with the Humanized undercut.</summary>
  private static readonly PricingSettings Humanized = new()
  {
    UpwardRepriceMultiplier = 3.0f,
    LaneMinHistorySamples = RoutingDefaults.MinHistorySamples,
    LaneHalfLifeDays = 30,
    HqPremiumPercent = 25,
    SeatBudget = 4,
    HqPricing = true,
    PriceFloorMode = PriceFloorMode.None,
    MinimumListingPrice = 0,
    UndercutMode = UndercutMode.Humanized,
    UndercutAmount = 1,
    HumanizedMaxPinch = 3,
    UndercutSelf = false,
    EnableMaxPriceIncreaseCap = false,
    MaxPriceIncreasePercentage = 50f,
    StalePriceDays = 30,
    AutoVendorSellOnPriceCheckFail = false,
  };

  /// <summary>What one run decided: the first pass's answers and each verdict's whole form.</summary>
  private sealed record Priced(List<int> Answers, List<PricingVerdict> Verdicts)
  {
    internal List<string> Forms => Verdicts.Select(Form).ToList();
  }

  /// <summary>
  /// A verdict whole, as text: its fields, and every effect serialized under its own type
  /// (the list is typed by the abstract effect, which alone would serialize as empty objects).
  /// </summary>
  internal static string Form(PricingVerdict v) => JsonSerializer.Serialize(new
  {
    v.Outcome,
    v.Close,
    v.CachedRefused,
    v.AdoptedReceiptId,
    v.Priced,
    v.Final,
    v.Receipt,
    effects = v.Effects.Select(e => new { type = e.GetType().Name, effect = (object)e }).ToList(),
  }, CapsuleWrites.Json);

  /// <summary>
  /// Feeds the real board and tape, then decides two passes over our own 1,698 listing: under
  /// no floor (an undercut), then under a 1,700 minimum (refused). Plain when
  /// <paramref name="recorder"/> is null; otherwise the Viewer and the dice are the recording
  /// doors over the same fakes, the feed records too, and each pass decides through the
  /// pricing door (<see cref="PricingRecorder"/>), as the live pipeline does.
  /// </summary>
  private static Priced Price(IDice dice, ICapsuleSink? recorder)
  {
    var world = new FakeGame
    {
      Retainers = new RetainerState([new RetainerEntry(OwnRetainer, "Own Retainer", true, 0, 0, 0)], null),
      BoardList = new BoardListState(Real.Item, Real.Board.Count, Real.Board.Select((r, i) => new BoardRow(
        Real.Item, 5000UL + (ulong)i, r.Price, r.Own ? OwnRetainer : 1000UL + (ulong)i, r.Hq, r.Seller, r.Quantity)).ToList()),
    };
    IGame viewer = recorder is null ? world : new RecordingGame(world, recorder);
    IDice rolls = recorder is null ? dice : new RecordingDice(dice, recorder);
    var clock = FakeClock.AtUnix(Real.SeenAt);
    var settings = Humanized;
    var answers = new List<int>();
    var feed = new BoardFeed(viewer, clock, rolls, new SheetStub(), () => settings.Board,
      answer: answers.Add, debug: _ => { }, warning: (ex, _) => throw ex, recorder);

    feed.SellWindowOpened(itemIsHq: false);
    feed.SearchWindowOpened();
    feed.ReceiveOfferings(new OfferingsBatch(101, Enumerable.Range(0, 10).Select(i =>
    {
      var r = Real.Board[i];
      return new BoardOffering(Real.Item, 5000UL + (ulong)i, (uint)r.Price,
        r.Own ? OwnRetainer : 1000UL + (ulong)i, r.Hq, r.Seller, (uint)r.Quantity);
    }).ToList()));
    feed.ReceiveHistory(new SaleHistory(Real.Item,
      Real.Sales.Select(s => new BoardSale((uint)s.Price, s.Time, s.Hq, (uint)s.Quantity, "Buyer")).ToList()));
    feed.TryCompleteFromProxy(Real.Item);

    // The pass decides as live does: through the pricing door when recording, plainly otherwise.
    Func<PricingSnapshot, PricingVerdict> decide = recorder is null
      ? PricingPass.Decide
      : new PricingRecorder(recorder).Decide;
    var verdicts = new List<PricingVerdict>();
    foreach (var floor in new[] { 0, 1700 })
    {
      settings = Humanized with { MinimumListingPrice = floor };
      var item = new PricingItem
      {
        SlotIndex = 3,
        ItemId = Real.Item,
        ItemName = Name,
        IsHq = false,
        Quantity = 1,
        RetainerName = "Own Retainer",
        CurrentListingPrice = 1698,
        VendorPrice = 40,
      };
      feed.PopulateHistoryStats(item);
      verdicts.Add(decide(new PricingSnapshot
      {
        Mode = RunMode.Pinch,
        RawName = Name,
        CleanName = Name,
        Panel = new PanelIdentity(Real.Item, false),
        PanelAsk = 1698,
        Item = item.Copy(),
        HotKeyPrice = null,
        Settings = settings,
        BannedItemIds = new HashSet<uint>(),
        BoardTotal = feed.BoardTotal,
        RoundRunId = 42,
        Clock = clock,
        Reads = new PassReads
        {
          Tape = feed.GetLaneSales,
          Board = feed.GetBoard,
          Community = _ => null,
          FallbackVelocity = (itemId, _) => feed.GetPacketVelocityPerDay(itemId),
          OwnLastSale = (_, _) => null,
          Dice = rolls,
          FreshBoard = (_, _) => null,
        },
      }));
    }
    return new Priced(answers, verdicts);
  }

  [Fact]
  public void ARecordedPass_PricesExactlyWhatTheSamePassUnrecordedPrices()
  {
    var plainDice = new FakeDice(Script);
    var plain = Price(plainDice, recorder: null);

    _capsule.Begin(42);
    var recordedDice = new FakeDice(Script);
    var recorded = Price(recordedDice, _capsule.Slot);

    // The reference, written out: the first pass pinched the 1,696 front by 2; the undercut
    // pass pinched it by 1 and repriced our 1,698; the floored pass rolled Clean Numbers and
    // the 1,700 minimum refused the write.
    Assert.Equal([1694], plain.Answers);
    Assert.Equal([(0, 3), (1, 4), (0, 3), (1, 4), (0, 3)], plainDice.Asked);
    Assert.Equal((PassOutcome.Repriced, (int?)1695), (plain.Verdicts[0].Outcome, plain.Verdicts[0].Ask));
    Assert.Equal(PassOutcome.BelowFloor, plain.Verdicts[1].Outcome);

    // The recorded pass decided the same, verdict for verdict, from the same rolls.
    Assert.Equal(plain.Answers, recorded.Answers);
    Assert.Equal(plain.Forms, recorded.Forms);
    Assert.Equal(plainDice.Asked, recordedDice.Asked);

    // And it was recorded: the board as fed, the game state it read, and every roll.
    Assert.True(_capsule.Errors.Count == 0, string.Join("\n", _capsule.Errors));
    Assert.Equal(["sell-window-opened", "search-window-opened", "offerings", "history"],
      _capsule.Records(BoardFeed.Door).Select(r => r.Kind));
    Assert.Contains(_capsule.Records(RecordingGame.Door), r => r.Kind == "board-list");
    Assert.Equal(Rolls, _capsule.Records(RecordingDice.Door).Select(r => r.Payload.GetProperty("rolled").GetInt32()));
    // And each pass's own inputs, at the pricing door: the panel's ask, the retainer and the sell-list row.
    var passes = _capsule.Records(PricingRecorder.Door);
    Assert.Equal([PricingRecorder.PassKind, PricingRecorder.PassKind], passes.Select(r => r.Kind));
    Assert.All(passes, r =>
    {
      Assert.Equal(1698, r.Payload.GetProperty("panelAsk").GetInt32());
      var item = r.Payload.GetProperty("item");
      Assert.Equal((35586u, "Own Retainer", 3, 1), (item.GetProperty("itemId").GetUInt32(),
        item.GetProperty("retainerName").GetString(), item.GetProperty("slotIndex").GetInt32(),
        item.GetProperty("quantity").GetInt32()));
    });
  }
}
