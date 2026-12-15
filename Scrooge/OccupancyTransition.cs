using ECommons.DalamudServices;
using System;

namespace Scrooge;

/// <summary>
/// Clears known retainer-bell session occupancy before running stages that require an
/// unoccupied player (such as Coffer opening, Melt, or GC Teleport).
///
/// <para><b>Known vs unknown occupancy.</b> Only <c>OccupiedSummoningBell</c> sessions
/// displaying recognized bell addons (<see cref="Rounds.RoundLocation.SessionWindows"/>) are
/// auto-closed; any other occupancy (NPC dialogs, cutscenes, duties) refuses cleanly.</para>
///
/// <para>Runs only inside explicit stage or button execution, never from draw or idle
/// paths.</para>
/// </summary>
internal static class OccupancyTransition
{
  /// <summary>How long to keep closing before admitting we cannot clear it.</summary>
  private const int ClearTimeoutMs = 4000;

  /// <summary>Minimum gap between close attempts - the game needs a beat per window.</summary>
  private const int CloseIntervalMs = 250;

  private static Action? _proceed;
  private static Action<string>? _onRefused;
  private static long _deadline;
  private static long _nextAttempt;

  /// <summary>A clear is in flight - the tick is closing windows and waiting.</summary>
  internal static bool IsClearing { get; private set; }

  /// <summary>
  /// Is the player occupied by something this file can CLOSE? True only for a
  /// retainer bell session with one of its windows actually on screen - the
  /// "unknown occupier" case (an NPC, a cutscene) reads false and its caller
  /// refuses. <paramref name="what"/> names the window, for the narration. The read
  /// is <see cref="Rounds.RoundLocation.KnownOccupier"/>, over the live Viewer; it asks
  /// <see cref="Rounds.RoundLocation.SessionWindows"/>, the order the clear closes them in.
  /// </summary>
  internal static bool KnownOccupier(out string what) => Rounds.RoundLocation.KnownOccupier(Plugin.Game, out what);

  /// <summary>
  /// Whether a stage that declares "un-occupied" can be reached from where the
  /// player stands: either he is already free, or the thing holding him is a window
  /// we know how to close (<see cref="Rounds.RoundLocation.ReachableUnoccupied"/>,
  /// over the live Viewer). THE DECK'S LOCATION QUESTION READS THIS.
  /// </summary>
  internal static bool ReachableUnoccupied() => Rounds.RoundLocation.ReachableUnoccupied(Plugin.Game);

  /// <summary>
  /// Clears a KNOWN occupier and then runs <paramref name="proceed"/> - or runs it
  /// straight away when nothing is in the way. An UNKNOWN occupier (or a window
  /// that will not close inside the timeout) calls <paramref name="onRefused"/>
  /// with the gap named in the spine's own "expected X, but Y" shape, and
  /// <paramref name="proceed"/> is never invoked: a refusal that then proceeded
  /// anyway would be worse than the refusal it replaced.
  ///
  /// <para>Asynchronous by necessity - the occupancy flag clears a few frames after
  /// the addon does - so the continuation runs on a later framework tick, off any
  /// ImGui frame. A second call while one is in flight refuses rather than stacking
  /// two continuations onto one close.</para>
  /// </summary>
  internal static void ClearThenRun(string action, Action proceed, Action<string> onRefused)
  {
    if (!DesynthOrchestrator.PlayerOccupied(out var why))
    {
      proceed();
      return;
    }

    if (!KnownOccupier(out var what))
    {
      // Rung 4, still - and correctly. We close what we recognize; an NPC has the
      // player and nothing we can click will change that.
      onRefused($"Can't {action} - expected to be un-occupied, but {why}.");
      return;
    }

    if (IsClearing)
    {
      onRefused($"Can't {action} - already closing a window for another stage. Try again in a moment.");
      return;
    }

    Svc.Chat.Print($"[Scrooge] Closing {what} so the {action} can run.");

    _proceed = proceed;
    _onRefused = onRefused;
    _deadline = Plugin.Clock.NowMs + ClearTimeoutMs;
    _nextAttempt = 0;
    IsClearing = true;
    Svc.Framework.Update -= ClearTick; // defensive: never double-subscribe
    Svc.Framework.Update += ClearTick;
  }

  /// <summary>
  /// One tick of the clear: free -> hand off; past the deadline -> refuse; otherwise
  /// close the innermost session window and wait a beat. Closing one per tick rather
  /// than all at once is deliberate - the game reopens the parent window as each
  /// child closes, and a burst of Close calls races that.
  /// </summary>
  private static void ClearTick(Dalamud.Plugin.Services.IFramework framework)
  {
    if (!DesynthOrchestrator.PlayerOccupied(out _))
    {
      var proceed = Finish();
      proceed?.Invoke();
      return;
    }

    if (Plugin.Clock.NowMs > _deadline)
    {
      var refused = _onRefused;
      Finish();
      refused?.Invoke(
        "Can't clear the retainer window - it didn't close. Close it yourself and press the stage again.");
      return;
    }

    if (Plugin.Clock.NowMs < _nextAttempt) return;
    _nextAttempt = Plugin.Clock.NowMs + CloseIntervalMs;

    LiveActor.CloseFirstOpenWindow(Rounds.RoundLocation.SessionWindows);
  }

  /// <summary>Tears the clear down and hands back the continuation, exactly once.</summary>
  private static Action? Finish()
  {
    Svc.Framework.Update -= ClearTick;
    IsClearing = false;
    var proceed = _proceed;
    _proceed = null;
    _onRefused = null;
    return proceed;
  }

  /// <summary>Plugin dispose - a torn-down world has no continuation to run.</summary>
  internal static void Reset() => Finish();
}
