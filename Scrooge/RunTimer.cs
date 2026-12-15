using System;

namespace Scrooge;

/// <summary>
/// Elapsed-time tracker backed by <see cref="IClock"/> milliseconds so Ledger run
/// durations, <c>PaceBank</c> ETA blending, and capsule replays read the same clock.
///
/// <para>Preserves stopwatch semantics: <see cref="Restart"/> zeroes and starts,
/// <see cref="Stop"/> freezes idempotently, and an unstarted timer reads zero.</para>
///
/// <para>Dalamud-free and linked into Scrooge.Tests.</para>
/// </summary>
internal sealed class RunTimer(IClock clock)
{
  private long _startedMs;
  private long _frozenMs;

  /// <summary>True between <see cref="Restart"/> and <see cref="Stop"/>.</summary>
  internal bool IsRunning { get; private set; }

  /// <summary>Zeroes the timer and starts it at the clock's current millisecond count.</summary>
  internal void Restart()
  {
    _frozenMs = 0;
    _startedMs = clock.NowMs;
    IsRunning = true;
  }

  /// <summary>Freezes the elapsed time at the clock's current reading. A no-op when not running.</summary>
  internal void Stop()
  {
    if (!IsRunning) return;
    _frozenMs = clock.NowMs - _startedMs;
    IsRunning = false;
  }

  /// <summary>Milliseconds from the start to now while running, or to the stop once stopped.</summary>
  internal long ElapsedMilliseconds => IsRunning ? clock.NowMs - _startedMs : _frozenMs;

  /// <summary><see cref="ElapsedMilliseconds"/> as a span.</summary>
  internal TimeSpan Elapsed => TimeSpan.FromMilliseconds(ElapsedMilliseconds);
}
