using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scrooge;

/// <summary>
/// Debounced, scope-isolated background fetch queue with TTL caching, upload-age trust gating,
/// and failure backoff for Universalis endpoints.
/// </summary>
/// <typeparam name="TScope">Scope key isolating cached entries and queued fetches (e.g. data-center name or world ID).</typeparam>
/// <typeparam name="TResult">Per-item payload returned by the endpoint.</typeparam>
internal sealed class UniversalisQueue<TScope, TResult> : IDisposable where TScope : notnull
{
  /// <summary>Seconds between fetch rounds so misses within one evaluation pass coalesce into a single batch.</summary>
  internal const double DebounceSeconds = 1.5;

  /// <summary>Seconds to pause requests after a non-cancellation fetch error.</summary>
  internal const int BackoffSeconds = 300;

  private readonly record struct CacheEntry(TResult Result, long FetchedAt);

  private readonly object _lock = new();
  private readonly Dictionary<uint, CacheEntry> _cache = [];
  private readonly HashSet<uint> _queue = [];
  private readonly HashSet<(long Epoch, uint ItemId)> _inFlight = [];

  private readonly IClock _clock;
  private readonly Func<TScope, long, Dictionary<uint, (TResult Result, long FetchedAt)>> _loadScope;
  private readonly Func<TScope, IReadOnlyList<uint>, CancellationToken, Task<List<TResult>>> _fetchAsync;
  private readonly Action<TScope, IReadOnlyDictionary<uint, TResult>, long>? _persistScope;
  private readonly Func<Action, Task> _runOnMainThread;
  private readonly Func<TResult, uint> _getItemId;
  private readonly Func<TResult, long?> _getLastUploadAt;
  private readonly Func<uint, TResult> _emptyResult;
  private readonly string _logTag;
  private readonly Action<string>? _logDebug;
  private readonly Action<string>? _logWarning;
  private readonly Action<TScope, int>? _onLanded;

  private bool _hasScope;
  private long _scopeEpoch;
  private TScope _scope = default!;
  private long _backoffUntil;
  private CancellationTokenSource? _cts;
  private bool _workerActive;
  private CancellationToken _activeWorkerToken;

  /// <summary>Creates a queue driven by <paramref name="clock"/> and the supplied scope, fetch, and landing delegates.</summary>
  internal UniversalisQueue(
    IClock clock,
    Func<TScope, long, Dictionary<uint, (TResult Result, long FetchedAt)>> loadScope,
    Func<TScope, IReadOnlyList<uint>, CancellationToken, Task<List<TResult>>> fetchAsync,
    Action<TScope, IReadOnlyDictionary<uint, TResult>, long>? persistScope,
    Func<Action, Task> runOnMainThread,
    Func<TResult, uint> getItemId,
    Func<TResult, long?> getLastUploadAt,
    Func<uint, TResult> emptyResult,
    string logTag = "Universalis",
    Action<string>? logDebug = null,
    Action<string>? logWarning = null,
    Action<TScope, int>? onLanded = null)
  {
    _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    _loadScope = loadScope ?? throw new ArgumentNullException(nameof(loadScope));
    _fetchAsync = fetchAsync ?? throw new ArgumentNullException(nameof(fetchAsync));
    _persistScope = persistScope;
    _runOnMainThread = runOnMainThread ?? throw new ArgumentNullException(nameof(runOnMainThread));
    _getItemId = getItemId ?? throw new ArgumentNullException(nameof(getItemId));
    _getLastUploadAt = getLastUploadAt ?? throw new ArgumentNullException(nameof(getLastUploadAt));
    _emptyResult = emptyResult ?? throw new ArgumentNullException(nameof(emptyResult));
    _logTag = logTag ?? "Universalis";
    _logDebug = logDebug;
    _logWarning = logWarning;
    _onLanded = onLanded;
  }

  /// <summary>Incremented on the main thread whenever a fetch batch lands so callers can re-evaluate cold reads.</summary>
  internal int Version { get; private set; }

  /// <summary>Whether the queue is initialized and accepting lookups.</summary>
  internal bool IsInitialized
  {
    get { lock (_lock) return _cts is not null; }
  }

  /// <summary>Total item IDs currently waiting in the queue or in flight for the active scope.</summary>
  internal int PendingCount
  {
    get
    {
      lock (_lock)
      {
        var count = _queue.Count;
        if (_hasScope)
        {
          foreach (var entry in _inFlight)
            if (entry.Epoch == _scopeEpoch)
              count++;
        }
        return count;
      }
    }
  }

  /// <summary>Seconds remaining until failure backoff lifts, or 0 when healthy.</summary>
  internal int BackoffRemainingSeconds
  {
    get
    {
      var now = _clock.UnixSeconds();
      lock (_lock) return (int)Math.Max(0, _backoffUntil - now);
    }
  }

