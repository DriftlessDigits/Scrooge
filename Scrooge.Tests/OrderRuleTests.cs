using System.Text.RegularExpressions;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE ORDER RULE (round capsules 2 to 4, ruling 8 of the Round Capsule design): the
/// plugin reads time in ONE place, the one clock (<c>Clock.cs</c>); game state in ONE
/// place, the Viewer (<c>LiveGame.cs</c>); the market board in ONE place, the board
/// feed's live adapter (<c>MarketBoardHandler.cs</c>); the web through ONE transport, the
/// network (<c>Network.cs</c>); and rolls that can change a price from ONE source, the
/// dice (<c>Dice.cs</c>). This scans the plugin's source and fails, naming file:line, on
/// any direct read of one of them anywhere else, so the order cannot quietly erode: a
/// Round replayed out of game only agrees with itself if nothing reads the machine's
/// clock, the game's memory, the board's packets, the network or a random source behind
/// the replay's back.
///
/// <para>A rule is a set of read patterns, the remedy its failure names, and its named
/// exceptions, each with its reason. Nine rules today: <see cref="ClockRule"/>,
/// <see cref="GameRule"/>, <see cref="BoardRule"/>, <see cref="NetworkRule"/>,
/// <see cref="DiceRule"/>, <see cref="ChoiceRule"/> - which guards the other side of a
/// replay: every player choice made through the one choice point (round capsule 6b) -
/// <see cref="WindowRule"/>: every addon lookup, window listener and window click on the
/// Round's side lives in the Viewer's or the Actor's live side (round capsule 6b) - and
/// <see cref="PricingRule"/>: every pricing pass decides through the pricing door, which
/// records its snapshot first (round capsule 7d) - and <see cref="SaleHistoryRule"/>: a
/// retainer's sale history is processed only where it is recorded first, or replayed
/// (the Draw and Drive chart's ticket 2).</para>
///
/// <para>What the scan reads: every <c>.cs</c> file under <c>Scrooge/</c>, minus
/// <c>bin/</c> and <c>obj/</c> (ECommons is a submodule outside it and keeps its own
/// timers and game reads). A whole-line comment (<c>//</c> or <c>///</c> first on the
/// line) is skipped, so a doc comment may name what it replaced; everything else is
/// scanned as written, a trailing comment and the holes of an interpolated string included.</para>
/// </summary>
public class OrderRuleTests
{
  /// <summary>One named exception: a file (relative to <c>Scrooge/</c>), optionally one line in it, and why.</summary>
  /// <param name="File">The file, forward slashes, relative to the plugin source directory. One <c>*</c> in
  /// it names every file in that directory that matches around it (<see cref="FileMatches"/>), so a
  /// whole-file exception can hold a door's partials, split by domain (<c>LiveGame.*.cs</c>).</param>
  /// <param name="Line">Text the excepted line contains, or null when the whole file is the rule's one place.</param>
  /// <param name="Reason">Why this read is allowed - the test refuses an exception without one.</param>
  internal sealed record OrderException(string File, string? Line, string Reason);

  /// <summary>A rule: what counts as a direct read, what to do instead, and who is allowed to make one.</summary>
  internal sealed record OrderRule(string Name, string Remedy, IReadOnlyList<Regex> Reads, IReadOnlyList<OrderException> Exceptions);

  /// <summary>One direct read the rule found outside its one place.</summary>
  internal sealed record OrderBreach(string File, int Line, string Text)
  {
    public override string ToString() => $"{File}:{Line}: {Text.Trim()}";
  }

  /// <summary>
  /// THE CLOCK RULE. The reads: the wall clock in every spelling (UTC, local, today;
  /// <c>System.</c>-qualified or not), the millisecond tick count, any use of the
  /// stopwatch type, the framework's system time provider, a <c>using static</c> that
  /// would let a bare <c>UtcNow</c> through, the Win32 tick and performance counters,
  /// and ImGui's frame clock and delta (window animation timing).
  ///
  /// <para>Window animation timing: none exists. No window reads ImGui's time or frame
  /// delta, or the framework's update delta (checked round capsule 2), so none is
  /// named below; the patterns are here so the first one has to be.</para>
  /// </summary>
  internal static readonly OrderRule ClockRule = new(
    "clock",
    "Read the one clock (Plugin.Clock, or the clock handed in) instead",
    [
      new(@"\bDateTime\s*\.\s*(Now|UtcNow|Today)\b"),
      new(@"\bDateTimeOffset\s*\.\s*(Now|UtcNow)\b"),
      new(@"\bEnvironment\s*\.\s*TickCount(64)?\b"),
      new(@"\bStopwatch\b"),
      new(@"\bTimeProvider\s*\.\s*System\b"),
      new(@"\busing\s+static\s+(global::)?System\.(DateTime|DateTimeOffset|Environment|Diagnostics\.Stopwatch)\b"),
      new(@"\busing\s+\w+\s*=\s*(global::)?System\.(DateTime|DateTimeOffset|Environment|Diagnostics\.Stopwatch|TimeProvider)\s*;"),
      new(@"\bLastUpdate(UTC)?\b"),
      new(@"\b(QueryPerformanceCounter|GetTickCount(64)?|GetSystemTimeAsFileTime|GetSystemTimePreciseAsFileTime)\b"),
      new(@"\bImGui\s*\.\s*GetTime\b"),
      new(@"\b(DeltaTime|UpdateDelta)\b"),
      // A wait is a reading of time too (round capsule 8c): a replay's clock dues it on the Round's time.
      new(@"\bTask\s*\.\s*Delay\b"),
    ],
    [
      new("Clock.cs", null,
        "The clock itself: SystemClock is the plugin's one live reading of the wall time and the millisecond count, and its one live wait."),
    ]);

  /// <summary>
  /// THE GAME RULE (round capsule 3, ruling 8): game state is read in ONE place, the
  /// Viewer (<c>LiveGame.cs</c>, behind <see cref="IGame"/>). The reads, exactly as the
  /// patterns below catch them: any <c>Instance()</c> call (every ClientStructs singleton is
  /// read that way); <c>Svc.</c> followed by <c>ClientState</c> (its events included),
  /// <c>Condition</c>, <c>Objects</c>, <c>PlayerState</c>, <c>Targets</c>, <c>Party</c>,
  /// <c>Fates</c>, <c>Buddies</c>, <c>JobGauges</c> or <c>Aetherytes</c>; their injected
  /// interface types <c>IClientState</c>, <c>ICondition</c>, <c>IObjectTable</c>,
  /// <c>IPlayerState</c>, <c>ITargetManager</c>, <c>IPartyList</c>, <c>IFateTable</c>,
  /// <c>IBuddyList</c>, <c>IJobGauges</c>, <c>IAetheryteList</c>; ECommons' <c>Player</c>
  /// helper (<c>GameHelpers.Player</c>, or a bare <c>Player.X</c> under
  /// <c>using ECommons.GameHelpers</c>); and a <c>using static</c> of any
  /// <c>FFXIVClientStructs.</c> type, of <c>ECommons.GameHelpers.Player</c> or of
  /// <c>ECommons.DalamudServices.Svc</c>, or a <c>using</c> alias of the last two.
  ///
  /// <para>Out of this rule: UI reads - the addon lookups (<c>TryGetAddonByName</c>,
  /// <c>IsAddonReady</c> and friends) and <c>Svc.GameGui.HoveredItem</c> - are the window
  /// rule's (<see cref="WindowRule"/>). The singleton sites that ACT rather than read live in one file, the
  /// Actor (<c>LiveActor.cs</c>, round capsule slice 6a). A site that reads to decide and
  /// then acts reads through the Viewer and asks the Actor for the act. Game data sheets
  /// (<c>Svc.Data</c>) are static per patch and stay where they are.</para>
  /// </summary>
  internal static readonly OrderRule GameRule = new(
    "game",
    "Read the Viewer (Plugin.Game, or the Viewer handed in) instead",
    [
      new(@"\bInstance\s*\(\s*\)"),
      new(@"\bSvc\s*\.\s*(ClientState|Condition|Objects|PlayerState|Targets|Party|Fates|Buddies|JobGauges|Aetherytes)\b"),
      new(@"\bI(ClientState|Condition|ObjectTable|PlayerState|TargetManager|PartyList|FateTable|BuddyList|JobGauges|AetheryteList)\b"),
      new(@"\bGameHelpers\s*\.\s*Player\b"),
      new(@"(?<![\w.])Player\s*\.\s*[A-Z]"),
      new(@"\busing\s+static\s+(global::)?(FFXIVClientStructs\.|ECommons\.GameHelpers\.Player\b|ECommons\.DalamudServices\.Svc\b)"),
      new(@"\busing\s+\w+\s*=\s*(global::)?(ECommons\.GameHelpers\.Player|ECommons\.DalamudServices\.Svc)\s*;"),
    ],
    [
      new("LiveGame.cs", null,
        "The Viewer itself: LiveGame is the plugin's one reader of game memory and game state, and the one subscriber to the client state's logout and territory events."),
      new("LiveActor.cs", null,
        "The Actor itself: LiveActor is the plugin's one home for an act on the game - using an item, an item's context menu, the teleport refresh and cast, interacting with the bell, the salvage filter and the salvage window's open. Its singletons are the acts' own handles; every fact an act is decided on is read through the Viewer by its caller (round capsule slice 6a)."),
    ]);

