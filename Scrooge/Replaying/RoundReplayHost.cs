#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using ECommons.DalamudServices;
using Newtonsoft.Json;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// The stepped replay's host in the plugin: wires the Round's real objects - the
/// conductor, the Rounds window's choice point, the pricing pipeline, the Ledger, and the
/// completion hub - in live execution order. Runs inside a plugin initialized via
/// <see cref="ReplaySwitch"/> (driven by the Bench), never in unit tests (which pass
/// <see cref="RoundReplay"/> a fake host). Debug-only.
///
/// <para><b>The run around the decisions</b>: a pass's run-log row lands only inside a Ledger
/// run, and live the stage's executor opens that run, names the active retainer, and closes it
/// with its summary. Because no executor runs during replay, this host drives those three steps
/// from the capsule: a stage's run opens when the Actor takes its start act, each pass sets its
/// recorded retainer, and the run closes at the stage's recorded end. Executor-specific live-read
/// lines (coffer items, melt yields, turn-in seals, rider vendor sales) are not produced here and
/// appear as expected differences in the transcript diff.</para>
/// </summary>
internal sealed class RoundReplayHost : IRoundReplayHost
{
  /// <summary>
  /// Dalamud's own config serializer shape (see <see cref="RoundRecorder"/>), to read a recorded
  /// settings save back, with this plugin's own types answering for its own assembly's name.
  /// </summary>
  private static readonly JsonSerializerSettings DalamudLoad = new()
  {
    TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
    TypeNameHandling = TypeNameHandling.Objects,
    SerializationBinder = new OwnTypes(),
  };

  /// <summary>
  /// Resolves <c>$type</c> references naming this plugin's assembly to this assembly instance.
  /// Newtonsoft's default binder picks the first loaded assembly of that name in the process,
  /// which causes type-compatibility errors when the Bench reloads the plugin within the same
  /// process.
  /// </summary>
  private sealed class OwnTypes : Newtonsoft.Json.Serialization.DefaultSerializationBinder
  {
    private static readonly System.Reflection.Assembly Own = typeof(Configuration).Assembly;

    public override Type BindToType(string? assemblyName, string typeName)
      => string.Equals(assemblyName, Own.GetName().Name, StringComparison.Ordinal)
        ? Own.GetType(typeName, throwOnError: true)!
        : base.BindToType(assemblyName, typeName);
  }

  private readonly ItemPricingPipeline _pipeline = Plugin.PinchHost.Pricing;

  /// <inheritdoc/>
  public IChoiceRows Rows => Plugin.Accountant;

  /// <inheritdoc/>
  public void Begin(RoundStartedBy startedBy)
  {
    if (startedBy == RoundStartedBy.Press) Plugin.Accountant.Conductor.ReplayStandAtPress();
    else Plugin.Accountant.Conductor.EnsureRoundRestored();
  }

  /// <inheritdoc/>
  public void Board(CapsuleRecord record) => _pipeline.ReplayBoard(record);

  /// <inheritdoc/>
  public void Settings(CapsuleRecord record) => Plugin.ReplaySettings(ReadSettings(record));

  /// <inheritdoc/>
  public void SaleHistory(SaleHistoryRecorder.HandOff handOff) => HandOver(handOff);

  /// <summary>
  /// A recorded sale history handed to the processing the live hook calls
  /// (<see cref="GilTracker.ProcessSaleHistory"/>), with the retainer the hook resolved: the
  /// stepped replay and the pricing check alike. It books into the replay's own book, never the
  /// player's. The sit time it books with comes from the pinch's listing snapshot, which a replay
  /// never runs, so a sale it books keeps the item's earlier sit time (a named limit).
  /// </summary>
  internal static void HandOver(SaleHistoryRecorder.HandOff handOff)
    => GilTracker.ProcessSaleHistory(handOff.Sales, handOff.Retainer);

  /// <summary>
  /// The last sale-history line logged, so reopening a replay on the same capsule in the same
  /// process logs it once rather than on every open. Matches <c>UniversalisHistory</c>'s replay
  /// logging pattern.
  /// </summary>
  private static string? _saleHistorySaid;

  /// <summary>
  /// Logs once, at Info, what the capsule holds for retainer sale history
  /// (<see cref="ReplaySaleHistory.Line"/>) for inclusion in replay findings.
  /// </summary>
  internal static void SaySaleHistoryOnce(ReplaySession session)
  {
    var line = ReplaySaleHistory.Line(session.Records);
    if (line == _saleHistorySaid) return;
    _saleHistorySaid = line;
    Svc.Log.Info(line);
  }

