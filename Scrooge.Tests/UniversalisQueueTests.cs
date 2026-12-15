using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Unit tests for <see cref="UniversalisQueue{TScope, TResult}"/> covering debounced batching,
/// backoff and re-queueing, TTL expiry, trust gating, scope isolation, worker liveness, and disposal.
/// </summary>
public sealed class UniversalisQueueTests
{
  private readonly record struct TestResult(uint ItemId, int Value, long? LastUploadAt);

  private static void Advance(FakeClock clock, TimeSpan by)
    => RunWithoutSyncContext(() => clock.Advance(by));

  private static void RunWithoutSyncContext(Action action)
  {
    var prev = SynchronizationContext.Current;
    SynchronizationContext.SetSynchronizationContext(null);
    try { action(); }
    finally { SynchronizationContext.SetSynchronizationContext(prev); }
  }

  private sealed class InspectingClock(FakeClock inner, Action onDelay) : IClock
  {
    public DateTimeOffset UtcNow => inner.UtcNow;
    public long NowMs => inner.NowMs;

    public Task Delay(TimeSpan delay, CancellationToken token)
    {
      onDelay();
      return inner.Delay(delay, token);
    }
  }

  private static UniversalisQueue<string, TestResult> CreateStringQueue(
    IClock clock,
    Func<string, long, Dictionary<uint, (TestResult Result, long FetchedAt)>>? loadScope = null,
    Func<string, IReadOnlyList<uint>, CancellationToken, Task<List<TestResult>>>? fetchAsync = null,
    Action<string, IReadOnlyDictionary<uint, TestResult>, long>? persistScope = null,
    Func<Action, Task>? runOnMainThread = null,
    List<string>? warnings = null,
    List<(string Scope, int Count)>? landed = null)
    => new(
      clock,
      loadScope ?? ((_, _) => []),
      fetchAsync ?? ((_, ids, _) =>
      {
        var list = new List<TestResult>(ids.Count);
        foreach (var id in ids)
          list.Add(new TestResult(id, (int)id * 10, clock.UnixSeconds()));
        return Task.FromResult(list);
      }),
      persistScope,
      runOnMainThread ?? (action => { action(); return Task.CompletedTask; }),
      r => r.ItemId,
      r => r.LastUploadAt,
      id => new TestResult(id, 0, null),
      logTag: "TestQueue",
      logWarning: msg => warnings?.Add(msg),
      onLanded: (scope, count) => landed?.Add((scope, count)));

  [Fact]
  public void UninitializedOrDisposed_TryGetAndPrefetchDoNothing()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var loads = 0;
    using var queue = CreateStringQueue(clock, loadScope: (_, _) => { loads++; return []; });

    Assert.False(queue.IsInitialized);
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Assert.Equal(0, queue.Prefetch("Aether", [10, 20], ttlHours: 24));
    Assert.Equal(0, loads);
    Assert.Equal(0, queue.PendingCount);
    Assert.False(queue.IsPending(10));

