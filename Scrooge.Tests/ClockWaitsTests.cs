using Scrooge.Recording;
using Scrooge.Replaying;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The one clock's waits (round capsule 8c): on a clock that moves only when moved (a test's, a
/// replay's), a wait completes when the clock passes its due, earliest first, on the thread that
/// moved it - so a background worker's debounce lands at the same Round time every replay.
/// </summary>
public sealed class ClockWaitsTests
{
  [Fact]
  public void AWait_CompletesOnlyOnceTheClockPassesItsDue_EarliestFirst_OnTheThreadThatMovedIt()
  {
    var clock = new FakeClock(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), nowMs: 1_000);
    var order = new List<string>();
    var mover = Environment.CurrentManagedThreadId;
    var threads = new List<int>();
    var late = clock.Delay(TimeSpan.FromMilliseconds(1_500), CancellationToken.None)
      .ContinueWith(_ => { order.Add("1.5 s"); threads.Add(Environment.CurrentManagedThreadId); }, TaskContinuationOptions.ExecuteSynchronously);
    var early = clock.Delay(TimeSpan.FromMilliseconds(500), CancellationToken.None)
      .ContinueWith(_ => { order.Add("0.5 s"); threads.Add(Environment.CurrentManagedThreadId); }, TaskContinuationOptions.ExecuteSynchronously);

    clock.Advance(TimeSpan.FromMilliseconds(499));
    Assert.Empty(order);

    clock.Advance(TimeSpan.FromMilliseconds(1_001));
    Assert.Equal(["0.5 s", "1.5 s"], order);
    Assert.All(threads, t => Assert.Equal(mover, t));
    Assert.True(late.IsCompleted && early.IsCompleted);
  }

  [Fact]
  public void AWaitOfNothing_IsAlreadyDone_AndACancelledOne_EndsCancelled()
  {
    var clock = new FakeClock(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
    using var cancel = new CancellationTokenSource();

    Assert.True(clock.Delay(TimeSpan.Zero, CancellationToken.None).IsCompletedSuccessfully);
    var wait = clock.Delay(TimeSpan.FromSeconds(1), cancel.Token);
    cancel.Cancel();

    Assert.True(wait.IsCanceled);
    clock.Advance(TimeSpan.FromSeconds(2));
    Assert.True(wait.IsCanceled);
  }

  [Fact]
  public void AReplaysClock_DuesAWaitOnTheRoundsTime_AndAStepPastItCompletesIt()
  {
    using var capsule = new TestCapsule();
    var actor = new RecordingActor(new FakeActor(), capsule.Slot);
    capsule.Begin(42);
    capsule.Clock.Advance(TimeSpan.FromMilliseconds(1_000));
    actor.StartPinch();
    capsule.Clock.Advance(TimeSpan.FromMilliseconds(1_000));
    actor.OpenSalvage();
    var replay = ReplaySession.Open(capsule.Folder);

    // Asked on the Round's start: due 1.5 s of Round time later.
    var wait = replay.Clock.Delay(TimeSpan.FromMilliseconds(1_500), CancellationToken.None);
    Assert.True(replay.Step()); // the pinch's start, 1 s in
    Assert.False(wait.IsCompleted);
    Assert.True(replay.Step()); // the salvage, 2 s in
    Assert.True(wait.IsCompletedSuccessfully);
  }
}