  /// <summary>A recorded settings save read back in Dalamud's own config shape.</summary>
  internal static Configuration ReadSettings(CapsuleRecord record)
    => JsonConvert.DeserializeObject<Configuration>(record.Payload.GetRawText(), DalamudLoad)
      ?? throw new InvalidOperationException($"record {record.Seq}: a settings save that reads back as nothing");

  /// <inheritdoc/>
  public IReadOnlyList<string> Pass(RecordedPass pass)
  {
    // The retainer the pass stood at, named where the executor names it: before its first row.
    if (pass.Item is { RetainerName: { Length: > 0 } retainer } && Plugin.CurrentRun is { } run && run.CurrentRetainer != retainer)
      Plugin.RunLog.SetCurrentRetainer(retainer);
    var (verdict, threw) = _pipeline.ReplayPass(pass);
    var lines = new List<string>();
    var where = pass.Item is { } item ? $"{pass.CleanName}{(item.IsHq ? " HQ" : "")} at {item.RetainerName}" : pass.CleanName;
    if (threw is not null)
      lines.Add($"pass ({pass.Mode?.ToString() ?? "no run"}) {where}: threw {threw.GetType().Name}: {threw.Message}");
    if (verdict is null) return lines;
    lines.Add($"pass ({pass.Mode?.ToString() ?? "no run"}) {where}: {verdict.Outcome}");
    foreach (var effect in verdict.Effects)
      switch (effect)
      {
        case RunLogRow row:
          lines.Add($"  run log [{row.Outcome}] {row.Name}: {row.Line}");
          if (!string.IsNullOrEmpty(row.Hover)) lines.Add($"    hover: {row.Hover.Replace("\n", " / ")}");
          break;
        case ChatPrint chat:
          // The words as the chat would show them, the item link as [its name]; printed nowhere
          // (there is no game chat out of the game).
          lines.Add($"  chat{(chat.Line.IsError ? " (error)" : "")}, {chat.Line.Gate}: {chat.Line.Before}[{pass.CleanName}]{chat.Line.After}");
          break;
        case AskWrite write:
          lines.Add($"  ask written: {write.Ask:N0}");
          break;
      }
    if (verdict.Receipt is { } receipt)
      lines.Add($"  receipt: {receipt.Outcome} at {receipt.DecidedPrice:N0} ({receipt.UndercutPosture}) under {receipt.RetainerName}");
    return lines;
  }

  /// <inheritdoc/>
  /// <remarks>A melt's Run is pressed in the melt preview with exactly its checked rows, so the
  /// preview's checks are set to the Run's rows (<see cref="DesynthPreviewWindow.ReplayReadying"/>).</remarks>
  public IReadOnlyList<string> Readying(PlayerChoice choice)
    => choice is PlayerChoice.RunMelt melt ? Plugin.DesynthPreview.ReplayReadying(melt) : [];

  /// <inheritdoc/>
  public CaseTurn? TurnToCase(string rowKey) => Plugin.Accountant.ReplayTurnToCase(rowKey);

  /// <inheritdoc/>
  public void Choose(PlayerChoice choice) => Plugin.Accountant.ReplayChoose(choice);

  /// <inheritdoc/>
  /// <remarks>The Rounds window's own choice point: every press of the window reaches it, as in game.</remarks>
  public event Action<PlayerChoice>? Pressed
  {
    add => Plugin.Accountant.Choices.Made += value;
    remove => Plugin.Accountant.Choices.Made -= value;
  }

  /// <inheritdoc/>
  public void Acted(CapsuleRecord act)
  {
    switch (act.Kind)
    {
      case RecordingActor.StartPinchKind:
        OpenRun(new RunData { Mode = RunMode.Pinch }, clearPricing: true);
        break;
      case RecordingActor.StartReconKind:
        OpenRun(new RunData { Mode = RunMode.Recon }, clearPricing: true);
        break;
      case RecordingActor.StartBellRunKind:
        OpenRun(new RunData { Mode = RunMode.Hawk }, clearPricing: true);
        break;
      case RecordingActor.StartStandingBatchKind:
        // Its answer: whether the batch started at all (an empty one does not).
        if (act.Payload.GetProperty("answer").GetBoolean())
          OpenRun(new RunData { Mode = RunMode.Pinch, IsStandingRun = true }, clearPricing: false);
        break;
      case RecordingActor.StartMeltKind:
        OpenRun(new RunData { Mode = RunMode.Desynth }, clearPricing: false);
        break;
      case RecordingActor.OpenCoffersKind:
        OpenRun(new RunData { Mode = RunMode.Coffer }, clearPricing: false);
        break;
      case RecordingActor.StartTurnInKind:
        OpenRun(new RunData { Mode = RunMode.Gc }, clearPricing: false);
        break;
    }
  }

