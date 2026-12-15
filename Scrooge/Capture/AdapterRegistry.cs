using System.Collections.Generic;

namespace Scrooge.Capture;

/// <summary>
/// Maps each capture class (<see cref="IClaimAdapter.Source"/>) to its single registered adapter in
/// sign-in order. One writer per capture class is enforced at sign-in by refusing duplicates with a
/// warning so double-booking cannot happen. Sign-in order is also claim order: the
/// <see cref="Arbiter"/> offers each witnessed change in this order and books the first claim.
/// </summary>
internal sealed class AdapterRegistry(ICaptureLog log)
{
  private readonly List<IClaimAdapter> _adapters = [];
  private readonly Dictionary<string, IClaimAdapter> _bySource = [];

  /// <summary>
  /// Registered adapters in sign-in order - the order the <see cref="Arbiter"/> offers each
  /// witnessed change so the first claim owns it. Refused adapters are excluded.
  /// </summary>
  internal IReadOnlyList<IClaimAdapter> Adapters => _adapters;

  /// <summary>
  /// Signs an adapter in as the sole writer of its capture class. Returns true when the adapter
  /// now owns its class, or false with a warning naming both adapters when another already owns
  /// it; the refused adapter never runs.
  /// </summary>
  internal bool SignIn(IClaimAdapter adapter)
  {
    if (_bySource.TryGetValue(adapter.Source, out var holder))
    {
      log.Warning($"[Capture] sign-in refused: {adapter.GetType().Name} names capture class '{adapter.Source}', "
        + $"already claimed by {holder.GetType().Name} - one writer per capture class; the second never runs");
      return false;
    }
    _bySource[adapter.Source] = adapter;
    _adapters.Add(adapter);
    log.Debug($"[Capture] signed in: {adapter.GetType().Name} owns '{adapter.Source}'");
    return true;
  }
}