  /// <summary>Whether <paramref name="itemId"/> is currently queued or in flight for the active scope.</summary>
  internal bool IsPending(uint itemId)
  {
    lock (_lock) return _queue.Contains(itemId) || (_hasScope && _inFlight.Contains((_scopeEpoch, itemId)));
  }

  /// <summary>Arms the queue for background fetches.</summary>
  internal void Initialize()
  {
    CancellationTokenSource? previous;
    lock (_lock)
    {
      previous = _cts;
      _cts = new CancellationTokenSource();
      _workerActive = false;
      _activeWorkerToken = default;
    }
    if (previous is not null)
    {
      previous.Cancel();
      previous.Dispose();
    }
  }

  /// <summary>Cancels active background work and prevents further queueing or landings.</summary>
  public void Dispose()
  {
    CancellationTokenSource? cts;
    lock (_lock)
    {
      cts = _cts;
      _cts = null;
      _workerActive = false;
    }
    if (cts is not null)
    {
      cts.Cancel();
      cts.Dispose();
    }
  }

  /// <summary>
  /// Looks up a cached, TTL-fresh, trust-checked result for <paramref name="itemId"/> under <paramref name="scope"/>.
  /// On cache miss or TTL expiry, queues a background fetch and returns false.
  /// When cached within TTL but missing or exceeding <paramref name="trustDays"/>, returns false without re-queueing.
  /// </summary>
  internal bool TryGet(TScope scope, uint itemId, int ttlHours, int trustDays, out TResult result)
  {
    result = default!;
    if (!TryPrepareLookup(scope, ttlHours, out var now, out var ttlSeconds))
      return false;

    var trustSeconds = (long)trustDays * Durations.DaySeconds;
    CancellationToken? startToken = null;
    var found = false;

    lock (_lock)
    {
      if (_cts is null)
        return false;

      if (IsMissingOrExpiredLocked(itemId, now, ttlSeconds))
      {
        startToken = EnqueueLocked(itemId, out _);
      }
      else if (_getLastUploadAt(_cache[itemId].Result) is long uploaded
               && now - uploaded <= trustSeconds)
      {
        result = _cache[itemId].Result;
        found = true;
      }
    }

    if (startToken is { } token)
      _ = WorkAsync(token);

    return found;
  }

  /// <summary>
  /// Queues missing or TTL-expired IDs in <paramref name="itemIds"/> under <paramref name="scope"/>
  /// and returns how many new IDs were added to the fetch queue.
  /// </summary>
  internal int Prefetch(TScope scope, IReadOnlyCollection<uint> itemIds, int ttlHours)
  {
    if (itemIds.Count == 0 || !TryPrepareLookup(scope, ttlHours, out var now, out var ttlSeconds))
      return 0;

    var queued = 0;
    CancellationToken? startToken = null;

    lock (_lock)
    {
      if (_cts is null)
        return 0;

      foreach (var id in itemIds)
      {
        if (IsMissingOrExpiredLocked(id, now, ttlSeconds))
        {
          var token = EnqueueLocked(id, out var added);
          startToken ??= token;
          if (added)
            queued++;
        }
      }
    }

    if (startToken is { } workerToken)
      _ = WorkAsync(workerToken);

    return queued;
  }

  private bool TryPrepareLookup(TScope scope, int ttlHours, out long now, out long ttlSeconds)
  {
    lock (_lock)
    {
      if (_cts is null)
      {
        now = 0;
        ttlSeconds = 0;
        return false;
      }
    }

    EnsureScope(scope, ttlHours);
    now = _clock.UnixSeconds();
    ttlSeconds = (long)ttlHours * 3600;
    return true;
  }

  private bool IsMissingOrExpiredLocked(uint itemId, long now, long ttlSeconds)
    => !_cache.TryGetValue(itemId, out var entry) || now - entry.FetchedAt > ttlSeconds;

  private void EnsureScope(TScope scope, int ttlHours)
  {
    lock (_lock)
    {
      if (_hasScope && EqualityComparer<TScope>.Default.Equals(_scope, scope))
        return;
    }

    var freshAfter = _clock.UnixSeconds() - (long)ttlHours * 3600;
    Dictionary<uint, (TResult Result, long FetchedAt)> loaded = [];
    try
    {
      loaded = _loadScope(scope, freshAfter);
    }
    catch (Exception ex)
    {
      _logDebug?.Invoke($"[{_logTag}] cache load failed for scope {scope}: {ex.Message}");
    }

    lock (_lock)
    {
      if (_hasScope && EqualityComparer<TScope>.Default.Equals(_scope, scope))
        return;

      _scope = scope;
      _hasScope = true;
      _scopeEpoch++;
      _cache.Clear();
      _queue.Clear();
      foreach (var (id, row) in loaded)
        _cache[id] = new CacheEntry(row.Result, row.FetchedAt);
    }
  }

