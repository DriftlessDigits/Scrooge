using System;
using Dalamud.Game.Command;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Inventory;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.DalamudServices;
using Scrooge.Windows;

namespace Scrooge;

/// <summary>
/// Plugin entry point. Dalamud instantiates this class and injects services
/// via [PluginService]. Registers the /scrooge and /giltrack commands and sets up the UI.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
  // Dalamud injects these via [PluginService] attribute - available globally as Plugin.ServiceName
  [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
  [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
  [PluginService] public static IMarketBoard MarketBoard { get; private set; } = null!;
  [PluginService] public static IKeyState KeyState { get; private set; } = null!;
  [PluginService] public static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
  [PluginService] public static IChatGui ChatGui { get; private set; } = null!;
  [PluginService] public static IContextMenu ContextMenu { get; private set; } = null!;

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
  public static Configuration Configuration { get; private set; } // will never be null
  public static DalamudLinkPayload ConfigLinkPayload { get; private set; } = null!;
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

  /// <summary>
  /// Session capsule recorder (<see cref="Recording.RoundRecorder"/>) for Rounds. Built
  /// first so the recording seams below capture against this single instance.
  /// </summary>
  internal static Recording.RoundRecorder Recorder { get; } = new();

#if DEBUG
  /// <summary>
  /// Applies recorded mid-Round settings during capsule replay without saving to disk. Debug-only.
  /// </summary>
  internal static void ReplaySettings(Configuration config) => Configuration = config;

  /// <summary>
  /// Active replay session opened from <see cref="Replaying.ReplaySwitch"/> before the
  /// plugin seams below are constructed, or null when running live. Debug-only.
  /// </summary>
  internal static Replaying.ReplaySession? Replay { get; } = Replaying.ReplaySwitch.Open();
#endif

  /// <summary>
  /// Single live clock (<see cref="IClock"/>) for wall-time and steady-millisecond reads.
  /// Read-only property initialized at startup; pure test-linked logic receives <see cref="IClock"/>
  /// as a parameter.
  /// </summary>
  internal static IClock Clock { get; } =
#if DEBUG
    (IClock?)Replay?.Clock ??
#endif
    new SystemClock();

  /// <summary>
  /// Single live game-state viewer (<see cref="IGame"/>) wrapping <see cref="LiveGame"/> in a
  /// recording decorator when capturing a capsule. Lazy until first read; pure logic accepts
  /// <see cref="IGame"/> or snapshots as arguments.
  /// </summary>
  internal static IGame Game { get; } =
#if DEBUG
    (IGame?)Replay?.Game ??
#endif
    new Recording.RecordingGame(new LiveGame(), Recorder);

  /// <summary>
  /// Single live game-action actor (<see cref="IActor"/>) wrapping <see cref="LiveActor"/> in a
  /// recording decorator when capturing a capsule. Raw addon helpers live as static methods on
  /// <see cref="LiveActor"/> and do not execute under replay.
  /// </summary>
  internal static IActor Actor { get; } =
#if DEBUG
    (IActor?)Replay?.Actor ??
#endif
    new Recording.RecordingActor(new LiveActor(), Recorder);

  /// <summary>
  /// Single unseeded dice (<see cref="IDice"/>) wrapping <see cref="RandomDice"/> in a
  /// recording decorator so every undercut roll is deterministic under replay.
  /// </summary>
  internal static IDice Dice { get; } =
#if DEBUG
    (IDice?)Replay?.Dice ??
#endif
    new Recording.RecordingDice(new RandomDice(), Recorder);

  /// <summary>
  /// Single HTTP transport (<see cref="INetwork"/>) wrapping <see cref="HttpNetwork"/> in a
  /// recording decorator for Universalis fetches so raw responses can be replayed.
  /// </summary>
  internal static INetwork Network { get; } =
#if DEBUG
    (INetwork?)Replay?.Network ??
#endif
    new Recording.RecordingNetwork(new HttpNetwork(), Recorder);

  /// <summary>
  /// Recording decorator over pricing passes (<see cref="Recording.PricingRecorder"/>),
  /// capturing live panel snapshots before delegating to <see cref="PricingPass.Decide"/>.
  /// </summary>
  internal static Recording.PricingRecorder PricingRecorder { get; } = new(Recorder);

  /// <summary>
  /// Records each retainer sell-list read (<see cref="Recording.SellListRecorder"/>) when changed.
  /// </summary>
  internal static Recording.SellListRecorder SellListRecorder { get; } = new(Recorder);

  /// <summary>
  /// Records retainer sale-history packets (<see cref="Recording.SaleHistoryRecorder"/>)
  /// before processing.
  /// </summary>
  internal static Recording.SaleHistoryRecorder SaleHistoryRecorder { get; } = new(Recorder);

  internal static PinchHost PinchHost { get; private set; } = null!;

  /// <summary>Active run data. Null when no run is in progress.</summary>
  internal static RunData? CurrentRun { get; set; }

  /// <summary>
  /// Round run-log window combining persisted <c>round_log</c> history with the live run.
  /// Also accessed via reflection by <c>Scrooge.Bench</c>.
  /// </summary>
  internal static RunLogWindow RunLog { get; private set; } = null!;

  /// <summary>
  /// Main Gil Dashboard window. Also accessed via reflection by <c>Scrooge.Bench</c>.
  /// </summary>
  internal static GilWindow GilDashboard { get; private set; } = null!;

  /// <summary>
  /// Accountant Round wizard window and stage host. Also accessed via reflection by <c>Scrooge.Bench</c>.
  /// </summary>
  internal static AccountantWindow Accountant { get; private set; } = null!;

  internal static GcTurnInOrchestrator GcTurnIn { get; private set; } = null!;

  /// <summary>Null when GilStorage failed to initialize - yield persistence disabled.</summary>
  internal static DesynthYieldStore? DesynthYieldStore { get; private set; }

  /// <summary>
  /// Persisted Round header and transcript store. Null when GilStorage failed to initialize,
  /// in which case Rounds run in memory without persistence.
  /// </summary>
  internal static RoundLogStore? RoundLogStore { get; private set; }

  internal static DesynthYieldTracker DesynthYieldTracker { get; private set; } = null!;

  internal static StandingOrchestrator StandingOrchestrator { get; private set; } = null!;

  internal static DesynthPreviewWindow DesynthPreview { get; private set; } = null!;

  /// <summary>
  /// Market-board mirror inspection window. Also accessed via reflection by <c>Scrooge.Bench</c>.
  /// </summary>
  internal static BoardMirrorWindow BoardMirror { get; private set; } = null!;

  internal static DesynthOrchestrator DesynthOrchestrator { get; private set; } = null!;

  internal static CofferOrchestrator CofferOrchestrator { get; private set; } = null!;

  internal static DesynthLauncher DesynthLauncher { get; private set; } = null!;

  /// <summary>
  /// Records <see cref="RunFlow"/> completion events; subscribed first so completions enter
  /// the capsule before downstream handlers react.
  /// </summary>
  private readonly Recording.CompletionRecorder _completionRecorder = new(Recorder);

  private VentureReturnTracker? _ventureReturnTracker;
  private CofferPullWatcher? _cofferPullWatcher;
  private DtrToday? _dtrToday;
  private RetainerHistoryHook? _retainerHistoryHook;
  private GilTrackEventListener? _gilTrackListener;
  private ExchangeTracker? _exchangeTracker;
  private FareTracker? _fareTracker;
  private SpecialExchangeTracker? _specialExchangeTracker;
  private GilWitness? _gilWitness;
  private ChallengeLogWatch? _challengeLogWatch;

  public readonly WindowSystem WindowSystem = new("Scrooge");
  /// <summary>
  /// Plugin settings window. Also accessed via reflection by <c>Scrooge.Bench</c>.
  /// </summary>
  internal static ConfigWindow ConfigWindow { get; private set; } = null!;

  public Plugin()
  {
    Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
    ConfigWindow = new ConfigWindow();
    WindowSystem.AddWindow(ConfigWindow);

    CommandManager.AddHandler("/scrooge", new CommandInfo(OnScroogeCommand)
    {
      HelpMessage = "Opens the Scrooge gil dashboard (/scrooge round = the Round, ledger/pulse = Pulse tab, log = the run transcript, config = settings, sitrep = diagnostics to clipboard)"
    });

    // Register chat link handler - clicking Scrooge's chat output opens the dashboard
    ConfigLinkPayload = ChatGui.AddChatLinkHandler(0, (id, _) => ToggleMainUi());

    ECommonsMain.Init(PluginInterface, this);
    Svc.Log.Information($"build {BuildStamp.Line}");
    // The Viewer's pure condition-flag numbers against Dalamud's enum: a renumbered flag is loud.
    foreach (var drift in LiveGame.ConditionFlagDrift()) Svc.Log.Error(drift);
    PinchHost = new PinchHost();
    WindowSystem.AddWindow(new AutoPinchOverlayWindow(PinchHost));

    RunLog = new RunLogWindow();
    WindowSystem.AddWindow(RunLog);

    // Gil tracking
    try
    {
      GilStorage.Initialize();
      DesynthYieldStore = new DesynthYieldStore(GilStorage.Connection);
      DesynthYieldStore.YieldCaptured += RunLog.OnYieldCaptured;
      RoundLogStore = new RoundLogStore(GilStorage.Connection);
    }
    catch (Exception ex)
    {
      // Storage failed CLOSED: GilStorage nulled its connection on the way out, so
      // GilStorage.StorageAvailable is false and every read through
      // GilStorage.Connection now throws instead of quietly answering off a
      // half-migrated database. The stores above were never built, so the desynth
      // and Round-transcript features sit out the session; the rest of the plugin
      // still runs, and the call sites that reach storage without asking will
      // surface as caught exceptions rather than as wrong numbers.
      Svc.Log.Error(ex, "[GilTrack] Failed to initialize database — storage unavailable this session; " +
        "desynth yield capture and the Round transcript are off, and any feature that reads storage will fail loudly");
    }

    try
    {
      _retainerHistoryHook = new RetainerHistoryHook();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "RetainerHistory hook failed — gil tracking will not capture sale history");
    }

    try
    {
      _gilTrackListener = new GilTrackEventListener();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "GilTrackEventListener failed — passive snapshots disabled");
    }

    try
    {
      _exchangeTracker = new ExchangeTracker();
      _fareTracker = new FareTracker();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "ExchangeTracker failed — exchange-addon gil tracking disabled");
    }

    try
    {
      _specialExchangeTracker = new SpecialExchangeTracker();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "SpecialExchangeTracker failed — custom delivery / wondrous tails gil tracking disabled");
    }

    // The Challenge Log's completion line: the entry it names offers its reward to the seam.
    try
    {
      _challengeLogWatch = new ChallengeLogWatch();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "ChallengeLogWatch failed - Challenge Log gil books as unnamed");
    }

    // Wallet witness captures raw wallet deltas with surrounding state for GilTracker reconciliation.
    try
    {
      _gilWitness = new GilWitness();
    }
    catch (Exception ex)
    {
      Svc.Log.Error(ex, "GilWitness failed - the gil book is BLIND: no wallet change is witnessed, no capture books, the wallet audit has nothing to compare");
    }

    GilDashboard = new GilWindow();
    WindowSystem.AddWindow(GilDashboard);

    Accountant = new AccountantWindow();
    WindowSystem.AddWindow(Accountant);

    GcTurnIn = new GcTurnInOrchestrator();

    try
    {
      _ventureReturnTracker = new VentureReturnTracker();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "VentureReturnTracker failed - venture capture disabled this session");
    }

    try
    {
      _cofferPullWatcher = new CofferPullWatcher();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "CofferPullWatcher failed - Materiel Container capture disabled this session");
    }

    try
    {
      _dtrToday = new DtrToday();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "DTR entry failed - server info bar headline disabled");
    }

    try
    {
      UniversalisStats.Initialize();
      UniversalisHistory.Initialize();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "Universalis almanac failed to start - local evidence only this session");
    }

    StandingOrchestrator = new StandingOrchestrator();

    DesynthPreview = new DesynthPreviewWindow();
    WindowSystem.AddWindow(DesynthPreview);

    BoardMirror = new BoardMirrorWindow();
    WindowSystem.AddWindow(BoardMirror);

    DesynthOrchestrator = new DesynthOrchestrator();

    CofferOrchestrator = new CofferOrchestrator();

    try
    {
      DesynthYieldTracker = new DesynthYieldTracker();
    }
    catch (Exception ex)
    {
      Svc.Log.Error(ex, "DesynthYieldTracker failed to initialize — yield capture disabled this session");
    }

    DesynthLauncher = new DesynthLauncher();
    WindowSystem.AddWindow(DesynthLauncher);

    ContextMenu.OnMenuOpened += OnContextMenuOpened;

    // Completion-event pump: executors report outcomes from any thread/frame, and handlers
    // run once per framework tick outside ImGui draw. Subscribed after all windows/orchestrators
    // exist; CompletionRecorder subscribes first and Recorder.RecordRunLog last so the conductor's
    // stage updates land in the log before the capsule closes.
    RunFlow.LogError = (ex, message) => Svc.Log.Error(ex, message);
    RunFlow.Completed += _completionRecorder.Hear;
    RunFlow.Completed += Accountant.Conductor.OnRunCompleted;
    RunFlow.Completed += StandingBookFeed.OnRunCompleted;
    RunFlow.Completed += Recorder.RecordRunLog;
    Svc.Framework.Update += OnFrameworkPump;
    PluginInterface.UiBuilder.Draw += DrawUI;
    PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
    PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUI;

    CommandManager.AddHandler("/giltrack", new CommandInfo(OnGilTrackCommand)
    {
      HelpMessage = "Opens the Scrooge gil dashboard"
    });

  }

  /// <summary>
  /// Per-framework-tick pump outside ImGui draw: drains <see cref="RunFlow"/> completions
  /// first so stage counts are current, ticks Recon's stall watchdog, and advances the
  /// Round flow cursor.
  /// </summary>
  private void OnFrameworkPump(IFramework framework)
  {
    RunFlow.Pump();
    // Recon's stall watchdog. The bell has none (its chain is short and the task
    // manager's own per-task timeout catches a wedge); recon runs the escalating
    // market-board retry ladder per item, so a board that stops answering entirely
    // could otherwise sit the round in a run that never ends and never dies.
    try { PinchHost.ReconTick(); }
    catch (Exception ex) { Svc.Log.Error(ex, "[Recon] The stall watchdog threw"); }
    try { Accountant.Conductor.FlowTick(); }
    catch (Exception ex) { Svc.Log.Error(ex, "[Flow] The round's flow tick threw"); }
  }

  public void Dispose()
  {
    // Stop the pump BEFORE tearing anything down: Abort() below reports a
    // completion, and a torn-down world has no consequences left to run.
    PluginInterface.UiBuilder.Draw -= DrawUI;
    PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;
    PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUI;
    Svc.Framework.Update -= OnFrameworkPump;
    RunFlow.Completed -= _completionRecorder.Hear;
    RunFlow.Completed -= Accountant.Conductor.OnRunCompleted;
    RunFlow.Completed -= StandingBookFeed.OnRunCompleted;
    RunFlow.Completed -= Recorder.RecordRunLog;
    RunFlow.Clear();
    OccupancyTransition.Reset(); // drops any held continuation + its framework hook
    FleetCapacity.Reset();       // a stale roster read must not advise a new session's launch
    SpineGrace.Reset();          // same shape: a grace window in flight owns a tick hook
    StandingBookFeed.Clear();
    GcTurnIn?.Abort(); // ends a live churn run + unsubscribes its watchdog
    ContextMenu.OnMenuOpened -= OnContextMenuOpened;
    StandingOrchestrator.Dispose();
    DesynthYieldTracker?.Dispose();
    DesynthOrchestrator.Dispose();
    CofferOrchestrator.Dispose();
    DesynthPreview.Dispose(); // its salvage-list wait subscribes to the framework tick
    WindowSystem.RemoveAllWindows();
    PinchHost.Dispose();
    CommandManager.RemoveHandler("/scrooge");
    UniversalisStats.Dispose();
    UniversalisHistory.Dispose();
    _ventureReturnTracker?.Dispose();
    _cofferPullWatcher?.Dispose();
    _dtrToday?.Dispose();
    // Unload hygiene: drop what the seam holds before the trackers go, so nothing held is
    // booked against a torn-down plugin. A throw here never skips the disposes below.
    try
    {
      GilTracker.Seam.Reset();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "[GilTrack] seam reset on unload failed");
    }
    _specialExchangeTracker?.Dispose();
    _gilWitness?.Dispose();
    _challengeLogWatch?.Dispose();
    _fareTracker?.Dispose();
    _exchangeTracker?.Dispose();
    _gilTrackListener?.Dispose();
    _retainerHistoryHook?.Dispose();
    // The Round's capsule closes with the plugin; a restore after the reload continues it.
    Recorder.Close();
    GilStorage.Dispose();
    CommandManager.RemoveHandler("/giltrack");
    ECommonsMain.Dispose();
  }

  private void OnScroogeCommand(string command, string args)
  {
    // Accept both singular and plural variants across all command sub-routes.
    if (args.Trim().Equals("config", StringComparison.OrdinalIgnoreCase)
        || args.Trim().Equals("configs", StringComparison.OrdinalIgnoreCase)
        || args.Trim().Equals("setting", StringComparison.OrdinalIgnoreCase)
        || args.Trim().Equals("settings", StringComparison.OrdinalIgnoreCase))
      ToggleConfigUI();
    // Open the Accountant Round window (content keyed by AccountantPlan.ScreenFor);
    // "triage" remains an alias into the Round window.
    else if (args.Trim().Equals("triage", StringComparison.OrdinalIgnoreCase)
             || args.Trim().Equals("round", StringComparison.OrdinalIgnoreCase)
             || args.Trim().Equals("rounds", StringComparison.OrdinalIgnoreCase))
      OpenRoundDoor();
    // Open the Gil Dashboard directly on the Pulse tab.
    else if (args.Trim().Equals("ledger", StringComparison.OrdinalIgnoreCase)
             || args.Trim().Equals("ledgers", StringComparison.OrdinalIgnoreCase)
             || args.Trim().Equals("books", StringComparison.OrdinalIgnoreCase)
             || args.Trim().Equals("pulse", StringComparison.OrdinalIgnoreCase))
      GilDashboard.OpenOnPulse();
    // Toggle the run-log window independently of starting or viewing a Round.
    else if (args.Trim().Equals("log", StringComparison.OrdinalIgnoreCase)
             || args.Trim().Equals("logs", StringComparison.OrdinalIgnoreCase))
      RunLog.Toggle();
    // Copy the diagnostic sitrep block to the clipboard and confirm in chat.
    else if (args.Trim().Equals("sitrep", StringComparison.OrdinalIgnoreCase))
    {
      var dump = Sitrep.Build();
      Dalamud.Bindings.ImGui.ImGui.SetClipboardText(dump);
      Svc.Chat.Print($"[Scrooge] Sitrep copied to clipboard ({dump.Split('\n').Length} lines).");
    }
    else
      ToggleMainUi();
  }

  private void OnGilTrackCommand(string command, string args) => GilDashboard.Toggle();

  /// <summary>
  /// Opens the single Accountant Round window, whose active view is keyed by
  /// <see cref="AccountantPlan.ScreenFor"/> (launch preview, live wizard, or report).
  /// </summary>
  internal static void OpenRoundDoor()
  {
    // Restore persisted Round state before drawing so screen selection sees the active cursor.
    Accountant.EnsureRoundRestored();
    Accountant.IsOpen = true;
  }

  /// <summary>
  /// Adds Scrooge context menu options:
  /// - Retainer sell list: Ban/Unban (available any time)
  /// - Inventory items: Ban / Always Vendor and their removals (available any time)
  /// </summary>
  private void OnContextMenuOpened(IMenuOpenedArgs args)
  {
    // --- Retainer Sell List: Ban/Unban (always available) ---
    // Retainer sell list context menus fire as ContextMenuType.Default, not Inventory.
    // SelectedItemIndex returns -1 on this addon, so we use GameGui.HoveredItem instead.
    if (args.MenuType == ContextMenuType.Default && LiveGame.IsReady("RetainerSellList"))
    {
      var hoveredItem = Svc.GameGui.HoveredItem;
      if (hoveredItem == 0)
        return;

      var (sellListItemId, isHq) = ItemVariant.Decode(hoveredItem);
      var banId = ItemVariant.Encode(sellListItemId, isHq);

      var isBanned = Configuration.BannedItemIds.Contains(banId);
      if (isBanned)
      {
        args.AddMenuItem(new MenuItem
        {
          Name = "Remove Scrooge Ban",
          PrefixChar = 'S',
          PrefixColor = 539,
          OnClicked = _ =>
          {
            Configuration.BannedItemIds.Remove(banId);
            Configuration.Save();
          },
        });
      }
      else
      {
        args.AddMenuItem(new MenuItem
        {
          Name = "Ban from Scrooge",
          PrefixChar = 'S',
          PrefixColor = 17, // red
          OnClicked = _ =>
          {
            Configuration.BannedItemIds.Add(banId);
            Configuration.AlwaysVendorItemIds.Remove(banId); // mutual exclusivity
            Configuration.Save();
          },
        });
      }
      return;
    }

    if (args.MenuType != ContextMenuType.Inventory)
      return;

    if (args.Target is not MenuTargetInventory target || target.TargetItem == null)
      return;

    var item = target.TargetItem.Value;
    var itemId = item.ItemId;
    // NOTE: Do NOT strip HQ offset. itemId includes +1M for HQ items,
    // allowing HQ and NQ to be banned/always-vendored independently.
    if (itemId == 0)
      return;

    // Always offer Ban and Always Vendor context actions on inventory items without window preconditions.

    // Base ID for Lumina lookups (vendor price, etc.)
    var baseItemId = item.IsHq ? ItemVariant.Decode(itemId).ItemId : itemId;

    var isBannedHawk = Configuration.BannedItemIds.Contains(itemId);
    var isAlwaysVendor = Configuration.AlwaysVendorItemIds.Contains(itemId);

    // --- State: Banned ---
    if (isBannedHawk)
    {
      args.AddMenuItem(new MenuItem
      {
        Name = "Remove Scrooge Ban",
        PrefixChar = 'S',
        PrefixColor = 539,
        OnClicked = _ =>
        {
          Configuration.BannedItemIds.Remove(itemId);
          Configuration.Save();
        },
      });
      return;
    }

    // --- State: Always Vendor ---
    if (isAlwaysVendor)
    {
      args.AddMenuItem(new MenuItem
      {
        Name = "Remove Always Vendor",
        PrefixChar = 'S',
        PrefixColor = 539,
        OnClicked = _ =>
        {
          Configuration.AlwaysVendorItemIds.Remove(itemId);
          Configuration.Save();
        },
      });
      return;
    }

    // --- State: Normal (not banned, not always-vendor) ---

    // Always Vendor - only show for vendorable items
    var vendorPrice = ItemCatalog.VendorPrice(baseItemId);
    if (vendorPrice > 0)
    {
      args.AddMenuItem(new MenuItem
      {
        Name = "Always Vendor",
        PrefixChar = 'S',
        PrefixColor = 520, // orange/yellow - verified in-game
        OnClicked = _ =>
        {
          Configuration.AlwaysVendorItemIds.Add(itemId);
          Configuration.BannedItemIds.Remove(itemId); // mutual exclusivity
          Configuration.Save();
        },
      });
    }

    // Ban from Scrooge (red)
    args.AddMenuItem(new MenuItem
    {
      Name = "Ban from Scrooge",
      PrefixChar = 'S',
      PrefixColor = 17, // red
      OnClicked = _ =>
      {
        Configuration.BannedItemIds.Add(itemId);
        Configuration.AlwaysVendorItemIds.Remove(itemId); // mutual exclusivity
        Configuration.Save();
      },
    });
  }

  private void DrawUI()
  {
    WindowSystem.Draw();
  }

  public void ToggleConfigUI() => ConfigWindow.Toggle();

  /// <summary>Main UI = the Gil Dashboard. Config stays behind the cog / /scrooge config.</summary>
  public void ToggleMainUi() => GilDashboard.Toggle();
}