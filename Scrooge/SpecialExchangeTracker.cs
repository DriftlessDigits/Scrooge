using System;
using System.Collections.Generic;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using Scrooge.Capture;

namespace Scrooge;

/// <summary>
/// The span of a "special exchange" addon that doesn't bracket cleanly on PreFinalize (Custom
/// Delivery, Wondrous Tails). The span opens on PostSetup; the end is detected by polling
/// <see cref="ConditionFlag.OccupiedInEvent"/> and <see cref="ConditionFlag.OccupiedInQuestEvent"/>
/// via Framework.Update - when the player is no longer occupied, the exchange is complete and
/// the span closes. The span adapter books every witnessed wallet change inside it as its own
/// row, named for the addon.
///
/// Mirrors CurrencyTracker's SpecialExchange pattern.
/// </summary>
internal sealed class SpecialExchangeTracker : IDisposable
{
  /// <summary>
  /// Each addon maps to the span that books it under its capture class. Same rules as
  /// <see cref="ExchangeTracker"/>: user-facing language, no generic fallback.
  /// </summary>
  private static readonly Dictionary<string, SpanAdapter> AddonSpans = new()
  {
    { "SatisfactionSupply", GilTracker.Seam.CustomDelivery },
    { "WeeklyBingoResult", GilTracker.Seam.WondrousTails },
  };

  /// <summary>The span of the exchange in progress, null when none is.</summary>
  private SpanAdapter? _open;

  internal SpecialExchangeTracker()
  {
    foreach (var addonName in AddonSpans.Keys)
      Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, addonName, OnOpen);
  }

  public void Dispose()
  {
    Svc.Framework.Update -= OnFrameworkUpdate;
    foreach (var addonName in AddonSpans.Keys)
      Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, addonName, OnOpen);
    _open?.Close();
    _open = null;
  }

  private void OnOpen(AddonEvent type, AddonArgs args)
  {
    if (_open is not null) return; // ignore nested openings
    if (!AddonSpans.TryGetValue(args.AddonName, out var span)) return;

    span.Open(args.AddonName, args.AddonName);
    _open = span;
    Svc.Framework.Update += OnFrameworkUpdate;
    Svc.Log.Debug($"[GilTrack] {span.Source} opened");
  }

  /// <summary>
  /// Polled every game frame while an exchange is open. Closes the span once the player is
  /// no longer occupied by the NPC interaction.
  /// </summary>
  private void OnFrameworkUpdate(IFramework framework)
  {
    if (_open is not { } span) return;
    var conditions = Plugin.Game.Conditions;
    if (conditions[(int)ConditionFlag.OccupiedInEvent]) return;
    if (conditions[(int)ConditionFlag.OccupiedInQuestEvent]) return;

    Svc.Framework.Update -= OnFrameworkUpdate;
    span.Close();
    _open = null;
    Svc.Log.Debug($"[GilTrack] {span.Source} closed");
  }
}
