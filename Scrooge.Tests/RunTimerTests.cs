using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE RUN'S ELAPSED TIME, on the one clock (round capsule 2). The Ledger window's final
/// time and the pace it banks for the next run's ETA used to come off a system stopwatch;
/// <see cref="RunTimer"/> reads the clock it is handed, so a fake clock gives exact
/// answers and a replay gives the Round's own.
/// </summary>
public class RunTimerTests
{
  [Fact]
  public void ANewTimer_ReadsZeroAndIsNotRunning()
  {
    var timer = new RunTimer(new FakeClock(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), nowMs: 50_000));

    Assert.False(timer.IsRunning);
    Assert.Equal(0, timer.ElapsedMilliseconds);
  }

  [Fact]
  public void WhileRunning_ItReadsTheSpanFromTheStartToNow()
  {
    var clock = new FakeClock(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), nowMs: 50_000);
    var timer = new RunTimer(clock);

    timer.Restart();
    clock.Advance(TimeSpan.FromMilliseconds(1_250));

    Assert.True(timer.IsRunning);
    Assert.Equal(1_250, timer.ElapsedMilliseconds);
    Assert.Equal(TimeSpan.FromMilliseconds(1_250), timer.Elapsed);
  }

  [Fact]
  public void AStop_FreezesTheSpan_AndASecondStopChangesNothing()
  {
    var clock = new FakeClock(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));
    var timer = new RunTimer(clock);

    timer.Restart();
    clock.Advance(TimeSpan.FromSeconds(90));
    timer.Stop();
    clock.Advance(TimeSpan.FromSeconds(30));
    timer.Stop(); // the complete-then-cancel path stops twice

    Assert.False(timer.IsRunning);
    Assert.Equal(90_000, timer.ElapsedMilliseconds);
  }

  [Fact]
  public void ARestart_ZeroesAStoppedTimer()
  {
    var clock = new FakeClock(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));
    var timer = new RunTimer(clock);
    timer.Restart();
    clock.Advance(TimeSpan.FromSeconds(10));
    timer.Stop();

    timer.Restart();
    clock.Advance(TimeSpan.FromSeconds(2));

    Assert.Equal(2_000, timer.ElapsedMilliseconds);
  }
}