  /// <summary>
  /// THE BOARD RULE (round capsule 4): the market board is heard in ONE place, the board
  /// feed's live adapter (<c>MarketBoardHandler.cs</c>), which turns every packet into the
  /// plain records <see cref="BoardFeed"/> takes. The reads, exactly as the patterns below
  /// catch them: the market board service's interface and its packet interfaces (any
  /// <c>IMarketBoard</c>-prefixed type), the service by its property
  /// (<c>Plugin.MarketBoard</c>, <c>Svc.MarketBoard</c>), a subscription to any of its
  /// events (offerings, history, purchase, purchase request, tax rates), and the packet
  /// namespace <c>Dalamud.Game.Network.Structures</c>. The one other line is the
  /// service's injection on <c>Plugin</c>.
  /// </summary>
  internal static readonly OrderRule BoardRule = new(
    "board",
    "Feed the board through BoardFeed (the live adapter is MarketBoardHandler) instead",
    [
      new(@"\bIMarketBoard\w*"),
      new(@"\b(Plugin|Svc)\s*\.\s*MarketBoard\b"),
      new(@"\b(OfferingsReceived|HistoryReceived|PurchaseReceived|PurchaseRequested|TaxRatesReceived)\s*[+-]="),
      new(@"\bDalamud\s*\.\s*Game\s*\.\s*Network\s*\.\s*Structures\b"),
    ],
    [
      new("MarketBoardHandler.cs", null,
        "The board feed's live adapter: the plugin's one subscriber to the market board's offerings and history events, and the one reader of their packets."),
      new("Plugin.cs", "[PluginService] public static IMarketBoard MarketBoard { get; private set; } = null!;",
        "The service's injection point: Dalamud injects it on the plugin type, and only the adapter reads it."),
    ]);

  /// <summary>
  /// THE NETWORK RULE (round capsule 4): every web call goes through ONE transport, the
  /// network door (<c>Network.cs</c>, behind <see cref="INetwork"/>), which hands back the
  /// raw status and body a recording keeps. The reads, exactly as the patterns below catch
  /// them: the HTTP client type and its handlers (<c>HttpClient</c>,
  /// <c>HttpClientHandler</c>, <c>SocketsHttpHandler</c>, <c>HttpMessageHandler</c>,
  /// <c>HttpMessageInvoker</c>), the older web types (<c>WebClient</c>,
  /// <c>HttpWebRequest</c>, <c>WebRequest</c>), sockets (<c>ClientWebSocket</c>,
  /// <c>TcpClient</c>, <c>UdpClient</c>, <c>new Socket(</c>) and <c>HttpListener</c>.
  /// </summary>
  internal static readonly OrderRule NetworkRule = new(
    "network",
    "Call the network door (Plugin.Network, or the network handed in) instead",
    [
      new(@"\bHttpClient\b"),
      new(@"\b(HttpClientHandler|SocketsHttpHandler|HttpMessageHandler|HttpMessageInvoker)\b"),
      new(@"\b(WebClient|HttpWebRequest|WebRequest|ClientWebSocket|TcpClient|UdpClient|HttpListener)\b"),
      new(@"\bnew\s+(System\.Net\.Sockets\.)?Socket\s*\("),
    ],
    [
      new("Network.cs", null,
        "The network itself: HttpNetwork is the plugin's one HTTP client (its timeout and user agent), and every reply leaves it raw."),
    ]);

  /// <summary>
  /// THE DICE RULE (round capsule 4): every roll that can change a price comes from ONE
  /// source, the dice (<c>Dice.cs</c>, behind <see cref="IDice"/>). The reads, exactly as
  /// the patterns below catch them: a <c>Random</c> made (<c>new Random(</c>,
  /// <c>System.</c>-qualified or not, or a <c>Random</c> field or local initialized with a
  /// target-typed <c>new(</c>), the shared instance (<c>Random.Shared</c>), the crypto
  /// generator (<c>RandomNumberGenerator</c>), and a <c>using static</c> or alias of
  /// <c>System.Random</c>.
  ///
  /// <para>The exceptions are rolls that decide nothing - timing and cosmetics - each by
  /// its line and reason. A roll that moves a price, a route or a verdict goes through the
  /// dice. Known gap: an exception names the line that MAKES the random source, so a
  /// later use of that same instance to decide something would slip past the scan
  /// (review catches it); none exists.</para>
  /// </summary>
  internal static readonly OrderRule DiceRule = new(
    "dice",
    "Roll the dice (Plugin.Dice, or the dice handed in) instead",
    [
      new(@"\bnew\s+(global::)?(System\s*\.\s*)?Random\s*\("),
      new(@"\bRandom\??\s+\w+\s*=\s*new\s*\("),
      new(@"\bRandom\s*\.\s*Shared\b"),
      new(@"\bRandomNumberGenerator\b"),
      new(@"\busing\s+static\s+(global::)?System\.Random\b"),
      new(@"\busing\s+\w+\s*=\s*(global::)?System\.Random\s*;"),
    ],
    [
      new("Dice.cs", null,
        "The dice themselves: RandomDice is the plugin's one random source for rolls that can change a price (live unseeded, seeded only when a test asks)."),
      new("Pacing.cs", "internal static int Click() => Jitter(Random.Shared, 100, 70);",
        "Timing: the executors' click-to-click step (30-170 ms). It decides when a click lands, never what is clicked or priced."),
      new("Pacing.cs", "internal static int Panel() => Jitter(Random.Shared, 500, 200);",
        "Timing: the executors' panel step (300-700 ms). It decides when, never what."),
      new("Pacing.cs", "internal static int Settle(int baseMs) => Jitter(Random.Shared, baseMs, baseMs * 3 / 10);",
        "Timing: a settle wait's +-30% band. It decides when, never what."),
      new("PinchHost.cs", "private readonly Random _random = new();",
        "Timing: ApplyJitter, the long waits' +-JitterMS (the beat before a board open, the bell reach). It moves no price."),
      new("CofferOrchestrator.cs", "private readonly Random _random = new();",
        "Timing: the coffer run's Pacing.Jitter waits between opens. It decides when, never which coffer."),
      new("DesynthOrchestrator.cs", "private readonly Random _random = new();",
        "Timing: the melt run's per-act jitter, its occasional long pause and the gap between pauses. It decides when, never what melts."),
      new("GcTurnInOrchestrator.cs", "private readonly System.Random _random = new();",
        "Timing: the turn-in run's per-item jitter, its occasional long pause and the gap between pauses. It decides when, never what is turned in."),
      new("GilStorage.Ledger.cs", "var pick = candidates[Random.Shared.Next(candidates.Count)];",
        "Cosmetic: which of the ten least-recently-shown quotes the dashboard shows."),
    ]);