    queue.Initialize();
    Assert.True(queue.IsInitialized);
    queue.Dispose();
    Assert.False(queue.IsInitialized);

    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Assert.Equal(0, queue.Prefetch("Aether", [10, 20], ttlHours: 24));
    Assert.Equal(0, loads);
    Assert.Equal(0, queue.PendingCount);
  }

  [Fact]
  public void TryGet_MissQueuesItem_StartsDebounceSynchronouslyOutsideLock_AndLandsOnClockAdvance()
  {
    var fakeClock = FakeClock.AtUnix(1_800_000_000);
    UniversalisQueue<string, TestResult>? queueRef = null;
    var observedPendingInsideDelay = -1;
    var clock = new InspectingClock(fakeClock, () =>
    {
      if (observedPendingInsideDelay < 0 && queueRef is not null)
        observedPendingInsideDelay = queueRef.PendingCount;
    });

    var fetches = 0;
    var persisted = new Dictionary<uint, TestResult>();
    var landed = new List<(string Scope, int Count)>();
    using var queue = CreateStringQueue(
      clock,
      fetchAsync: (_, ids, _) =>
      {
        fetches++;
        var list = new List<TestResult>();
        foreach (var id in ids)
          list.Add(new TestResult(id, 42, clock.UnixSeconds()));
        return Task.FromResult(list);
      },
      persistScope: (_, rows, _) =>
      {
        foreach (var (id, r) in rows)
          persisted[id] = r;
      },
      landed: landed);
    queueRef = queue;
    queue.Initialize();

    var hitBefore = queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _);

    Assert.False(hitBefore);
    Assert.Equal(1, observedPendingInsideDelay);
    Assert.Equal(1, queue.PendingCount);
    Assert.True(queue.IsPending(10));
    Assert.Equal(0, fetches);

    Advance(fakeClock, TimeSpan.FromMilliseconds(1499));
    Assert.Equal(0, fetches);
    Assert.Equal(0, queue.Version);

    Advance(fakeClock, TimeSpan.FromMilliseconds(1));
    Assert.Equal(1, fetches);
    Assert.Equal(1, queue.Version);
    Assert.Equal(0, queue.PendingCount);
    Assert.False(queue.IsPending(10));
    Assert.Single(persisted);
    Assert.Equal(("Aether", 1), Assert.Single(landed));

    Assert.True(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out var result));
    Assert.Equal(42, result.Value);
    Assert.Equal(0, queue.PendingCount);
  }

  [Fact]
  public void PrefetchAndTryGet_BatchUpToMaxBatchPerRound_AndCoalesceDuringDebounce()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var batches = new List<int>();
    using var queue = CreateStringQueue(
      clock,
      fetchAsync: (_, ids, _) =>
      {
        batches.Add(ids.Count);
        var list = new List<TestResult>(ids.Count);
        foreach (var id in ids)
          list.Add(new TestResult(id, (int)id, clock.UnixSeconds()));
        return Task.FromResult(list);
      });
    queue.Initialize();

    var ids = new List<uint>(120);
    for (uint i = 1; i <= 120; i++)
      ids.Add(i);

    var queued = queue.Prefetch("Aether", ids, ttlHours: 24);
    // Duplicate prefetch while already queued returns 0 new items.
    var reQueued = queue.Prefetch("Aether", [1, 2, 120], ttlHours: 24);

    Assert.Equal(120, queued);
    Assert.Equal(0, reQueued);
    Assert.Equal(120, queue.PendingCount);

    Advance(clock, TimeSpan.FromSeconds(1.5));
    Assert.Equal([UniversalisClient.MaxBatch], batches);
    Assert.Equal(1, queue.Version);
    Assert.Equal(20, queue.PendingCount);

    Advance(clock, TimeSpan.FromSeconds(1.5));
    Assert.Equal([UniversalisClient.MaxBatch, 20], batches);
    Assert.Equal(2, queue.Version);
    Assert.Equal(0, queue.PendingCount);
  }

  [Fact]
  public void Land_FillsMissingRequestedIdsWithEmptyResult_AndTrustGateSuppressesChurn()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var fetches = 0;
    var persisted = new Dictionary<uint, TestResult>();
    using var queue = CreateStringQueue(
      clock,
      fetchAsync: (_, ids, _) =>
      {
        fetches++;
        // Return only item 10 even when 10 and 20 were requested.
        var list = new List<TestResult>();
        if (ids.Contains(10u))
          list.Add(new TestResult(10, 99, clock.UnixSeconds()));
        return Task.FromResult(list);
      },
      persistScope: (_, rows, _) =>
      {
        foreach (var (id, r) in rows)
          persisted[id] = r;
      });
    queue.Initialize();

    Assert.Equal(2, queue.Prefetch("Aether", [10, 20], ttlHours: 24));
    Advance(clock, TimeSpan.FromSeconds(1.5));

    Assert.Equal(1, fetches);
    Assert.Equal(1, queue.Version);
    Assert.True(persisted.ContainsKey(20));
    Assert.Null(persisted[20].LastUploadAt);

    // Null LastUploadAt fails trust gate WITHOUT re-queueing.
    Assert.False(queue.TryGet("Aether", 20, ttlHours: 24, trustDays: 7, out _));
    Assert.Equal(0, queue.PendingCount);

    // Advance 8 days (within 240h TTL, beyond 7d trust window) -> stale upload also fails without re-queueing.
    Advance(clock, TimeSpan.FromDays(8));
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 240, trustDays: 7, out _));
    Assert.Equal(0, queue.PendingCount);

    // Advance past 240h TTL -> re-queues cleanly.
    Advance(clock, TimeSpan.FromDays(3));
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 240, trustDays: 7, out _));
    Assert.Equal(1, queue.PendingCount);
  }

  [Fact]
  public void FetchFailure_SetsBackoff_RequeuesIds_ClearsInFlight_AndRetriesAfterBackoff()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var attempt = 0;
    var warnings = new List<string>();
    var fetchedBatches = new List<IReadOnlyList<uint>>();
    using var queue = CreateStringQueue(
      clock,
      fetchAsync: (_, ids, _) =>
      {
        attempt++;
        fetchedBatches.Add([.. ids]);
        if (attempt == 1)
          throw new HttpRequestException("503 Service Unavailable");

        var list = new List<TestResult>(ids.Count);
        foreach (var id in ids)
          list.Add(new TestResult(id, (int)id * 2, clock.UnixSeconds()));
        return Task.FromResult(list);
      },
      warnings: warnings);
    queue.Initialize();

    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));

    Assert.Equal(1, attempt);
    Assert.Equal(0, queue.Version);
    Assert.Equal(1, queue.PendingCount);
    Assert.True(queue.IsPending(10));
    Assert.Equal(UniversalisQueue<string, TestResult>.BackoffSeconds, queue.BackoffRemainingSeconds);
    Assert.Single(warnings);

    // A second miss queues into the waiting batch without firing during backoff.
    Assert.False(queue.TryGet("Aether", 20, ttlHours: 24, trustDays: 7, out _));
    Assert.Equal(2, queue.PendingCount);

    Advance(clock, TimeSpan.FromSeconds(1.5));
    Assert.Equal(1, attempt);

    Advance(clock, TimeSpan.FromSeconds(299));
    Assert.Equal(1, attempt);
    Assert.Equal(0, queue.BackoffRemainingSeconds);

    Advance(clock, TimeSpan.FromSeconds(1.5));
    Assert.Equal(2, attempt);
    Assert.Equal(1, queue.Version);
    Assert.Equal(0, queue.PendingCount);
    Assert.Equal(2, fetchedBatches[1].Count);
    Assert.Contains(10u, fetchedBatches[1]);
    Assert.Contains(20u, fetchedBatches[1]);
    Assert.True(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out var r10));
    Assert.True(queue.TryGet("Aether", 20, ttlHours: 24, trustDays: 7, out var r20));
    Assert.Equal(20, r10.Value);
    Assert.Equal(40, r20.Value);
  }

  [Fact]
  public void FetchCancellation_ClearsInFlightWithoutBackoffOrRequeue()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var warnings = new List<string>();
    using var queue = CreateStringQueue(
      clock,
      fetchAsync: (_, _, _) => throw new OperationCanceledException(),
      warnings: warnings);
    queue.Initialize();

    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));

    Assert.Equal(0, queue.PendingCount);
    Assert.False(queue.IsPending(10));
    Assert.Equal(0, queue.BackoffRemainingSeconds);
    Assert.Empty(warnings);
  }

  [Fact]
  public void ValueTypeWorldScope_HandlesZeroAndSwitchesScopes_CallingLoadScopeOutsideLock()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    UniversalisQueue<uint, TestResult>? queueRef = null;
    var loadCalls = new List<uint>();
    var observedPendingInsideLoad = -1;

    using var queue = new UniversalisQueue<uint, TestResult>(
      clock,
      (world, freshAfter) =>
      {
        loadCalls.Add(world);
        observedPendingInsideLoad = queueRef!.PendingCount;
        if (world == 0u)
          return new Dictionary<uint, (TestResult, long)> { [5] = (new TestResult(5, 500, clock.UnixSeconds()), clock.UnixSeconds()) };
        if (world == 40u)
          throw new InvalidOperationException("transient DB load error");
        return new Dictionary<uint, (TestResult, long)> { [7] = (new TestResult(7, 700, clock.UnixSeconds()), clock.UnixSeconds()) };
      },
      (_, ids, _) => Task.FromResult(ids.Select(id => new TestResult(id, (int)id, clock.UnixSeconds())).ToList()),
      persistScope: null,
      action => { action(); return Task.CompletedTask; },
      r => r.ItemId,
      r => r.LastUploadAt,
      id => new TestResult(id, 0, null));
    queueRef = queue;
    queue.Initialize();

    // World 0 must still be treated as a real scope load (bool _hasScope, not default(uint) == 0).
    Assert.True(queue.TryGet(0u, 5, ttlHours: 24, trustDays: 7, out var r5));
    Assert.Equal(500, r5.Value);
    Assert.Equal(0, observedPendingInsideLoad);
    Assert.Equal([0u], loadCalls);

    // Calling again for 0u hits cached scope without reloading.
    Assert.False(queue.TryGet(0u, 99, ttlHours: 24, trustDays: 7, out _));
    Assert.Equal([0u], loadCalls);
    Assert.Equal(1, queue.PendingCount);

    // Switching to 40u (even when loadScope throws) swaps scope and clears old cache and queue.
    Assert.False(queue.TryGet(40u, 5, ttlHours: 24, trustDays: 7, out _));
    Assert.Equal([0u, 40u], loadCalls);
    Assert.Equal(1, queue.PendingCount);
    Assert.False(queue.IsPending(99));
    Assert.True(queue.IsPending(5));

    // Switching to 73u loads 73u's banked items and clears 40u's queue.
    Assert.True(queue.TryGet(73u, 7, ttlHours: 24, trustDays: 7, out var r7));
    Assert.Equal(700, r7.Value);
    Assert.Equal(0, queue.PendingCount);
  }

  [Fact]
  public void MidFlightDispose_BeforeMainThreadLand_DropsResultsAndClearsInFlight()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var pendingMainThread = new List<Action>();
    var persisted = 0;

    using var queue = CreateStringQueue(
      clock,
      persistScope: (_, _, _) => persisted++,
      runOnMainThread: action =>
      {
        pendingMainThread.Add(action);
        return Task.CompletedTask;
      });
    queue.Initialize();

    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));

    var landAction = Assert.Single(pendingMainThread);
    Assert.Equal(0, queue.Version);

    queue.Dispose();
    landAction();

    Assert.Equal(0, queue.Version);
    Assert.Equal(0, persisted);
    Assert.Equal(0, queue.PendingCount);
  }

  [Fact]
  public void MidFlightScopeChange_AndAsyncDispose_DropStaleLandAndClearInFlightInFinally()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var mainThreadGate = new TaskCompletionSource();
    Action? capturedLand = null;
    var persisted = 0;

    using var queue = CreateStringQueue(
      clock,
      persistScope: (_, _, _) => persisted++,
      runOnMainThread: async action =>
      {
        capturedLand = action;
        await mainThreadGate.Task;
        action();
      });
    queue.Initialize();

    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));

    Assert.NotNull(capturedLand);
    Assert.Equal(1, queue.PendingCount);
    Assert.True(queue.IsPending(10));

    // Scope swaps while Land is waiting for the main thread.
    Assert.False(queue.TryGet("Primal", 20, ttlHours: 24, trustDays: 7, out _));
    RunWithoutSyncContext(() => mainThreadGate.SetResult());

    Assert.Equal(0, queue.Version);
    Assert.Equal(0, persisted);
    Assert.False(queue.IsPending(10));
    Assert.True(queue.IsPending(20));

    // Verify stale Aether item 10 was NOT written into Primal's cache.
    Assert.False(queue.TryGet("Primal", 10, ttlHours: 24, trustDays: 7, out _));
  }

  [Fact]
  public void PersistException_IsSwallowedWithWarning_AndMemoryCacheAndVersionStand()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var warnings = new List<string>();
    using var queue = CreateStringQueue(
      clock,
      persistScope: (_, _, _) => throw new InvalidOperationException("SQLite locked"),
      warnings: warnings);
    queue.Initialize();

    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));

    Assert.Single(warnings);
    Assert.Contains("SQLite locked", warnings[0]);
    Assert.Equal(1, queue.Version);
    Assert.True(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out var result));
    Assert.Equal(100, result.Value);
  }

  [Fact]
  public void RunOnMainThreadException_LogsWarning_AndRemovesInFlightInFinally()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var warnings = new List<string>();
    using var queue = CreateStringQueue(
      clock,
      runOnMainThread: _ => Task.FromException(new InvalidOperationException("framework shutdown")),
      warnings: warnings);
    queue.Initialize();

    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));

    Assert.Single(warnings);
    Assert.Contains("framework shutdown", warnings[0]);
    Assert.Equal(0, queue.Version);
    Assert.Equal(0, queue.PendingCount);
    Assert.False(queue.IsPending(10));
  }

  [Fact]
  public void StrandedQueueRespawn_WhenReRequestingAlreadyQueuedIdAfterWorkerExit()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var fetches = 0;
    using var queue = CreateStringQueue(
      clock,
      fetchAsync: (_, ids, _) =>
      {
        fetches++;
        return Task.FromResult(ids.Select(id => new TestResult(id, 77, clock.UnixSeconds())).ToList());
      });
    queue.Initialize();

    // Queue item 10, then Dispose before debounce expires so 10 stays in _queue while worker exits.
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Assert.Equal(1, queue.PendingCount);
    queue.Dispose();
    Assert.Equal(1, queue.PendingCount);
    Assert.Equal(0, fetches);

    // Re-initialize and re-request the ALREADY-QUEUED item 10 -> worker must respawn!
    queue.Initialize();
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));

    Assert.Equal(1, fetches);
    Assert.Equal(1, queue.Version);
    Assert.Equal(0, queue.PendingCount);
    Assert.True(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out var res));
    Assert.Equal(77, res.Value);
  }

  [Fact]
  public void TryGet_AfterMidFlightScopeSwitch_FetchesSameItemForNewScope()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var aetherGate = new TaskCompletionSource<List<TestResult>>();
    var primalFetches = 0;

    using var queue = CreateStringQueue(
      clock,
      fetchAsync: (scope, ids, _) =>
      {
        if (scope == "Aether")
          return aetherGate.Task;
        primalFetches++;
        return Task.FromResult(ids.Select(id => new TestResult(id, 222, clock.UnixSeconds())).ToList());
      });
    queue.Initialize();

    // Start item 10 in flight on Aether.
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));
    Assert.True(queue.IsPending(10));
    Assert.Equal(1, queue.PendingCount);

    // Switch scope to Primal while Aether's item 10 is still in flight; asking for item 10
    // on Primal must still queue item 10 rather than being dropped by Aether's flight.
    Assert.False(queue.TryGet("Primal", 10, ttlHours: 24, trustDays: 7, out _));
    Assert.True(queue.IsPending(10));
    Assert.Equal(1, queue.PendingCount);

    // Late Aether reply completes and drops stale without bumping Version, leaving Primal's item 10 queued.
    RunWithoutSyncContext(() => aetherGate.SetResult([new TestResult(10, 999, clock.UnixSeconds())]));
    Assert.Equal(0, queue.Version);
    Assert.True(queue.IsPending(10));
    Assert.Equal(1, queue.PendingCount);

    // Advancing the debounce lets the single worker fetch Primal's queued item 10.
    Advance(clock, TimeSpan.FromSeconds(1.5));
    Assert.Equal(1, primalFetches);
    Assert.Equal(1, queue.Version);
    Assert.True(queue.TryGet("Primal", 10, ttlHours: 24, trustDays: 7, out var primalResult));
    Assert.Equal(222, primalResult.Value);
    Assert.Equal(0, queue.PendingCount);
  }

  [Fact]
  public void Constructor_ThrowsOnNullRequiredDependency()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    Assert.Throws<ArgumentNullException>(() => new UniversalisQueue<string, TestResult>(
      null!, (_, _) => [], (_, _, _) => Task.FromResult(new List<TestResult>()), null,
      a => { a(); return Task.CompletedTask; }, r => r.ItemId, r => r.LastUploadAt, id => new TestResult(id, 0, null)));
    Assert.Throws<ArgumentNullException>(() => new UniversalisQueue<string, TestResult>(
      clock, null!, (_, _, _) => Task.FromResult(new List<TestResult>()), null,
      a => { a(); return Task.CompletedTask; }, r => r.ItemId, r => r.LastUploadAt, id => new TestResult(id, 0, null)));
  }

  [Fact]
  public void TokenScopedWorkerActive_OldWorkerCleanupDoesNotClearNewWorker()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var worker1Gate = new TaskCompletionSource<List<TestResult>>();
    var worker2Batches = new List<IReadOnlyList<uint>>();
    var calls = 0;

    using var queue = CreateStringQueue(
      clock,
      fetchAsync: (_, ids, _) =>
      {
        calls++;
        if (calls == 1)
          return worker1Gate.Task;
        worker2Batches.Add([.. ids]);
        return Task.FromResult(ids.Select(id => new TestResult(id, (int)id, clock.UnixSeconds())).ToList());
      });
    queue.Initialize();

    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));
    Assert.Equal(1, calls);
    Assert.True(queue.IsPending(10));

    // Dispose and immediately re-initialize, starting Worker 2 while Worker 1's fetch is still pending.
    queue.Dispose();
    queue.Initialize();
    Assert.False(queue.TryGet("Aether", 20, ttlHours: 24, trustDays: 7, out _));

    // Old Worker 1 now finishes/cancels; its finally must NOT clear Worker 2's active flag,
    // and its result must NOT land in the re-initialized queue.
    RunWithoutSyncContext(() => worker1Gate.SetResult([new TestResult(10, 999, clock.UnixSeconds())]));
    Assert.False(queue.IsPending(10));
    Assert.Equal(0, queue.Version);

    // Asking for 30 joins Worker 2 rather than spawning a concurrent duplicate Worker 3.
    Assert.False(queue.TryGet("Aether", 30, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));

    Assert.Equal(2, calls);
    var batch = Assert.Single(worker2Batches);
    Assert.Equal(2, batch.Count);
    Assert.Contains(20u, batch);
    Assert.Contains(30u, batch);
    Assert.Equal(1, queue.Version);
  }

  [Fact]
  public void StrandedQueueRespawn_WhenWorkerExitsUnexpectedlyAndAlreadyQueuedIdIsReRequested()
  {
    var fakeClock = FakeClock.AtUnix(1_800_000_000);
    var failFirstDelay = true;
    var warnings = new List<string>();
    var clock = new FaultyFirstDelayClock(fakeClock, () =>
    {
      if (!failFirstDelay) return false;
      failFirstDelay = false;
      return true;
    });

    var fetches = 0;
    using var queue = CreateStringQueue(
      clock,
      fetchAsync: (_, ids, _) =>
      {
        fetches++;
        return Task.FromResult(ids.Select(id => new TestResult(id, 55, clock.UnixSeconds())).ToList());
      },
      warnings: warnings);
    queue.Initialize();

    // First TryGet queues 10, but Delay throws transiently -> worker exits while 10 stays queued.
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Assert.Single(warnings);
    Assert.Equal(1, queue.PendingCount);
    Assert.Equal(0, fetches);

    // Re-requesting the already-queued ID 10 respawns the worker cleanly.
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(fakeClock, TimeSpan.FromSeconds(1.5));

    Assert.Equal(1, fetches);
    Assert.Equal(1, queue.Version);
    Assert.True(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out var res));
    Assert.Equal(55, res.Value);
  }

  [Fact]
  public void ReRequestingInFlightId_DoesNotDoubleQueue()
  {
    var clock = FakeClock.AtUnix(1_800_000_000);
    var fetchGate = new TaskCompletionSource<List<TestResult>>();
    var fetches = 0;
    using var queue = CreateStringQueue(
      clock,
      fetchAsync: (_, ids, _) =>
      {
        fetches++;
        return fetchGate.Task;
      });
    queue.Initialize();

    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Advance(clock, TimeSpan.FromSeconds(1.5));
    Assert.Equal(1, fetches);
    Assert.Equal(1, queue.PendingCount);

    // Asking again while 10 is in flight must not enqueue a duplicate 10.
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out _));
    Assert.Equal(1, queue.PendingCount);

    RunWithoutSyncContext(() => fetchGate.SetResult([new TestResult(10, 88, clock.UnixSeconds())]));
    Assert.Equal(0, queue.PendingCount);
    Assert.Equal(1, queue.Version);
    Assert.True(queue.TryGet("Aether", 10, ttlHours: 24, trustDays: 7, out var res));
    Assert.Equal(88, res.Value);
  }

  [Fact]
  public void TtlAndTrustBoundaries_AreInclusiveAtExactLimit_AndExpireOneSecondPast()
  {
    var t0 = 1_800_000_000L;
    var clock = FakeClock.AtUnix(t0);
    using var queue = CreateStringQueue(
      clock,
      loadScope: (_, _) => new Dictionary<uint, (TestResult, long)>
      {
        // Fetched at t0, uploaded 100s before t0 -> uploaded = t0 - 100.
        [10] = (new TestResult(10, 123, t0 - 100), t0),
      });
    queue.Initialize();

    // Exact trust boundary (trustDays=1 => 86400s): advance 86300s so now - uploaded == 86400s.
    Advance(clock, TimeSpan.FromSeconds(86_300));
    Assert.True(queue.TryGet("Aether", 10, ttlHours: 48, trustDays: 1, out var hit));
    Assert.Equal(123, hit.Value);

    // One second past trust boundary -> fails without re-queueing (still inside 48h TTL).
    Advance(clock, TimeSpan.FromSeconds(1));
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 48, trustDays: 1, out _));
    Assert.Equal(0, queue.PendingCount);

    // Advance to exact 48h TTL (172800s from t0, currently at 86301s -> advance 86499s).
    Advance(clock, TimeSpan.FromSeconds(86_499));
    // Re-check with large trustDays to verify exact TTL boundary is still cached without re-queueing.
    Assert.True(queue.TryGet("Aether", 10, ttlHours: 48, trustDays: 10, out _));
    Assert.Equal(0, queue.PendingCount);

    // One second past TTL -> misses and queues fetch.
    Advance(clock, TimeSpan.FromSeconds(1));
    Assert.False(queue.TryGet("Aether", 10, ttlHours: 48, trustDays: 10, out _));
    Assert.Equal(1, queue.PendingCount);
  }

  private sealed class FaultyFirstDelayClock(FakeClock inner, Func<bool> shouldThrow) : IClock
  {
    public DateTimeOffset UtcNow => inner.UtcNow;
    public long NowMs => inner.NowMs;

    public Task Delay(TimeSpan delay, CancellationToken token)
    {
      if (shouldThrow())
        throw new InvalidOperationException("transient clock failure");
      return inner.Delay(delay, token);
    }
  }
}