  private void OpenRun(RunData run, bool clearPricing)
  {
    if (clearPricing) _pipeline.ClearState();
    RunCoordinator.Begin(run);
  }

  /// <inheritdoc/>
  public void StageEnding(RunCompletion completion)
  {
    if (completion.Kind == RunKind.Melt && completion.Facts.DesynthRunId is long meltRun)
    {
      ImportMelt(meltRun);
      // Live, the melt's tracker publishes each yield as it banks it, and the Ledger's run writes
      // its yield row and adds to the materials total (RunLogWindow.OnYieldCaptured). The replay
      // publishes the yields it brought over, in the order they were banked, through the same event.
      foreach (var yield in YieldsOf(meltRun)) Plugin.DesynthYieldStore?.PublishYieldCaptured(yield);
    }
    if (Plugin.CurrentRun is not { } run) return;
    // A stage's executor counts the items it works itself (a coffer, a melt, a turn-in, a standing
    // pull or vendor sale), item by item; the passes count themselves. The recorded end carries
    // the count the stage reached, so the run is brought up to it; a replay that counted more
    // than the Round is left as it counted, and its summary shows it.
    for (var i = run.ItemsProcessed; i < completion.Facts.ItemsProcessed; i++) Plugin.RunLog.IncrementProcessed();
    RunCoordinator.Complete(run);
    Plugin.CurrentRun = null;
  }

  /// <summary>
  /// A melt completes with its recorded outputs: the desynth run and every yield the melt banked
  /// under it are copied from the capsule's <c>book-after.db</c> into the replay's book before
  /// the completion is reported. Live, the melt's executor writes them as it melts; the bell
  /// admits a melt's yields by reading them (<c>HingeCommit.RefreshRoundYields</c>), so without
  /// them the replay's bell would leave those yields in the bags. Copied rows keep their ids;
  /// rows the replay's book already holds are left untouched.
  /// </summary>
  private static void ImportMelt(long runId)
  {
    var after = System.IO.Path.Combine(Plugin.Replay!.Folder, Capsule.BookAfterFile);
    if (!System.IO.File.Exists(after))
      throw new InvalidOperationException($"the melt's end: the capsule has no {Capsule.BookAfterFile}, so the melt's yields cannot be brought over");
    var book = GilStorage.Connection;
    using var attach = book.CreateCommand();
    attach.CommandText = "ATTACH DATABASE $after AS after";
    attach.Parameters.AddWithValue("$after", after);
    attach.ExecuteNonQuery();
    try
    {
      using var copy = book.CreateCommand();
      copy.CommandText =
        "INSERT OR IGNORE INTO main.desynth_runs SELECT * FROM after.desynth_runs WHERE id = $run;"
        + "INSERT OR IGNORE INTO main.desynth_yields SELECT * FROM after.desynth_yields WHERE run_id = $run;";
      copy.Parameters.AddWithValue("$run", runId);
      copy.ExecuteNonQuery();
    }
    finally
    {
      using var detach = book.CreateCommand();
      detach.CommandText = "DETACH DATABASE after";
      detach.ExecuteNonQuery();
    }
  }

  /// <summary>The yields the replay's book holds under a melt's run, in the order the melt banked them.</summary>
  private static List<DesynthYield> YieldsOf(long runId)
  {
    using var read = GilStorage.Connection.CreateCommand();
    read.CommandText =
      "SELECT id, attempt_seq, source_item_id, source_is_hq, yield_item_id, yield_qty, yield_is_hq, captured_at "
      + "FROM desynth_yields WHERE run_id = $run ORDER BY attempt_seq, id";
    read.Parameters.AddWithValue("$run", runId);
    using var rows = read.ExecuteReader();
    var yields = new List<DesynthYield>();
    while (rows.Read())
      yields.Add(new DesynthYield
      {
        Id = rows.GetInt64(0),
        RunId = runId,
        AttemptSeq = rows.GetInt32(1),
        SourceItemId = (uint)rows.GetInt64(2),
        SourceIsHq = rows.GetInt32(3) != 0,
        YieldItemId = (uint)rows.GetInt64(4),
        YieldQty = rows.GetInt32(5),
        YieldIsHq = rows.GetInt32(6) != 0,
        CapturedAt = DateTimeOffset.FromUnixTimeSeconds(rows.GetInt64(7)),
      });
    return yields;
  }