  /// <summary>
  /// THE CHOICE RULE (round capsule 6b): every player choice during a Round is made in ONE
  /// place, the choice point (<see cref="ChoicePoint"/>), and applied in one file, the
  /// window's applier (<c>Windows/AccountantWindow.Choices.cs</c>). The reads, exactly as the
  /// patterns below catch them: a call of one of the conductor's presses (<c>StartRound</c>,
  /// <c>CommitHinge</c>, <c>PauseRound</c>, <c>ResumeRound</c>, <c>ReLook</c>,
  /// <c>CancelRound</c>, <c>DismissReport</c>, <c>FireRoundStage</c>) or of the
  /// port's cast (<c>FireTurnInPort</c>) or of the pinch's cancel (<c>CancelPinchRun</c>, the bell
  /// overlay's Cancel) or of the Review ruling/dismiss/item-rule helpers (<c>RuleRow</c>,
  /// <c>DismissRow</c>, <c>ApplyItemRule</c>) - the choice records of the same names, spelled
  /// <c>PlayerChoice.X</c>, are not calls; a write to or removal from the staging dictionary
  /// (<c>_actions[...] =</c>, <c>_actions.Remove</c>, <c>.Clear</c>, <c>.Add</c>,
  /// <c>.TryAdd</c>); and the melt's start (<c>StartMelt</c>).
  ///
  /// <para>The exceptions are the doors' own definitions and the flow's own moves, each by
  /// its line and reason: the conductor and the flow declare and forward these methods (and
  /// the pinch host and its executor the cancel), the Round's own stage abort cancels its
  /// pinch, the flow fires a stage on its own tick and clears a halt the wallet settled, and the
  /// window's executors stage the bell's standing leg, prune, drain and retire verbs the
  /// player did not press. Known gap: the rule reads call sites by name, so a press that
  /// reached the same effect through a new method would slip past it (review catches it).</para>
  /// </summary>
  internal static readonly OrderRule ChoiceRule = new(
    "choice",
    "Make the press a PlayerChoice through the choice point (Choices.Make, or Plugin.Accountant.Choices.Make) and put its body in the applier instead",
    [
      new(@"(?<!(?:PlayerChoice\s*\.\s*|record\s+))\b(StartRound|CommitHinge|PauseRound|ResumeRound|ReLook|CancelRound|DismissReport|FireRoundStage|FireTurnInPort|CancelPinchRun|RuleRow|DismissRow|ApplyItemRule)\s*\("),
      new(@"\b_actions\s*\[[^\]]*\]\s*=(?!=)"),
      new(@"\b_actions\s*\.\s*(Remove|Clear|Add|TryAdd)\s*\("),
      new(@"\bStartMelt\s*\("),
    ],
    [
      new("Windows/AccountantWindow.Choices.cs", null,
        "The applier itself: every choice's press body, moved here verbatim, and the one file allowed to run them."),
      new("Windows/AccountantWindow.cs", "_actions.Clear();",
        "RoundTornDown: the Round is over, so staged standing actions clear with it instead of leaking into the next Round. No press."),
      new("Windows/AccountantWindow.StandingState.cs", "_actions.Remove(_flagItems[id]);",
        "PruneFlagItems: housekeeping on the held-flag re-read - a verb staged on a flag that has closed goes with it. No press."),
      new("Windows/AccountantWindow.StandingState.cs", "_actions[r.Item] = new StagedVerb(StandingAction.Reprice, CallClassOf(r.Item));",
        "StageStandingLeg: the flow stages the bell's standing leg (the deck's reprice set) at fire time. The press was FireStage."),
      new("Windows/AccountantWindow.StandingState.cs", "_actions[r.Item] = new StagedVerb(StandingAction.Vendor, CallClassOf(r.Item));",
        "StageStandingLeg: the flow stages the bell's standing leg (the deck's pull set) at fire time. The press was FireStage."),
      new("Windows/AccountantWindow.StandingState.cs", "_actions.Remove(item);",
        "Executors, not presses: the bell's drain un-stages what it handed off (ExecuteStandingBatch), and RemoveItem retires a row its executor finished (the standing run, the vendor rider)."),
      new("Rounds/RoundConductor.cs", "internal void FireRoundStage(RoundStage stage, DeckState deck) => _flow.FireRoundStage(stage, deck);",
        "The definition: the conductor forwards its fire to the flow's one door."),
      new("Rounds/RoundConductor.cs", "void IRoundHost.ResumeRound() => ResumeRound();",
        "The flow's host forward: the flow asks the conductor to resume when the wallet clears its own halt."),
      new("Rounds/RoundConductor.cs", "internal void CommitHinge()",
        "The definition: the conductor's commit."),
      new("Rounds/RoundConductor.cs", "internal void PauseRound()",
        "The definition: the conductor's pause."),
      new("Rounds/RoundConductor.cs", "internal void ResumeRound()",
        "The definition: the conductor's one resume door."),
      new("Rounds/RoundConductor.cs", "internal void ReLook()",
        "The definition: the conductor's Re-Look."),
      new("Rounds/RoundConductor.cs", "internal void StartRound(RoundMode mode = RoundMode.FullRound)",
        "The definition: the conductor's start."),
      new("Rounds/RoundConductor.cs", "internal void CancelRound()",
        "The definition: the conductor's one cancel teardown."),
      new("Rounds/RoundConductor.cs", "internal void DismissReport()",
        "The definition: the conductor's report dismissal."),
      new("Rounds/RoundFlow.cs", "internal void FireRoundStage(RoundStage stage, DeckState deck)",
        "The definition: the flow's one door for a stage."),
      new("Rounds/RoundFlow.cs", "FireRoundStage(stage, deck);",
        "The flow's own auto-fire on the framework tick - the Round firing a stage it was cleared to, not a press."),
      new("Rounds/RoundFlow.cs", "_host.ResumeRound();",
        "The wallet's self-clear: a seal halt the turn-in made room for resumes itself. No press."),
      new("Rounds/IRoundHost.cs", "void ResumeRound();",
        "The definition: the flow's host seam declares the resume it asks for."),
      new("Actor.cs", "void StartMelt(List<DesynthItem> items, bool allEligibleSelected);",
        "The definition: the Actor's melt act, declared."),
      new("LiveActor.cs", "public void StartMelt(List<DesynthItem> items, bool allEligibleSelected)",
        "The definition: the Actor's melt act, live."),
      new("Recording/RecordingActor.cs", "public void StartMelt(List<DesynthItem> items, bool allEligibleSelected)",
        "The definition: the Actor's melt act, recorded (round capsule 7)."),
      new("Recording/RecordingActor.cs", "_inner.StartMelt(items, allEligibleSelected);",
        "The recording Actor hands the melt act it was asked for to the real Actor, once - the press was RunMelt."),
      new("Replaying/ReplayActor.cs", "public void StartMelt(List<DesynthItem> items, bool allEligibleSelected)",
        "The definition: the Actor's melt act, replayed (round capsule 8b) - it answers the recorded act and runs nothing; the press was RunMelt."),
      new("LiveActor.cs", "if (Plugin.PinchHost.PinchBusy) Plugin.PinchHost.CancelPinchRun(reason);",
        "StopStage: the Round's own abort of its pinch stage, scoped to its claim - reached from the Round's teardown, not a press."),
      new("PinchHost.cs", "internal void CancelPinchRun(string reason) => _pinch.CancelPinchRun(reason);",
        "The definition: the host forwards the pinch's cancel to its executor."),
      new("PinchRunExecutor.cs", "internal void CancelPinchRun(string reason)",
        "The definition: the pinch's cancel."),
    ]);

  /// <summary>The reason every gil capture exception gives (ruling 10).</summary>
  private const string CaptureBoundary =
    "Gil capture, not the Round (ruling 10): its witness is its record, and the door replays from it. Not debt, no follow-up.";

