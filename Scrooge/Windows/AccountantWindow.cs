using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Scrooge.Board;
using Scrooge.Rounds;

namespace Scrooge.Windows;

/// <summary>
/// Window shell for <c>Scrooge - Rounds</c>: owns ImGui window lifecycle, per-frame
/// <see cref="DeckState"/> derivation, <see cref="IRoundBoard"/> implementation, and the
/// <see cref="ChoicePoint"/> action pipeline across the Idle checklist, single-screen Review
/// workspace, live stage Wizard, and post-Round Summary.
/// </summary>
/// <remarks>
/// Partial files organized by surface:
/// <list type="bullet">
///   <item><c>.Choices</c> - single choice point and action applier;</item>
///   <item><c>.Deck</c> - per-frame <see cref="DeckState"/> composition and pile filters;</item>
///   <item><c>.Idle</c> - Hawk Wares front-door bag checklist and dashboard strip;</item>
///   <item><c>.Replay</c> - Debug-only replay choice applier and Bench peek harness;</item>
///   <item><c>.Review</c> - single-screen Review table, score cells, and inline market detail;</item>
///   <item><c>.StandingState</c> - standing-listing staging, contest booking, and executor dispatch;</item>
///   <item><c>.Wizard</c> - top stepper, live run panes, bottom verbs, and Round Summary card.</item>
/// </list>
/// Round sequencing and persistence live in <see cref="RoundConductor"/> and
/// <see cref="HingeCommit"/>; cached board reads live in <see cref="BoardCache"/>.
/// </remarks>
internal sealed partial class AccountantWindow : Window, IRoundBoard
{
  /// <summary>Cached board scans, routing verdicts, and lane scores shared across surfaces.</summary>
  private readonly BoardCache _cache;
  private readonly Recording.StandingSignals _signals = new();

  /// <summary>Round state machine coordinator queried for draw-time status and user presses via <see cref="IRoundBoard"/>.</summary>
  private readonly RoundConductor _conductor;

  /// <summary>The round itself, for the surfaces outside this window that summarize it.</summary>
  internal RoundConductor Conductor => _conductor;

  public AccountantWindow()
    // Window title displays "Scrooge - Rounds" while preserving the ###AccountantWindow ImGui ID for saved geometry.
    : base("Scrooge - Rounds###AccountantWindow", ImGuiWindowFlags.None)
  {
    SizeConstraints = new WindowSizeConstraints
    {
      MinimumSize = new Vector2(680, 380),
      MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
    };
    Size = new Vector2(960, 640);
    SizeCondition = ImGuiCond.FirstUseEver;
    IsOpen = false;

    _cache = new BoardCache(_signals.RecordRoutedSignal);
    // Prune closed synthetic flag items whenever open held flags refresh.
    _cache.HeldFlagsRefreshed += PruneFlagItems;
    _conductor = new RoundConductor(this, _cache);
    // Route every player choice through _choices so ChoiceRecorder observes it without blocking execution.
#if DEBUG
    // In replay mode, reaching the end of recorded choices stops the replay cleanly.
    _choices = new ChoicePoint(Plugin.Replay is null ? ApplyChoice : ReplayApply, (ex, message) => Svc.Log.Error(ex, message));
#else
    _choices = new ChoicePoint(ApplyChoice, (ex, message) => Svc.Log.Error(ex, message));
#endif
    _choices.Made += new Recording.ChoiceRecorder(Plugin.Recorder).Hear;
  }

  public override void OnOpen()
  {
    EnsureRoundRestored();
    RefreshAll();
    if (AccountantPlan.ScreenFor(_conductor.Plan.Active, _conductor.RoundEnded) == RoundScreen.Preview)
      LiveActor.EnsureInventoryOpen();
  }

  public override void OnClose()
  {
    if (!_conductor.Plan.Active && _conductor.RoundEnded)
      _choices.Make(new PlayerChoice.DismissReport());
  }

  /// <summary>The whole re-read, on this window's terms - see <see cref="BoardCache.RefreshAll"/>.</summary>
  private void RefreshAll() => _cache.RefreshAll();

  /// <summary>The bag scan alone. The Hawk window and the salvage preview both ask for it by name.</summary>
  internal void Refresh() => _cache.Refresh();

  /// <summary>The held flags alone - re-read after this window mutates one.</summary>
  private void RefreshHeldFlags() => _cache.RefreshHeldFlags();

  /// <summary>The relist preview for one standing lane - see <see cref="BoardCache.RelistPreview"/>.</summary>
  internal long? RelistPreview(uint itemId, bool isHq, string retainer)
    => _cache.RelistPreview(itemId, isHq, retainer);

  /// <summary>Rehydrates the persisted Round once per session (also invoked via reflection by Bench; keep signature stable).</summary>
  internal void EnsureRoundRestored() => _conductor.EnsureRoundRestored();

  /// <summary>A human-pressed round is underway and flowing - the executors' grace-window operand.</summary>
  internal bool RoundActive => _conductor.RoundActive;

  /// <summary>A Round exists but is HOLDING - halted, paused, or restored fail-closed.</summary>
  internal bool RoundHeld => _conductor.RoundHeld;

  /// <summary>There is a Round to be in - flowing or held. The screen keying's one operand.</summary>
  internal bool RoundLive => _conductor.RoundLive;

  /// <summary>The round's lineage key, as recon's banked rows carry it.</summary>
  internal long RoundRunId => _conductor.RoundRunId;

  /// <summary>
  /// Clears transient Review selection, standing action staging, and walk answers when a Round
  /// ends or cancels so stale state never carries into the next Round.
  /// </summary>
  public void RoundTornDown()
  {
    _selectedKey = null;
    _reviewBoard = null;
    _lastVisibleKeys = [];
    _lastVisibleEyeKeys = [];
    _stagedKeepListed.Clear();
    _actions.Clear();
    _reAsked.Clear();
  }

  // ==========================================================================
  // Draw
  // ==========================================================================

  public override void Draw()
  {
    // Universalis answers land async - re-run the bag piles when data arrives so
    // "no evidence" verdicts settle, but never while the player is mid-decision.
    var uniLanded = _cache.UniversalisLanded();
    var playerTouched = _cache.Items.Any(i => i.OverrideRecorded || i.PlayerOverrode)
      || _actions.Count > 0 || _stagedKeepListed.Count > 0;
    if (uniLanded && !playerTouched && !Plugin.GcTurnIn.IsRunning)
      Refresh();

    // Rehydrate a persisted in-progress round once, here: every orchestrator is
    // constructed by first draw, so the staleness chat notice is safe.
    EnsureRoundRestored();

    var standingRows = BuildStandingRows();

    // Include non-gear listable rows, front-door rows, and bag coffers when checking whether the board is empty.
    var bellHasRows = _cache.BellGateRows.Count > 0 || _cache.FrontDoorRows.Count > 0 || _cache.CofferCount > 0;
    var nothingHere = _cache.Items.Count == 0 && standingRows.Count == 0 && _cache.Listed.Count == 0 && !bellHasRows;

    // Derive DeckState once per frame outside screen branches so the Run Log rail stays synchronized.
    // Always compute a deck while a Round is active so an emptied board still shows completion or cancel controls.
    DeckState? deck = null;
    if (!nothingHere || _conductor.Plan.Active)
    {
      var computed = ComputeDeck(standingRows);
      _conductor.PublishDeck(computed);
      deck = computed;
    }

    DrawRoundScreen(standingRows, deck, nothingHere);
  }
}
