using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Scrooge;

/// <summary>
/// THE ONE CLOCK: every "what time is it" in the plugin asks this - the pricing, routing
/// and Round paths, the windows, storage, and the gil capture seam's millisecond count -
/// so there is one clock in the plugin, not one per subsystem (held by
/// <c>Scrooge.Tests/OrderRuleTests</c>, which fails on a direct read anywhere else). Two readings: <see cref="UtcNow"/>, the
/// wall time (unix seconds and UTC <see cref="DateTime"/> are views of it, see
/// <see cref="ClockReads"/>), and <see cref="NowMs"/>, a steady millisecond count for
/// leashes, grace windows and reach timing, which never jumps when the wall clock is set.
///
/// <para>Why one door: a Round that records its inputs can be replayed out of game with
/// the current code, and a replay only gives the same answers if nothing on the decision
/// path reads the system clock behind its back. The live plugin owns one
/// <see cref="SystemClock"/> (<c>Plugin.Clock</c>); test-linked code never reaches it and
/// takes a clock or a <c>now</c> as an argument, so a test drives age weighting,
/// staleness and pacing to exact values with a fake.</para>
///
/// <para>Dalamud-free and linked into the tests.</para>
/// </summary>
internal interface IClock
{
  /// <summary>The wall time, in UTC.</summary>
  DateTimeOffset UtcNow { get; }

  /// <summary>A steady millisecond count since an arbitrary origin: compare two readings, never print one.</summary>
  long NowMs { get; }

  /// <summary>
  /// Waits for <paramref name="delay"/> on this clock: completes once <see cref="NowMs"/>
  /// advances that far or when <paramref name="token"/> is cancelled. Live uses
  /// <see cref="Task.Delay(TimeSpan, CancellationToken)"/>; replay advances on its stepping thread.
  /// </summary>
  Task Delay(TimeSpan delay, CancellationToken token);
}

/// <summary>
/// Live clock backed by <see cref="DateTimeOffset.UtcNow"/> and <see cref="Environment.TickCount64"/>.
/// </summary>
internal sealed class SystemClock : IClock
{
  /// <inheritdoc/>
  public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

  /// <inheritdoc/>
  public long NowMs => Environment.TickCount64;

  /// <inheritdoc/>
  public Task Delay(TimeSpan delay, CancellationToken token) => Task.Delay(delay, token);
}

/// <summary>
/// The waits on a clock that moves only when it is moved (a replay's, a test's): each pending
/// wait holds the millisecond reading it is due at, and <see cref="Due"/> completes every wait due
/// by a reading, earliest first and in the order asked among equals, on the caller's thread (the
/// continuations run inline, before <see cref="Due"/> returns). A wait asked for zero or less is
/// already complete. Dalamud-free and linked into the tests.
/// </summary>
internal sealed class ClockWaits
{
  private readonly object _gate = new();
  private readonly List<(long DueMs, long Order, TaskCompletionSource Done)> _pending = [];
  private long _asked;

  /// <summary>A wait of <paramref name="delay"/> from the reading <paramref name="nowMs"/>.</summary>
  internal Task Wait(long nowMs, TimeSpan delay, CancellationToken token)
  {
    token.ThrowIfCancellationRequested();
    if (delay <= TimeSpan.Zero) return Task.CompletedTask;
    // Not RunContinuationsAsynchronously: the continuation runs inside Due, on the thread that moved the clock.
    var done = new TaskCompletionSource();
    lock (_gate) _pending.Add((nowMs + (long)Math.Ceiling(delay.TotalMilliseconds), _asked++, done));
    if (token.CanBeCanceled) token.Register(() => done.TrySetCanceled(token));
    return done.Task;
  }

  /// <summary>Completes every wait due by <paramref name="nowMs"/>, earliest first.</summary>
  internal void Due(long nowMs)
  {
    while (true)
    {
      TaskCompletionSource? next = null;
      lock (_gate)
      {
        var at = -1;
        for (var i = 0; i < _pending.Count; i++)
          if (_pending[i].DueMs <= nowMs && (at < 0 || (_pending[i].DueMs, _pending[i].Order).CompareTo((_pending[at].DueMs, _pending[at].Order)) < 0))
            at = i;
        if (at < 0) return;
        next = _pending[at].Done;
        _pending.RemoveAt(at);
      }
      next.TrySetResult();
    }
  }

  /// <summary>How many waits are still pending.</summary>
  internal int Pending
  {
    get { lock (_gate) return _pending.Count; }
  }
}

/// <summary>
/// The wall time's two other spellings, derived from <see cref="IClock.UtcNow"/> so no
/// implementation can make them disagree with it.
/// </summary>
internal static class ClockReads
{
  /// <summary>The wall time as unix epoch seconds - the storage grammar.</summary>
  internal static long UnixSeconds(this IClock clock) => clock.UtcNow.ToUnixTimeSeconds();

  /// <summary>The wall time as a UTC <see cref="DateTime"/> (<see cref="DateTimeKind.Utc"/>), the run lifecycle's grammar.</summary>
  internal static DateTime UtcDateTime(this IClock clock) => clock.UtcNow.UtcDateTime;
}
