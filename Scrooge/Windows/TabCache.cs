using System;

namespace Scrooge.Windows;

/// <summary>
/// Cached dashboard query result held between ImGui frames with TTL expiration and explicit
/// <see cref="Invalidate"/> support on user filter or page changes. Injects <see cref="IClock"/>
/// so expiry logic stays pure and testable.
/// </summary>
internal sealed class TabCache<T>
{
  private readonly Func<T> _load;
  private readonly TimeSpan _ttl;
  private readonly IClock _clock;

  private T _value = default!;
  private bool _loaded;
  private DateTime _loadedAt = DateTime.MinValue;

  /// <param name="load">The query. Runs on the caller's thread, on first Get and on every expiry.</param>
  /// <param name="ttl">How long an answer stays honest. Use <see cref="TabCache.OnDemand"/> for caches only the player invalidates.</param>
  /// <param name="clock">The clock the TTL is measured against: the one clock in the plugin, a fake in the tests. No default, so a cache never reads the system clock behind its caller's back.</param>
  internal TabCache(Func<T> load, TimeSpan ttl, IClock clock)
  {
    _load = load;
    _ttl = ttl;
    _clock = clock;
  }

  /// <summary>When the held value was loaded. <see cref="DateTime.MinValue"/> before the first load.</summary>
  internal DateTime LoadedAt => _loadedAt;

  /// <summary>True when a value is held (whether or not it is still fresh).</summary>
  internal bool HasValue => _loaded;

  /// <summary>Returns the cached value while fresh, or reloads it when expired or invalidated.</summary>
  internal T Get()
  {
    var now = _clock.UtcDateTime();
    if (!_loaded || now - _loadedAt > _ttl)
    {
      _value = _load();
      _loaded = true;
      _loadedAt = now;
    }
    return _value;
  }

  /// <summary>Drops the held answer. The next <see cref="Get"/> re-queries.</summary>
  internal void Invalidate()
  {
    _loaded = false;
    _value = default!;
  }
}

/// <summary>Shared <see cref="TabCache{T}"/> expiration cadences.</summary>
internal static class TabCache
{
  /// <summary>Refresh interval for headline strip queries sitting above every tab.</summary>
  internal static readonly TimeSpan Headline = TimeSpan.FromSeconds(5);

  /// <summary>Tab-body refresh interval balancing UI responsiveness with SQLite query cost.</summary>
  internal static readonly TimeSpan Tab = TimeSpan.FromSeconds(30);

  /// <summary>
  /// Infinite TTL for paged or filtered queries whose freshness depends on user input via
  /// <see cref="Invalidate"/> rather than elapsed time.
  /// </summary>
  internal static readonly TimeSpan OnDemand = TimeSpan.MaxValue;
}