  private CancellationToken? EnqueueLocked(uint itemId, out bool added)
  {
    if (_hasScope && _inFlight.Contains((_scopeEpoch, itemId)))
    {
      added = false;
      return null;
    }

    added = _queue.Add(itemId);
    // Always verify worker liveness even when the ID was already queued so a stranded queue respawns.
    return TryClaimWorkerLocked();
  }

  private CancellationToken? TryClaimWorkerLocked()
  {
    if (_workerActive || _cts is not { } cts || cts.IsCancellationRequested)
      return null;

    _workerActive = true;
    _activeWorkerToken = cts.Token;
    return _activeWorkerToken;
  }

  private async Task WorkAsync(CancellationToken token)
  {
    try
    {
      while (!token.IsCancellationRequested)
      {
        await _clock.Delay(TimeSpan.FromSeconds(DebounceSeconds), token).ConfigureAwait(false);

        long wait;
        lock (_lock)
          wait = _backoffUntil - _clock.UnixSeconds();
        if (wait > 0)
        {
          await _clock.Delay(TimeSpan.FromSeconds(Math.Min(wait, BackoffSeconds)), token).ConfigureAwait(false);
          continue;
        }

        TScope scope;
        long epoch;
        List<uint> ids;
        lock (_lock)
        {
          if (_queue.Count == 0 || !_hasScope)
          {
            if (_activeWorkerToken == token)
              _workerActive = false;
            return;
          }

          scope = _scope;
          epoch = _scopeEpoch;
          ids = _queue.Take(UniversalisClient.MaxBatch).ToList();
          foreach (var id in ids)
          {
            _queue.Remove(id);
            _inFlight.Add((epoch, id));
          }
        }

        try
        {
          List<TResult>? results = null;
          try
          {
            results = await _fetchAsync(scope, ids, token).ConfigureAwait(false);
          }
          catch (OperationCanceledException)
          {
            return;
          }
          catch (Exception ex)
          {
            lock (_lock)
            {
              if (!token.IsCancellationRequested && _activeWorkerToken == token)
              {
                _backoffUntil = _clock.UnixSeconds() + BackoffSeconds;
                if (_hasScope && _scopeEpoch == epoch && EqualityComparer<TScope>.Default.Equals(_scope, scope))
                {
                  foreach (var id in ids)
                    _queue.Add(id);
                }
              }
            }
            _logWarning?.Invoke($"[{_logTag}] fetch failed ({ids.Count} items) - re-queued, retrying in {BackoffSeconds}s: {ex.Message}");
          }

          if (results is not null)
          {
            try
            {
              await _runOnMainThread(() => Land(scope, epoch, ids, results, token)).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
              return;
            }
            catch (Exception ex)
            {
              _logWarning?.Invoke($"[{_logTag}] failed to store fetched data: {ex.Message}");
            }
          }
        }
        finally
        {
          lock (_lock)
            foreach (var id in ids)
              _inFlight.Remove((epoch, id));
        }
      }
    }
    catch (OperationCanceledException)
    {
      // Disposal or explicit cancellation stops the worker cleanly.
    }
    catch (Exception ex)
    {
      _logWarning?.Invoke($"[{_logTag}] worker stopped unexpectedly: {ex.Message}");
    }
    finally
    {
      lock (_lock)
      {
        if (_activeWorkerToken == token)
          _workerActive = false;
      }
    }
  }

  private void Land(TScope scope, long epoch, List<uint> requested, List<TResult> results, CancellationToken token)
  {
    lock (_lock)
    {
      if (token.IsCancellationRequested || _cts is null || !_hasScope || _scopeEpoch != epoch
          || !EqualityComparer<TScope>.Default.Equals(_scope, scope))
        return;
    }

    var now = _clock.UnixSeconds();
    var byId = new Dictionary<uint, TResult>(Math.Max(requested.Count, results.Count));
    foreach (var result in results)
      byId[_getItemId(result)] = result;
    foreach (var id in requested)
      if (!byId.ContainsKey(id))
        byId[id] = _emptyResult(id);

    lock (_lock)
    {
      if (token.IsCancellationRequested || _cts is null || !_hasScope || _scopeEpoch != epoch
          || !EqualityComparer<TScope>.Default.Equals(_scope, scope))
        return;

      foreach (var (id, row) in byId)
        _cache[id] = new CacheEntry(row, now);
    }

    try
    {
      _persistScope?.Invoke(scope, byId, now);
    }
    catch (Exception ex)
    {
      _logWarning?.Invoke($"[{_logTag}] cache persist failed (memory only this session): {ex.Message}");
    }

    Version++;
    _onLanded?.Invoke(scope, byId.Count);
  }
}