  /// <inheritdoc/>
  public void Tick()
  {
    // The framework pump's order (Plugin.OnFrameworkPump): the completions, then the flow.
    // Recon's stall watchdog is left out: it watches a live recon executor, which never runs here.
    RunFlow.Pump();
    Plugin.Accountant.Conductor.FlowTick();
    // The melt preview's rows, from the recorded list, while the Round's own melt is staged.
    Plugin.DesynthPreview.ReplayTick();
  }

  /// <summary>The replay's transcript as it stands: the Ledger's Copy All text, the text the Round's <c>run-log.txt</c> holds.</summary>
  internal static string RunLog() => Plugin.RunLog.CopyAllText();

  /// <summary>
  /// The replay's transcript against the Round's (<c>run-log.txt</c>), line by line: a tally line,
  /// then every line only one of them holds (<see cref="LineDiff"/>).
  /// </summary>
  internal static IReadOnlyList<string> Transcript(ReplaySession session)
  {
    var path = System.IO.Path.Combine(session.Folder, Capsule.RunLogFile);
    if (!System.IO.File.Exists(path))
      return [$"the capsule has no {Capsule.RunLogFile} (recorded before round capsule 7d), so there is no transcript to hold the replay to"];
    var recorded = LineDiff.Lines(System.IO.File.ReadAllText(path));
    var replayed = LineDiff.Lines(RunLog());
    var differences = LineDiff.Differences(recorded, replayed);
    return [$"transcript: the Round's {recorded.Count} lines, the replay's {replayed.Count}; {differences.Count} differ", .. differences];
  }

  /// <summary>
  /// The decision receipts the replay wrote into its book against the ones the Round wrote
  /// (<c>book-after.db</c>), both from the Round's start on, in write order: a tally line, then
  /// every receipt only one of them holds.
  /// </summary>
  internal static IReadOnlyList<string> Receipts(ReplaySession session)
  {
    var after = System.IO.Path.Combine(session.Folder, Capsule.BookAfterFile);
    if (!System.IO.File.Exists(after))
      return [$"the capsule has no {Capsule.BookAfterFile} (recorded before round capsule 7d), so there are no receipts to hold the replay to"];
    var from = session.Label.BeganUtcMs / 1000;
    var recorded = PricingReplay.ReceiptsIn(after, from).Select(Receipt).ToList();
    var replayed = PricingReplay.ReceiptsIn(GilStorage.DbPath, from).Select(Receipt).ToList();
    var differences = LineDiff.Differences(recorded, replayed);
    return [$"receipts: the Round wrote {recorded.Count}, the replay {replayed.Count}; {differences.Count} differ", .. differences];
  }

  /// <summary>
  /// The Round's recorded rolls and network replies the replay stepped past without any replayed
  /// code asking for them: a tally line, then each by its record (the Round asked; this code did not).
  /// </summary>
  internal static IReadOnlyList<string> Unasked(ReplaySession session)
  {
    var dice = session.Unasked(RecordingDice.Door);
    var network = session.Unasked(RecordingNetwork.Door);
    var lines = new List<string> { $"unasked: {dice.Count} of the Round's rolls and {network.Count} of its network replies were never asked for by the replay" };
    lines.AddRange(dice.Select(r => $"  roll at record {r.Seq}: {r.Kind} {r.Payload.GetRawText()}"));
    lines.AddRange(network.Select(r => $"  reply at record {r.Seq}: {r.Payload.GetProperty("url").GetString()}"));
    return lines;
  }

  private static string Receipt(BookReceipt r)
    => $"item {r.ItemId}{(r.IsHq ? " HQ" : "")} under {r.RetainerName}: {r.Outcome} at {r.DecidedPrice?.ToString("N0") ?? "no price"}";

  /// <summary>
  /// Bench reflection entry point: opens a stepped replay over the plugin's active replay session
  /// configured by <see cref="ReplaySwitch"/>. Throws when the plugin was not initialized in
  /// replay mode. When <paramref name="hand"/> is true, recorded choices wait for manual input in
  /// the Bench's live window instead of auto-stepping.
  /// </summary>
  internal static RoundReplay Open(IReadOnlyDictionary<long, string?>? given = null, bool hand = false)
  {
    var session = Plugin.Replay
      ?? throw new InvalidOperationException($"no replay: set AppContext data '{ReplaySwitch.Key}' to a capsule folder before the plugin's types load");
    SaySaleHistoryOnce(session);
    return new RoundReplay(session, new RoundReplayHost(), given, hand);
  }
}
#endif
