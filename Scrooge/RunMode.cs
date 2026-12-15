namespace Scrooge;

/// <summary>
/// Determines what kind of run is in progress.
/// </summary>
/// <remarks>
/// Kept in its own file so pricing decisions can take it without Dalamud dependencies
/// (linked into Scrooge.Tests). Null represents a runless hotkey read.
/// </remarks>
public enum RunMode
{
  /// <summary>Repricing existing retainer listings.</summary>
  Pinch,
  /// <summary>Listing new items from inventory onto retainers.</summary>
  Hawk,
  /// <summary>Hands-off desynthesis automation over the SalvageItemSelector addon.</summary>
  Desynth,
  /// <summary>GC Expert Delivery turn-in. Renders in the Run Log; seals value and ETA stay on the orchestrator's RunLifecycle for the inline Ledger readout.</summary>
  Gc,
  /// <summary>Venture Coffer rider: opens coffers at the front of the round's disposition and narrates each unlocked item. No pricing/lane semantics - a bag-unlock pass.</summary>
  Coffer,

  /// <summary>
  /// Bag scan (read-bank-cancel): walks listable bag items through the full market-board
  /// read and pricing spine without writing a price or confirming a listing. Distinct
  /// from Pinch (no standing listing) and Hawk (nothing posted), so <see cref="PricingPass.Decide"/>
  /// routes it as its own mode.
  /// </summary>
  Recon,
}
