using System;
using System.Collections.Generic;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using ECommons.DalamudServices;
using Scrooge.Capture;

namespace Scrooge;

/// <summary>
/// Opens and closes the span of an exchange-style addon - the Repairs window and the FC
/// chest - on PostSetup and PreFinalize. The span adapter books every witnessed wallet
/// change inside the window as its own row, named for the addon, spent or earned by the
/// change's sign (an FC chest withdrawal is a rise). The repair span also carries the
/// "N items repaired." lines as each row's quantity; the listener feeds it those.
/// One window at a time: a hooked addon opening while another is open is ignored.
/// </summary>
internal sealed class ExchangeTracker : IDisposable
{
  /// <summary>
  /// Maps each hooked addon to the span that books it under its capture class. Data is
  /// logged verbatim - any grouping (e.g. "appearance" = glamour + dye) is a UI concern
  /// layered on top, never baked into the stored capture class. One addon at a time; no generic
  /// fallback.
  /// </summary>
  private static readonly Dictionary<string, ISpan> AddonSpans = new()
  {
    { "Repair", GilTracker.Seam.Repair },
    { "FreeCompanyChest", GilTracker.Seam.FcChest },
  };

  /// <summary>The span of the window that is open, null when none is.</summary>
  private ISpan? _open;

  internal ExchangeTracker()
  {
    foreach (var addonName in AddonSpans.Keys)
    {
      Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, addonName, OnOpen);
      Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, addonName, OnClose);
    }
  }

  public void Dispose()
  {
    foreach (var addonName in AddonSpans.Keys)
    {
      Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, addonName, OnOpen);
      Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, addonName, OnClose);
    }
    _open?.Close();
    _open = null;
  }

  private void OnOpen(AddonEvent type, AddonArgs args)
  {
    if (_open is not null) return; // ignore nested openings - one span per window
    if (!AddonSpans.TryGetValue(args.AddonName, out var span)) return;

    // The addon names the rows: item and counterparty, as the window rows always carried.
    span.Open(args.AddonName, args.AddonName);
    _open = span;
    Svc.Log.Debug($"[GilTrack] {span.Source} opened");
  }

  private void OnClose(AddonEvent type, AddonArgs args)
  {
    if (_open is null || !AddonSpans.TryGetValue(args.AddonName, out var span) || span != _open) return;
    span.Close();
    _open = null;
    Svc.Log.Debug($"[GilTrack] {span.Source} closed");
  }
}
