using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Per-Round bag variant exclusion set keyed by <c>(ItemId, IsHq)</c>.
/// Items unchecked on the Hawk Wares front door are skipped for this Round only
/// across all four exits (List, Desynth, GC Turn-in, Vendor) and skipped during
/// Bag Scan so they spend zero board reads. Pull intents stay included by
/// definition. Pure and Dalamud-free (linked into the test project).
/// </summary>
internal sealed class RoundScope
{
  private readonly HashSet<BellVariant> _skipped = [];

  /// <summary>How many bag variants are currently excluded for this Round.</summary>
  internal int SkippedCount => _skipped.Count;

  /// <summary>Monotonic revision counter bumped whenever the skipped variant set changes.</summary>
  internal int Version { get; private set; }

  /// <summary>Excludes <paramref name="itemId"/> (<paramref name="isHq"/>) for this Round only.</summary>
  internal void Skip(uint itemId, bool isHq)
  {
    if (itemId == 0) return;
    if (_skipped.Add(new BellVariant(itemId, isHq)))
      Version++;
  }

  /// <summary>Re-includes <paramref name="itemId"/> (<paramref name="isHq"/>) in this Round.</summary>
  internal void Include(uint itemId, bool isHq)
  {
    if (_skipped.Remove(new BellVariant(itemId, isHq)))
      Version++;
  }

  /// <summary>Sets whether <paramref name="itemId"/> (<paramref name="isHq"/>) is included in this Round.</summary>
  internal void SetIncluded(uint itemId, bool isHq, bool included)
  {
    if (included) Include(itemId, isHq);
    else Skip(itemId, isHq);
  }

  /// <summary>True when <paramref name="itemId"/> (<paramref name="isHq"/>) is currently excluded.</summary>
  internal bool IsSkipped(uint itemId, bool isHq)
    => _skipped.Contains(new BellVariant(itemId, isHq));

  /// <summary>
  /// True when the variant stays in scope for this Round. Open pull intents
  /// stay included by definition even if the variant had been skipped.
  /// </summary>
  internal bool IsIncluded(uint itemId, bool isHq, bool isPullIntent = false)
    => isPullIntent || !_skipped.Contains(new BellVariant(itemId, isHq));

  /// <summary>Clears all exclusions for the next Round.</summary>
  internal void Clear()
  {
    if (_skipped.Count == 0) return;
    _skipped.Clear();
    Version++;
  }

  /// <summary>Exports skipped variants via <see cref="BellCommit.Encode"/> for reload persistence.</summary>
  internal List<long> Export()
    => _skipped.Select(BellCommit.Encode).Order().ToList();

  /// <summary>Restores skipped variants from <see cref="RoundState.SkippedBagVariants"/>.</summary>
  internal void Restore(IEnumerable<long>? encoded)
  {
    _skipped.Clear();
    if (encoded is not null)
    {
      foreach (var code in encoded)
      {
        var variant = BellCommit.Decode(code);
        if (variant.ItemId != 0)
          _skipped.Add(variant);
      }
    }
    Version++;
  }

  /// <summary>
  /// Filters <paramref name="slots"/> to variants in scope (respecting pull intents)
  /// while omitting banned variants (<paramref name="bannedItemIds"/>).
  /// </summary>
  internal static List<T> FilterSlots<T>(
    IEnumerable<T> slots,
    Func<T, uint> itemIdOf,
    Func<T, bool> isHqOf,
    RoundScope? scope,
    IReadOnlySet<uint>? bannedItemIds = null,
    IReadOnlySet<(uint ItemId, bool IsHq)>? pullIntents = null)
  {
    var result = new List<T>();
    foreach (var slot in slots)
    {
      var itemId = itemIdOf(slot);
      if (itemId == 0) continue;
      var isHq = isHqOf(slot);
      var fullId = ItemVariant.Encode(itemId, isHq);
      if (bannedItemIds is not null && bannedItemIds.Contains(fullId)) continue;
      var hasPull = pullIntents is not null && pullIntents.Contains((itemId, isHq));
      if (scope is not null && !scope.IsIncluded(itemId, isHq, hasPull)) continue;
      result.Add(slot);
    }
    return result;
  }
}