  /// <summary>
  /// THE WINDOW RULE (round capsule 6b): every addon lookup, window listener and window
  /// click on the Round's side lives in ONE pair of places - the Viewer's live side
  /// (<c>LiveGame.cs</c> and its <c>LiveGame.&lt;Domain&gt;.cs</c> partials) for the reads,
  /// the Actor's live side (<c>LiveActor.cs</c> and its <c>LiveActor.&lt;Domain&gt;.cs</c>
  /// partials) for the acts. The window members are live-only, like the Actor's raw acts
  /// (slice 6a): a replay never runs an executor, so they are not on <see cref="IGame"/> or
  /// <see cref="IActor"/>. The reads, exactly as the patterns below catch them: an addon
  /// lookup (<c>TryGetAddonByName</c>, <c>GetAddonByName</c>, bare or qualified),
  /// <c>IsAddonReady</c>, a window listener switched on or off (<c>AddonLifecycle</c>'s
  /// <c>RegisterListener</c> / <c>UnregisterListener</c>, on <c>Svc</c> or <c>Plugin</c>) and
  /// the listener service's type (<c>IAddonLifecycle</c>), an <c>AddonMaster</c> made (it
  /// reads and clicks), an ECommons window reader made (<c>new ReaderContextMenu(</c> and its
  /// kin), a window click (<c>Callback.Fire</c>, an addon's own <c>FireCallback(</c>), the
  /// hovered item (<c>GameGui.HoveredItem</c>), and a <c>using static</c> of
  /// <c>ECommons.GenericHelpers</c> (which lets a bare lookup through).
  ///
  /// <para>The exceptions sit outside the Round, each with its reason: gil capture's window
  /// watching, by name and for good (ruling 10); the board feed's own door; the Auto Pinch
  /// overlays, drawn on top of the game's windows; the settings' roster read; and on
  /// <c>Plugin</c>, the listener service's injection and the sell list's Ban/Unban gesture.
  /// Known gap: the check has a border. Capture's own lookups are excepted by file, so a
  /// Round window that started calling one of capture's helpers would slip past it (review
  /// catches it); and a native read or a close made through a pointer the Viewer handed back
  /// matches no pattern, so the rule holds the lookups, listeners and clicks, not every
  /// dereference.</para>
  /// </summary>
  internal static readonly OrderRule WindowRule = new(
    "window",
    "Look the window up and read it through the Viewer's live side (a LiveGame window partial), and click it or listen to it through the Actor's (a LiveActor window partial), instead",
    [
      new(@"\b(Try)?GetAddonByName\b"),
      new(@"\bIsAddonReady\b"),
      new(@"\bAddonLifecycle\s*\.\s*(RegisterListener|UnregisterListener)\b"),
      new(@"\bIAddonLifecycle\b"),
      new(@"\bnew\s+AddonMaster\s*\."),
      new(@"\bnew\s+Reader[A-Z]\w*\s*\("),
      new(@"\bCallback\s*\.\s*Fire\b"),
      new(@"\bFireCallback\s*\("),
      new(@"\bGameGui\s*\.\s*HoveredItem\b"),
      new(@"\busing\s+static\s+(global::)?ECommons\.GenericHelpers\b"),
    ],
    [
      new("LiveGame.cs", null,
        "The Viewer's live side: the window facts behind IGame's whole states (round capsule 6b)."),
      new("LiveGame.*.cs", null,
        "The Viewer's window partials: every addon lookup and window read the Round makes - open and ready, the roster, the sell list (the pinch's listing snapshot included) and the sell panel, the context menu, the supply list and the reward dialog, the salvage window - live-only beside IGame's whole states (round capsule 6b)."),
      new("LiveActor.cs", null,
        "The Actor's live side: the sell panel's close and cancel (ClosePanel, CancelPanelAfterThrow) and the Round's two window listeners (the greeting skip, the vendor-dismiss confirm), live-only: a replay never runs an executor (round capsule 6b)."),
      new("LiveActor.*.cs", null,
        "The Actor's window partials: every window click the Round makes - the roster, the retainer menu, the sell list and the sell panel, the context menu, the board's results window, the turn-in's list and dialogs, the salvage chain, the occupancy close - and the post-pinch hotkey's sell-panel watch, live-only: a replay never runs an executor (round capsule 6b)."),
      new("GilTrackEventListener.cs", null,
        $"The gil event listener's window watches (the roster, the board, quest and FATE rewards). {CaptureBoundary}"),
      new("ExchangeTracker.cs", null,
        $"The exchange windows' span (Repairs, the FC chest). {CaptureBoundary}"),
      new("SpecialExchangeTracker.cs", null,
        $"The special exchange windows' span (Custom Delivery, Wondrous Tails). {CaptureBoundary}"),
      new("FareTracker.cs", null,
        $"The transport fare's prompt. {CaptureBoundary}"),
      new("GameStateWitness.cs", null,
        $"The witness row's open gil windows. {CaptureBoundary}"),
      new("MarketBoardHandler.cs", null,
        "The board feed is its own door (the board rule's adapter): its RetainerSell and ItemSearchResult listeners arm the feed, and the feed's answers are recorded at the feed."),
      new("AutoPinchOverlay.cs", null,
        "An overlay drawn on top of the game's own windows (the inventory grids): a replay has no game windows to draw on."),
      new("AutoPinchOverlayWindow.cs", null,
        "An overlay drawn on top of the game's own windows (the roster, the sell list): a replay has no game windows to draw on."),
      new("Plugin.cs", "[PluginService] public static IAddonLifecycle AddonLifecycle { get; private set; } = null!;",
        "The service's injection point: Dalamud injects it on the plugin type, and only the board feed's adapter reads it."),
      new("Plugin.cs", "var hoveredItem = Svc.GameGui.HoveredItem;",
        "A manual-play gesture outside the Round: the Ban/Unban reads the hovered sell-list row (the menu's own index is -1 there)."),
    ]);

  /// <summary>
  /// THE PRICING RULE (round capsule 7d): every pricing pass decides through ONE door, the
  /// pricing door (<c>Recording/PricingRecorder.cs</c>, live <c>Plugin.PricingRecorder</c>),
  /// which records the pass's snapshot before it decides - a pass decided around it would
  /// leave a recorded Round with a price it cannot replay. The reads, exactly as the patterns
  /// below catch them: <c>PricingPass.Decide</c> named anywhere in code (a call, or the method
  /// group handed on as a delegate; <c>Scrooge.</c>-qualified or not), and a <c>using static</c>
  /// or alias of <c>PricingPass</c> (which would let a bare <c>Decide(</c> through).
  ///
  /// <para>The one exception is the door's own call, by its line. The pass's definition
  /// (<c>PricingPass.cs</c>, <c>internal static PricingVerdict Decide(</c>) is not spelled
  /// <c>PricingPass.Decide</c> and matches nothing. The tests decide through the pass directly
  /// (<c>RecordedPricingTests</c> runs both), but they live outside <c>Scrooge/</c>.</para>
  /// </summary>
  internal static readonly OrderRule PricingRule = new(
    "pricing",
    "Decide through the pricing door (Plugin.PricingRecorder.Decide, which records the snapshot first) instead",
    [
      new(@"\bPricingPass\s*\.\s*Decide\b"),
      new(@"\busing\s+static\s+(global::)?(Scrooge\s*\.\s*)?PricingPass\b"),
      new(@"\busing\s+\w+\s*=\s*(global::)?(Scrooge\s*\.\s*)?PricingPass\s*;"),
    ],
    [
      new("Recording/PricingRecorder.cs", "return PricingPass.Decide(snapshot);",
        "The pricing door itself: it records the snapshot, then decides it and hands the verdict back unchanged."),
    ]);

  /// <summary>
  /// THE SALE HISTORY RULE (the Draw and Drive chart's ticket 2): a retainer's sale history
  /// reaches its processing (<c>GilTracker.ProcessSaleHistory</c>) only from the hook, which
  /// records the hand-off (<c>Plugin.SaleHistoryRecorder.Handed</c>) on the line before, and
  /// from the replay, which hands a recorded one back. A second caller would move last-sale
  /// prices in a recorded Round with nothing in the capsule to replay it. The reads: the
  /// processing named anywhere in code (a call or a method group), and a <c>using static</c> or
  /// alias of <c>GilTracker</c> (which would let a bare call through). The processing's own
  /// definition is not spelled <c>GilTracker.ProcessSaleHistory</c> and matches nothing.
  /// </summary>
  internal static readonly OrderRule SaleHistoryRule = new(
    "sale-history",
    "Hand the sale history to the processing from the retainer-history hook, after Plugin.SaleHistoryRecorder.Handed records it,",
    [
      new(@"\bGilTracker\s*\.\s*ProcessSaleHistory\b"),
      new(@"\busing\s+static\s+(global::)?(Scrooge\s*\.\s*)?GilTracker\b"),
      new(@"\busing\s+\w+\s*=\s*(global::)?(Scrooge\s*\.\s*)?GilTracker\s*;"),
    ],
    [
      new("RetainerHistoryHook.cs", "GilTracker.ProcessSaleHistory(entries, retainerName);",
        "The hook itself: the line before records the hand-off, then this processes it."),
      new("Replaying/RoundReplayHost.cs", "=> GilTracker.ProcessSaleHistory(handOff.Sales, handOff.Retainer);",
        "The replay hands a recorded hand-off back to the processing at its place; a replay records nothing."),
    ]);

  /// <summary>Every order rule the plugin holds.</summary>
  public static IEnumerable<object[]> Rules()
    => [[ClockRule.Name], [GameRule.Name], [BoardRule.Name], [NetworkRule.Name], [DiceRule.Name], [ChoiceRule.Name], [WindowRule.Name], [PricingRule.Name], [SaleHistoryRule.Name]];

  private static OrderRule RuleNamed(string name) => name switch
  {
    "clock" => ClockRule,
    "game" => GameRule,
    "board" => BoardRule,
    "network" => NetworkRule,
    "dice" => DiceRule,
    "choice" => ChoiceRule,
    "window" => WindowRule,
    "pricing" => PricingRule,
    "sale-history" => SaleHistoryRule,
    _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such order rule."),
  };

  /// <summary>
  /// The plugin source directory, found by walking up from the test binaries to the
  /// directory that holds both <c>Scrooge.sln</c> and <c>Scrooge/Scrooge.csproj</c>.
  /// Throws rather than answering a guess: a scan of the wrong directory would pass.
  /// </summary>
  internal static string PluginSourceDir()
  {
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
    {
      if (File.Exists(Path.Combine(dir.FullName, "Scrooge.sln"))
          && File.Exists(Path.Combine(dir.FullName, "Scrooge", "Scrooge.csproj")))
        return Path.Combine(dir.FullName, "Scrooge");
    }
    throw new DirectoryNotFoundException(
      $"The order rule could not find the plugin source: no directory above {AppContext.BaseDirectory} "
      + "holds Scrooge.sln and Scrooge/Scrooge.csproj.");
  }

