namespace Scrooge.Tests;

/// <summary>
/// The one clock, held still: a test sets the wall time and the millisecond count and
/// moves them only by hand, so age weighting, staleness and leash timing land on exact
/// values. One instance per test - never a shared static, because xUnit runs test
/// classes in parallel.
/// </summary>
internal sealed class FakeClock : IClock
{
  /// <summary>A clock standing at <paramref name="utcNow"/>, its millisecond count at <paramref name="nowMs"/>.</summary>
  internal FakeClock(DateTimeOffset utcNow, long nowMs = 0)
  {
    UtcNow = utcNow;
    NowMs = nowMs;
  }

  /// <summary>A clock standing at a unix second.</summary>
  internal static FakeClock AtUnix(long unixSeconds) => new(DateTimeOffset.FromUnixTimeSeconds(unixSeconds));

  /// <inheritdoc/>
  public DateTimeOffset UtcNow { get; private set; }

  /// <inheritdoc/>
  public long NowMs { get; private set; }

  /// <summary>Moves both readings forward by <paramref name="by"/>, together, as the live clock would; every wait due by then completes.</summary>
  internal void Advance(TimeSpan by)
  {
    if (by < TimeSpan.Zero)
      throw new ArgumentOutOfRangeException(nameof(by), by, "A clock only moves forward.");
    UtcNow += by;
    NowMs += (long)by.TotalMilliseconds;
    _waits.Due(NowMs);
  }

  private readonly ClockWaits _waits = new();

  /// <inheritdoc/>
  public Task Delay(TimeSpan delay, CancellationToken token) => _waits.Wait(NowMs, delay, token);
}