  /// <summary>Every plugin source file, relative to the source directory with forward slashes, build output excluded.</summary>
  internal static IReadOnlyList<string> PluginSourceFiles(string sourceDir)
    => Directory.EnumerateFiles(sourceDir, "*.cs", SearchOption.AllDirectories)
      .Select(path => Path.GetRelativePath(sourceDir, path).Replace('\\', '/'))
      .Where(rel => !rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
        && !rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase))
      .OrderBy(rel => rel, StringComparer.Ordinal)
      .ToList();

  /// <summary>
  /// The matcher: every line of <paramref name="text"/> that makes a read the rule
  /// names, whole-line comments skipped. Exceptions are not applied here.
  /// </summary>
  internal static IEnumerable<OrderBreach> Reads(OrderRule rule, string file, string text)
  {
    var lines = text.Split('\n');
    for (var i = 0; i < lines.Length; i++)
    {
      var line = lines[i].TrimEnd('\r');
      if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
      if (rule.Reads.Any(read => read.IsMatch(line)))
        yield return new OrderBreach(file, i + 1, line);
    }
  }

  /// <summary>
  /// Whether <paramref name="file"/> is the file an exception names. A name without a
  /// <c>*</c> is that one file. A name with one <c>*</c> is every file in the same
  /// directory whose name starts with what precedes the star and ends with what follows it
  /// (<c>LiveGame.*.cs</c>: the partials <c>LiveGame.&lt;X&gt;.cs</c>, never <c>LiveGame.cs</c>
  /// itself, which is named on its own, and never <c>LiveGameHelpers.cs</c>) - the star never
  /// crosses a directory.
  /// </summary>
  internal static bool FileMatches(string name, string file)
  {
    var star = name.IndexOf('*');
    if (star < 0) return file == name;
    var head = name[..star];
    var tail = name[(star + 1)..];
    return file.Length >= head.Length + tail.Length
      && file.StartsWith(head, StringComparison.Ordinal)
      && file.EndsWith(tail, StringComparison.Ordinal)
      && !file[head.Length..^tail.Length].Contains('/');
  }

  /// <summary>The exception that covers <paramref name="breach"/>, or null.</summary>
  private static OrderException? CoveredBy(OrderRule rule, OrderBreach breach)
    => rule.Exceptions.FirstOrDefault(ex => FileMatches(ex.File, breach.File)
      && (ex.Line is null || breach.Text.Contains(ex.Line, StringComparison.Ordinal)));

  [Theory]
  [MemberData(nameof(Rules))]
  public void NoDirectReadOutsideItsDoor(string ruleName)
  {
    var rule = RuleNamed(ruleName);
    var sourceDir = PluginSourceDir();
    var files = PluginSourceFiles(sourceDir);

    // Never vacuous: the plugin is a couple of hundred files, and every whole-file exception is one of them.
    Assert.True(files.Count >= 200, $"The order rule scanned only {files.Count} files under {sourceDir}; that is not the plugin.");
    foreach (var door in rule.Exceptions.Where(ex => ex.Line is null))
      Assert.Contains(files, file => FileMatches(door.File, file));

    var used = new HashSet<OrderException>();
    var breaches = new List<OrderBreach>();
    foreach (var file in files)
    {
      foreach (var read in Reads(rule, file, File.ReadAllText(Path.Combine(sourceDir, file))))
      {
        if (CoveredBy(rule, read) is { } exception) used.Add(exception);
        else breaches.Add(read);
      }
    }

    Assert.True(breaches.Count == 0,
      $"The {rule.Name} order rule: {breaches.Count} direct read(s) outside its one place. {rule.Remedy}, "
      + "or name an exception with its reason:\n  "
      + string.Join("\n  ", breaches.Select(b => $"Scrooge/{b}")));

    // An exception that excuses nothing is stale, and a stale exception is a hole for the next read.
    var stale = rule.Exceptions.Where(ex => !used.Contains(ex)).ToList();
    Assert.True(stale.Count == 0,
      $"The {rule.Name} order rule names exceptions that match no read - remove them:\n  "
      + string.Join("\n  ", stale.Select(ex => $"Scrooge/{ex.File}{(ex.Line is null ? "" : $" ({ex.Line})")}")));
  }

  [Theory]
  [MemberData(nameof(Rules))]
  public void EveryExceptionSaysWhy(string ruleName)
  {
    foreach (var exception in RuleNamed(ruleName).Exceptions)
      Assert.False(string.IsNullOrWhiteSpace(exception.Reason), $"Exception {exception.File} has no reason.");
  }

  [Fact]
  public void TheClockMatcher_FlagsEveryDirectReadOnItsOwnLine()
  {
    // Planted text, one stray read per line, each spelling the rule must catch.
    const string planted =
      "namespace Scrooge;\n"                                              // 1
      + "var a = DateTime.UtcNow;\n"                                      // 2
      + "var b = System.DateTime.Now;\n"                                  // 3
      + "var c = DateTime.Today;\n"                                       // 4
      + "var d = DateTimeOffset.UtcNow.ToUnixTimeSeconds();\n"            // 5
      + "var e = System.DateTimeOffset.Now;\n"                            // 6
      + "var f = Environment.TickCount64;\n"                              // 7
      + "var g = Environment.TickCount;\n"                                // 8
      + "var h = System.Diagnostics.Stopwatch.StartNew();\n"              // 9
      + "var i = new Stopwatch();\n"                                      // 10
      + "var j = Stopwatch.GetTimestamp();\n"                             // 11
      + "Log($\"started {DateTime.Now:h:mm tt}\");\n"                     // 12
      + "var k = TimeProvider.System.GetUtcNow();\n"                      // 13
      + "using static System.DateTime;\n"                                 // 14
      + "var l = ImGui.GetTime();\n"                                      // 15
      + "var m = ImGui.GetIO().DeltaTime;\n"                              // 16
      + "var n = 1; // trailing: DateTime.UtcNow\n"                       // 17
      + "using Clk = System.DateTimeOffset;\n"                            // 18
      + "var o = Svc.Framework.LastUpdateUTC;\n"                          // 19
      + "await Task.Delay(TimeSpan.FromSeconds(1.5), token);\n";          // 20

    var lines = Reads(ClockRule, "Planted.cs", planted).Select(b => b.Line).ToList();

    Assert.Equal(Enumerable.Range(2, 19), lines);
  }

  [Fact]
  public void TheClockMatcher_LeavesTheOneClockAndItsNeighboursAlone()
  {
    const string clean =
      "var a = Plugin.Clock.UtcNow;\n"
      + "var b = clock.UnixSeconds();\n"
      + "var c = Plugin.Clock.NowMs;\n"
      + "run.RunStopwatch.Restart();\n"
      + "var d = DateTime.MinValue;\n"
      + "var e = DateTimeOffset.FromUnixTimeSeconds(1);\n"
      + "var f = lookDone.ToLocalTime();\n"
      + "/// <see cref=\"DateTimeOffset.UtcNow\"/> named in a doc comment\n"
      + "    // DateTime.Now named in a whole-line comment\n"
      + "var g = \"Nowhere\";\n"
      + "await Plugin.Clock.Delay(TimeSpan.FromSeconds(1.5), token);\n";

    Assert.Empty(Reads(ClockRule, "Clean.cs", clean));
  }

  [Fact]
  public void AnExceptionCoversOnlyItsOwnLine()
  {
    // The clock rule's one exception is a whole file; a line-scoped one is pinned on a
    // rule made for the test (the game rule's own line exceptions are pinned below).
    var lineScoped = ClockRule with
    {
      Exceptions = [new("Planted.cs", "var sw = Stopwatch.StartNew();", "A test's own exception.")],
    };
    var excepted = Reads(lineScoped, "Planted.cs", "    var sw = Stopwatch.StartNew();\n").Single();
    var stray = Reads(lineScoped, "Planted.cs", "    var now = DateTimeOffset.UtcNow;\n").Single();
    var door = Reads(ClockRule, "Clock.cs", "  public long NowMs => Environment.TickCount64;\n").Single();
    var elsewhere = Reads(ClockRule, "GilStorage.Ledger.cs", "    var sw = System.Diagnostics.Stopwatch.StartNew();\n").Single();

    Assert.NotNull(CoveredBy(lineScoped, excepted));
    Assert.Null(CoveredBy(lineScoped, stray));
    Assert.NotNull(CoveredBy(ClockRule, door));
    Assert.Null(CoveredBy(ClockRule, elsewhere));
  }

  [Fact]
  public void TheGameMatcher_FlagsEveryDirectReadOnItsOwnLine()
  {
    // Planted text, one stray read per line, each spelling the rule must catch.
    const string planted =
      "namespace Scrooge;\n"                                                          // 1
      + "var a = InventoryManager.Instance();\n"                                      // 2
      + "var b = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentSalvage.Instance();\n" // 3
      + "var c = Svc.ClientState.TerritoryType;\n"                                    // 4
      + "Svc.ClientState.Logout += OnLogout;\n"                                       // 5
      + "if (Svc.Condition[ConditionFlag.Occupied]) return;\n"                        // 6
      + "foreach (var o in ECommons.DalamudServices.Svc.Objects) { }\n"               // 7
      + "if (!ECommons.GameHelpers.Player.Available) return;\n"                       // 8
      + "if (Player.Object is { } me) { }\n"                                          // 9
      + "using static FFXIVClientStructs.FFXIV.Client.Game.InventoryManager;\n"       // 10
      + "using static ECommons.DalamudServices.Svc;\n"                                // 11
      + "using P = ECommons.GameHelpers.Player;\n"                                    // 12
      + "var d = Instance();\n"                                                       // 13
      + "[PluginService] internal static IClientState ClientState { get; set; }\n"    // 14
      + "var e = Svc.PlayerState.ContentId;\n"                                        // 15
      + "var f = 1; // trailing: RetainerManager.Instance()\n"                        // 16
      + "using S = ECommons.DalamudServices.Svc;\n";                                  // 17

    var lines = Reads(GameRule, "Planted.cs", planted).Select(b => b.Line).ToList();

    Assert.Equal(Enumerable.Range(2, 16), lines);
  }

  [Fact]
  public void TheGameMatcher_LeavesTheDoorAndItsNeighboursAlone()
  {
    // The Viewer's own spellings, the sheets, and addon lookups (the window rule's).
    const string clean =
      "var a = Plugin.Game.Bag;\n"
      + "var b = Plugin.Game.Conditions[(int)ConditionFlag.Occupied];\n"
      + "if (game.Player is { } me) { }\n"
      + "Plugin.Game.Logout += OnLogout;\n"
      + "using Dalamud.Game.ClientState.Conditions;\n"
      + "using ECommons.GameHelpers;\n"
      + "var c = GenericHelpers.TryGetAddonByName<AtkUnitBase>(\"RetainerList\", out _);\n"
      + "var d = Svc.Data.GetExcelSheet<Item>();\n"
      + "var e = Plugin.Game.PlayerAvailable;\n"
      + "/// <see cref=\"InventoryManager.Instance\"/> named in a doc comment\n"
      + "    // Svc.Condition named in a whole-line comment\n";

    Assert.Empty(Reads(GameRule, "Clean.cs", clean));
  }

  [Fact]
  public void TheGameRule_ExceptsTheViewerAndTheActorWhole_AndAnActAnywhereElseFails()
  {
    // The act's handle is the Actor's: in its file it is covered, and the very same line
    // back in the executor it moved out of is a breach (round capsule slice 6a).
    var actAtHome = Reads(GameRule, "LiveActor.cs", "    var ctx = AgentInventoryContext.Instance();\n").Single();
    var actStrayed = Reads(GameRule, "CofferOrchestrator.cs", "    var ctx = AgentInventoryContext.Instance();\n").Single();
    var door = Reads(GameRule, "LiveGame.cs", "      var im = InventoryManager.Instance();\n").Single();

    Assert.NotNull(CoveredBy(GameRule, actAtHome));
    Assert.Null(CoveredBy(GameRule, actStrayed));
    Assert.NotNull(CoveredBy(GameRule, door));
  }

  [Fact]
  public void TheBoardMatcher_FlagsEveryDirectReadOnItsOwnLine()
  {
    // Planted text, one stray read per line, each spelling the rule must catch.
    const string planted =
      "namespace Scrooge;\n"                                                          // 1
      + "Plugin.MarketBoard.OfferingsReceived += OnOfferings;\n"                      // 2
      + "Svc.MarketBoard.HistoryReceived -= OnHistory;\n"                             // 3
      + "board.PurchaseReceived += OnPurchase;\n"                                     // 4
      + "private void OnOfferings(IMarketBoardCurrentOfferings offerings) { }\n"      // 5
      + "[PluginService] internal static IMarketBoard Board { get; set; }\n"          // 6
      + "using Dalamud.Game.Network.Structures;\n"                                    // 7
      + "var n = Plugin.MarketBoard;\n"                                               // 8
      + "var t = 1; // trailing: IMarketBoardHistory\n";                              // 9

    var lines = Reads(BoardRule, "Planted.cs", planted).Select(b => b.Line).ToList();

    Assert.Equal(Enumerable.Range(2, 8), lines);
  }

  [Fact]
  public void TheBoardMatcher_LeavesTheFeedAndItsNeighboursAlone()
  {
    const string clean =
      "_feed.ReceiveOfferings(batch);\n"
      + "var board = _mbHandler.GetBoard(itemId, hqOnly);\n"
      + "_taskManager.Enqueue(DelayMarketBoard, labels.Delay);\n"
      + "internal sealed class MarketBoardHandler : IDisposable\n"
      + "/// <see cref=\"IMarketBoard\"/> named in a doc comment\n"
      + "    // Plugin.MarketBoard.OfferingsReceived named in a whole-line comment\n";

    Assert.Empty(Reads(BoardRule, "Clean.cs", clean));
  }

  [Fact]
  public void TheBoardRule_ExceptsTheInjectionByItsLineAndTheAdapterWhole()
  {
    var injection = Reads(BoardRule, "Plugin.cs", "  [PluginService] public static IMarketBoard MarketBoard { get; private set; } = null!;\n").Single();
    var strayBesideIt = Reads(BoardRule, "Plugin.cs", "    MarketBoard.OfferingsReceived += OnOfferings;\n").Single();
    var adapter = Reads(BoardRule, "MarketBoardHandler.cs", "    Plugin.MarketBoard.OfferingsReceived += MarketBoardOnOfferingsReceived;\n").Single();

    Assert.NotNull(CoveredBy(BoardRule, injection));
    Assert.Null(CoveredBy(BoardRule, strayBesideIt));
    Assert.NotNull(CoveredBy(BoardRule, adapter));
  }

  [Fact]
  public void TheNetworkMatcher_FlagsEveryDirectReadOnItsOwnLine()
  {
    const string planted =
      "namespace Scrooge;\n"                                                          // 1
      + "private static readonly HttpClient Http = new();\n"                          // 2
      + "var r = await new System.Net.Http.HttpClient().GetAsync(url);\n"             // 3
      + "var h = new SocketsHttpHandler();\n"                                         // 4
      + "using var wc = new WebClient();\n"                                           // 5
      + "var q = WebRequest.Create(url);\n"                                           // 6
      + "var ws = new ClientWebSocket();\n"                                           // 7
      + "var tcp = new TcpClient(host, 443);\n"                                       // 8
      + "var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);\n" // 9
      + "var n = 1; // trailing: HttpClient\n";                                       // 10

    var lines = Reads(NetworkRule, "Planted.cs", planted).Select(b => b.Line).ToList();

    Assert.Equal(Enumerable.Range(2, 9), lines);
  }

  [Fact]
  public void TheNetworkMatcher_LeavesTheDoorAndItsNeighboursAlone()
  {
    const string clean =
      "var reply = await network.GetAsync(url, token);\n"
      + "stats = await UniversalisClient.FetchAsync(Plugin.Network, world, ids, token);\n"
      + "using var response = new HttpResponseMessage(HttpStatusCode.NotFound);\n"
      + "catch (HttpRequestException ex) { }\n"
      + "/// <see cref=\"HttpClient\"/> named in a doc comment\n"
      + "    // HttpClient named in a whole-line comment\n";

    Assert.Empty(Reads(NetworkRule, "Clean.cs", clean));
  }

  [Fact]
  public void TheSaleHistoryRule_FlagsEveryOtherCaller_AndExceptsTheHookAndTheReplayByTheirLines()
  {
    const string planted =
      "namespace Scrooge;\n"                                                          // 1
      + "GilTracker.ProcessSaleHistory(sales, name);\n"                               // 2
      + "Scrooge.GilTracker . ProcessSaleHistory(sales, name);\n"                     // 3
      + "Action<IReadOnlyList<SaleHistoryEntry>, string> f = GilTracker.ProcessSaleHistory;\n" // 4
      + "using static Scrooge.GilTracker;\n"                                          // 5
      + "using G = global::Scrooge.GilTracker;\n"                                     // 6
      + "public static void ProcessSaleHistory(IReadOnlyList<SaleHistoryEntry> entries, string retainerName)\n" // 7
      + "    // GilTracker.ProcessSaleHistory named in a whole-line comment\n"        // 8
      + "GilTracker.SnapshotListings();\n";                                           // 9

    Assert.Equal([2, 3, 4, 5, 6], Reads(SaleHistoryRule, "Planted.cs", planted).Select(b => b.Line));

    var hook = Reads(SaleHistoryRule, "RetainerHistoryHook.cs", "        GilTracker.ProcessSaleHistory(entries, retainerName);\n").Single();
    var replay = Reads(SaleHistoryRule, "Replaying/RoundReplayHost.cs", "    => GilTracker.ProcessSaleHistory(handOff.Sales, handOff.Retainer);\n").Single();
    var strayInTheHook = Reads(SaleHistoryRule, "RetainerHistoryHook.cs", "        GilTracker.ProcessSaleHistory(more, retainerName);\n").Single();
    var elsewhere = Reads(SaleHistoryRule, "GilTrackEventListener.cs", "    GilTracker.ProcessSaleHistory(entries, retainerName);\n").Single();

    Assert.NotNull(CoveredBy(SaleHistoryRule, hook));
    Assert.NotNull(CoveredBy(SaleHistoryRule, replay));
    Assert.Null(CoveredBy(SaleHistoryRule, strayInTheHook));
    Assert.Null(CoveredBy(SaleHistoryRule, elsewhere));
  }

  [Fact]
  public void TheDiceMatcher_FlagsEveryDirectReadOnItsOwnLine()
  {
    const string planted =
      "namespace Scrooge;\n"                                                          // 1
      + "private readonly Random _random = new Random();\n"                           // 2
      + "private readonly Random _r = new();\n"                                       // 3
      + "private readonly System.Random _s = new();\n"                                // 4
      + "var roll = new System.Random(42).Next(3);\n"                                 // 5
      + "var pick = Random.Shared.Next(3);\n"                                         // 6
      + "var b = RandomNumberGenerator.GetInt32(3);\n"                                // 7
      + "using static System.Random;\n"                                               // 8
      + "using Rng = System.Random;\n"                                                // 9
      + "Random? maybe = new(7);\n"                                                   // 10
      + "var n = 1; // trailing: Random.Shared\n";                                    // 11

    var lines = Reads(DiceRule, "Planted.cs", planted).Select(b => b.Line).ToList();

    Assert.Equal(Enumerable.Range(2, 10), lines);
  }

  [Fact]
  public void TheDiceMatcher_LeavesTheDiceAndItsNeighboursAlone()
  {
    const string clean =
      "var roll = dice.Next(3);\n"
      + "var price = UndercutWrite.Apply(listing, false, false, style, Plugin.Dice);\n"
      + "internal static int Jitter(Random rng, int baseMs, int band)\n"
      + "var offset = (int)(((rng.NextDouble() * 2.0) - 1.0) * band);\n"
      + "if (task.IsRandom) { }\n"
      + "/// <see cref=\"Random.Shared\"/> named in a doc comment\n"
      + "    // new Random() named in a whole-line comment\n";

    Assert.Empty(Reads(DiceRule, "Clean.cs", clean));
  }

  [Fact]
  public void TheDiceRule_ExceptsTimingByItsLineAndTheDiceWhole()
  {
    var timing = Reads(DiceRule, "PinchHost.cs", "  private readonly Random _random = new();\n").Single();
    var strayBesideIt = Reads(DiceRule, "PinchHost.cs", "    var roll = Random.Shared.Next(3);\n").Single();
    var dice = Reads(DiceRule, "Dice.cs", "  internal RandomDice() => _random = new Random();\n").Single();
    var elsewhere = Reads(DiceRule, "MarketBoardHandler.cs", "  private readonly Random _random = new Random();\n").Single();

    Assert.NotNull(CoveredBy(DiceRule, timing));
    Assert.Null(CoveredBy(DiceRule, strayBesideIt));
    Assert.NotNull(CoveredBy(DiceRule, dice));
    Assert.Null(CoveredBy(DiceRule, elsewhere));
  }

  [Fact]
  public void TheChoiceMatcher_FlagsEveryDirectPressOnItsOwnLine()
  {
    const string planted =
      "namespace Scrooge;\n"                                                          // 1
      + "if (ImGui.Button(\"Make the Rounds\")) _conductor.StartRound();\n"            // 2
      + "_conductor.CommitHinge();\n"                                                  // 3
      + "if (ImGui.SmallButton(\"Pause here\")) _conductor.PauseRound();\n"            // 4
      + "Plugin.Accountant.Conductor.ResumeRound();\n"                                 // 5
      + "_conductor.ReLook();\n"                                                       // 6
      + "_conductor.CancelRound();\n"                                                  // 7
      + "_conductor.DismissReport();\n"                                                // 8
      + "_conductor.FireRoundStage(step, deck);\n"                                     // 9
      + "FireTurnInPort();\n"                                                          // 10
      + "Plugin.Actor.ClearOccupancyThen(\"port\", () => FireTurnInPort(), _ => { });\n" // 11
      + "_actions[item] = new StagedVerb(action, CallClassOf(item));\n"                // 12
      + "_actions.Remove(item);\n"                                                     // 13
      + "_actions.Clear();\n"                                                          // 14
      + "Plugin.Actor.StartMelt(items, allEligibleSelected);\n"                        // 15
      + "_host.CancelPinchRun(\"you cancelled it at the button\");\n"                  // 16
      + "RuleRow(LiveTargetAt(rule.RowKey), rule.RowKey, rule.Exit);\n"               // 17
      + "DismissRow(row);\n"                                                          // 18
      + "var n = 1; // trailing: _conductor.PauseRound();\n";                          // 19

    var lines = Reads(ChoiceRule, "Planted.cs", planted).Select(b => b.Line).ToList();

    Assert.Equal(Enumerable.Range(2, 18), lines);
  }

  [Fact]
  public void TheChoiceMatcher_LeavesTheChoicePointAndItsNeighboursAlone()
  {
    const string clean =
      "if (ImGui.Button(\"Make the Rounds\")) _choices.Make(new PlayerChoice.StartRound());\n"
      + "_choices.Make(new PlayerChoice.PauseRound());\n"
      + "Plugin.Accountant.Choices.Make(new PlayerChoice.ResumeRound());\n"
      + "case PlayerChoice.DismissReport:\n"
      + "Plugin.Accountant.Choices.Make(new PlayerChoice.CancelPinch());\n"
      + "_choices.Make(new PlayerChoice.RuleRow(row.Key, cell.Exit));\n"
      + "_choices.Make(new PlayerChoice.DismissStanding(row.Key));\n"
      + "_round.ArmReLook();\n"
      + "Hinge.CommitTheHinge(joiners, sets, melt, churn);\n"
      + "var decision = LanePricing.Decide(board, lane, velocity, cfg);\n"
      + "_actions.TryGetValue(item, out var staged);\n"
      + "if (_actions.ContainsKey(item)) return;\n"
      + "if (_actions[item].Action == StandingAction.Pull) return;\n"
      + "/// <see cref=\"RoundConductor.ResumeRound\"/> named in a doc comment\n"
      + "    // _conductor.CancelRound() named in a whole-line comment\n";

    Assert.Empty(Reads(ChoiceRule, "Clean.cs", clean));
  }

  [Fact]
  public void TheChoiceRule_ExceptsTheApplierWhole_AndAPressAnywhereElseFails()
  {
    var atHome = Reads(ChoiceRule, "Windows/AccountantWindow.Choices.cs", "        _conductor.PauseRound();\n").Single();
    var strayed = Reads(ChoiceRule, "Windows/AccountantWindow.Wizard.cs", "    if (ImGui.SmallButton(\"Pause here###roundPause\")) _conductor.PauseRound();\n").Single();
    var definition = Reads(ChoiceRule, "Rounds/RoundConductor.cs", "  internal void PauseRound()\n").Single();
    var callerBesideIt = Reads(ChoiceRule, "Rounds/RoundConductor.cs", "    PauseRound();\n").Single();
    var pruneAllowed = Reads(ChoiceRule, "Windows/AccountantWindow.StandingState.cs", "      _actions.Remove(_flagItems[id]);\n").Single();
    var removeElsewhere = Reads(ChoiceRule, "Windows/AccountantWindow.Review.cs", "      _actions.Remove(item);\n").Single();

    Assert.NotNull(CoveredBy(ChoiceRule, atHome));
    Assert.Null(CoveredBy(ChoiceRule, strayed));
    Assert.NotNull(CoveredBy(ChoiceRule, definition));
    Assert.Null(CoveredBy(ChoiceRule, callerBesideIt));
    Assert.NotNull(CoveredBy(ChoiceRule, pruneAllowed));
    Assert.Null(CoveredBy(ChoiceRule, removeElsewhere));
  }

  [Fact]
  public void TheWindowMatcher_FlagsEveryDirectReadOnItsOwnLine()
  {
    // Planted text, one stray lookup, listener or click per line, each spelling the rule must catch.
    const string planted =
      "namespace Scrooge;\n"                                                                          // 1
      + "if (GenericHelpers.TryGetAddonByName<AtkUnitBase>(\"RetainerList\", out var addon)) { }\n"   // 2
      + "if (TryGetAddonByName<AtkUnitBase>(\"RetainerList\", out _)) { }\n"                           // 3
      + "var ready = GenericHelpers.IsAddonReady(addon);\n"                                            // 4
      + "if (IsAddonReady(addon)) { }\n"                                                               // 5
      + "var a = Svc.GameGui.GetAddonByName(\"SelectYesno\");\n"                                       // 6
      + "Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, \"RetainerSell\", OnSell);\n"       // 7
      + "Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, \"ItemSearchResult\", OnBoard);\n" // 8
      + "private readonly IAddonLifecycle.AddonEventDelegate _handler = OnSell;\n"                    // 9
      + "new AddonMaster.SelectString(addon).Entries[2].Select();\n"                                   // 10
      + "var reader = new ReaderContextMenu(addon);\n"                                                 // 11
      + "ECommons.Automation.Callback.Fire(addon, true, 2, index);\n"                                  // 12
      + "addon->FireCallback(1, values, true);\n"                                                      // 13
      + "var hovered = Svc.GameGui.HoveredItem;\n"                                                     // 14
      + "using static ECommons.GenericHelpers;\n"                                                      // 15
      + "var n = 1; // trailing: GenericHelpers.IsAddonReady(addon)\n";                                // 16

    var lines = Reads(WindowRule, "Planted.cs", planted).Select(b => b.Line).ToList();

    Assert.Equal(Enumerable.Range(2, 15), lines);
  }

  [Fact]
  public void TheWindowMatcher_LeavesTheDoorAndItsNeighboursAlone()
  {
    // The doors' own spellings, the listener's event types, the pure menu check, and a
    // native read through a handle the Viewer gave back (the known gap: no pattern).
    const string clean =
      "if (LiveGame.IsOpen(\"RetainerSellList\")) { }\n"
      + "var ready = LiveGame.IsReady(addonName);\n"
      + "if (LiveGame.TryGetReadyWindow(\"ContextMenu\", out var addon)) { }\n"
      + "LiveActor.ClickContextMenuRow(addon, 0);\n"
      + "LiveActor.WatchSellPanel(RetainerSellPostSetup);\n"
      + "private void RetainerSellPostSetup(AddonEvent type, AddonArgs args) { }\n"
      + "using ECommons.UIHelpers.AddonMasterImplementations;\n"
      + "internal static bool IsItemMannequin(List<ContextMenuEntry> contextMenuEntries)\n"
      + "var node = addon->RootNode;\n"
      + "var callback = new Callback();\n"
      + "/// <see cref=\"GenericHelpers.TryGetAddonByName\"/> named in a doc comment\n"
      + "    // Callback.Fire named in a whole-line comment\n";

    Assert.Empty(Reads(WindowRule, "Clean.cs", clean));
  }

  [Fact]
  public void TheWindowRule_ExceptsTheViewerAndTheActorWhole_AndALookupAnywhereElseFails()
  {
    // The window's lookup is the Viewer's and its click the Actor's, partials included: in
    // their files they are covered, and the very same line back in the executor it moved
    // out of is a breach (round capsule 6b).
    const string lookup = "    if (GenericHelpers.TryGetAddonByName<AtkUnitBase>(\"RetainerList\", out var addon) && GenericHelpers.IsAddonReady(addon))\n";
    const string click = "    ECommons.Automation.Callback.Fire(addon, true, 1, index, ECommons.Automation.Callback.ZeroAtkValue);\n";
    var readAtHome = Reads(WindowRule, "LiveGame.Retainer.cs", lookup).Single();
    var readInTheViewer = Reads(WindowRule, "LiveGame.cs", lookup).Single();
    var readStrayed = Reads(WindowRule, "StandingOrchestrator.cs", lookup).Single();
    var clickAtHome = Reads(WindowRule, "LiveActor.TurnIn.cs", click).Single();
    var clickStrayed = Reads(WindowRule, "GcTurnInOrchestrator.cs", click).Single();
    var capture = Reads(WindowRule, "FareTracker.cs", "    Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, \"SelectYesno\", OnYesnoSetup);\n").Single();
    // The pinch's listing snapshot is a Round read: its sell-list lookup is the Viewer's
    // (LiveGame.ReadSellList), and the same line back in GilTracker is a breach.
    const string snapshot = "    if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>(\"RetainerSellList\", out var addon) || !GenericHelpers.IsAddonReady(addon))\n";
    var snapshotAtHome = Reads(WindowRule, "LiveGame.Retainer.cs", snapshot).Single();
    var snapshotStrayed = Reads(WindowRule, "GilTracker.cs", snapshot).Single();
    var helperBesideTheDoor = Reads(WindowRule, "LiveGameHelpers.cs", lookup).Single();

    Assert.NotNull(CoveredBy(WindowRule, readAtHome));
    Assert.NotNull(CoveredBy(WindowRule, readInTheViewer));
    Assert.Null(CoveredBy(WindowRule, readStrayed));
    Assert.NotNull(CoveredBy(WindowRule, clickAtHome));
    Assert.Null(CoveredBy(WindowRule, clickStrayed));
    Assert.NotNull(CoveredBy(WindowRule, capture));
    Assert.NotNull(CoveredBy(WindowRule, snapshotAtHome));
    Assert.Null(CoveredBy(WindowRule, snapshotStrayed));
    Assert.Null(CoveredBy(WindowRule, helperBesideTheDoor));
  }

  [Fact]
  public void AStarredExceptionNamesAFileAndItsPartials_InItsOwnDirectoryOnly()
  {
    // The doors' partials, by the dot before the star: LiveGame.<X>.cs and LiveActor.<X>.cs.
    Assert.True(FileMatches("LiveGame.*.cs", "LiveGame.Retainer.cs"));
    Assert.True(FileMatches("LiveActor.*.cs", "LiveActor.TurnIn.cs"));
    Assert.False(FileMatches("LiveGame.*.cs", "LiveGame.cs"));
    Assert.False(FileMatches("LiveGame.*.cs", "LiveGameHelpers.cs"));
    Assert.False(FileMatches("LiveActor.*.cs", "LiveActorHelpers.cs"));
    Assert.False(FileMatches("LiveGame.*.cs", "LiveActor.Retainer.cs"));
    Assert.False(FileMatches("LiveGame.*.cs", "Windows/LiveGame.Retainer.cs"));
    Assert.False(FileMatches("LiveGame.*.cs", "LiveGame.Retainer/Stray.cs"));
    Assert.False(FileMatches("LiveGame.*.cs", "LiveGame.Retainer.cshtml"));
    Assert.True(FileMatches("LiveGame.cs", "LiveGame.cs"));
    Assert.False(FileMatches("LiveGame.cs", "LiveGame.Retainer.cs"));

    // The window rule's own exceptions hold exactly the doors and their partials: a
    // helper file beside them, LiveGameHelpers.cs or LiveActorHelpers.cs, is not excepted.
    static bool Excepted(string file) => WindowRule.Exceptions.Any(ex => ex.Line is null && FileMatches(ex.File, file));
    Assert.True(Excepted("LiveGame.cs"));
    Assert.True(Excepted("LiveGame.Retainer.cs"));
    Assert.True(Excepted("LiveActor.cs"));
    Assert.True(Excepted("LiveActor.Salvage.cs"));
    Assert.False(Excepted("LiveGameHelpers.cs"));
    Assert.False(Excepted("LiveActorHelpers.cs"));
  }

  [Fact]
  public void ThePricingMatcher_FlagsEveryDirectDecideOnItsOwnLine()
  {
    // Planted text, one stray decide per line, each spelling the rule must catch.
    const string planted =
      "namespace Scrooge;\n"                                                          // 1
      + "var verdict = PricingPass.Decide(snapshot);\n"                               // 2
      + "var v = Scrooge.PricingPass . Decide(s);\n"                                  // 3
      + "Func<PricingSnapshot, PricingVerdict> decide = PricingPass.Decide;\n"        // 4
      + "using static Scrooge.PricingPass;\n"                                         // 5
      + "using Pass = Scrooge.PricingPass;\n"                                         // 6
      + "var n = 1; // trailing: PricingPass.Decide(s)\n";                            // 7

    var lines = Reads(PricingRule, "Planted.cs", planted).Select(b => b.Line).ToList();

    Assert.Equal(Enumerable.Range(2, 6), lines);
  }

  [Fact]
  public void ThePricingMatcher_LeavesTheDoorAndItsNeighboursAlone()
  {
    const string clean =
      "var verdict = Plugin.PricingRecorder.Decide(snapshot);\n"
      + "internal static PricingVerdict Decide(PricingSnapshot s)\n"
      + "var lane = LanePricing.Decide(rows, sales, config);\n"
      + "var plan = CachedPost.Decide(look, now);\n"
      + "var floor = PricingPass.FloorOf(item);\n"
      + "/// <see cref=\"PricingPass.Decide\"/> named in a doc comment\n"
      + "    // PricingPass.Decide(snapshot) named in a whole-line comment\n";

    Assert.Empty(Reads(PricingRule, "Clean.cs", clean));
  }

  [Fact]
  public void ThePricingRule_ExceptsTheDoorByItsLine_AndADecideAnywhereElseFails()
  {
    var door = Reads(PricingRule, "Recording/PricingRecorder.cs", "    return PricingPass.Decide(snapshot);\n").Single();
    var strayInTheDoor = Reads(PricingRule, "Recording/PricingRecorder.cs", "    var again = PricingPass.Decide(snapshot);\n").Single();
    var strayInThePipeline = Reads(PricingRule, "ItemPricingPipeline.cs", "      var verdict = PricingPass.Decide(snapshot);\n").Single();

    Assert.NotNull(CoveredBy(PricingRule, door));
    Assert.Null(CoveredBy(PricingRule, strayInTheDoor));
    Assert.Null(CoveredBy(PricingRule, strayInThePipeline));
  }
}
