using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;
using Scrooge.Capture;

namespace Scrooge;

/// <summary>
/// NPC TRANSPORT FARES (ferry, chocobo porter, airship): the one wallet spend that
/// fires every session and prints nothing the book can read. Currency Tracker's
/// WarpCosts recipe, in Scrooge's shape: when a SelectYesno opens in a territory
/// whose Warp rows carry a gil condition, and its prompt names a gil amount
/// (<see cref="FarePrompt"/>), that amount ARMS the fare adapter
/// (<see cref="Capture.Adapters.FareAdapter"/>), which owns the rest: for thirty seconds
/// it claims the wallet change that drops by exactly that amount while BetweenAreas is
/// set (the game deducts during the transition), and the door books one <c>fare</c> row. The ZoneInit
/// that follows names the destination, the same way a teleport's does. A drop with no
/// travel behind it is NOT a fare (a vendor confirm in a port town) and books nothing -
/// logged so the vocabulary can be learned.
///
/// No vtable hook on the Yes button (Currency Tracker's route): a hot-load disposes
/// every tracker mid-session, and a dangling hook is a crash, not a missed row.
/// </summary>
internal sealed unsafe class FareTracker : IDisposable
{
  private const int DestinationLeashSeconds = 10;

  private readonly HashSet<uint> _gilWarpTerritories;
  private (long RowId, long BookedAt)? _pendingDestination;

  internal FareTracker()
  {
    _gilWarpTerritories = Svc.Data.GetExcelSheet<Warp>()
      .Where(w => w.WarpCondition.ValueNullable is { Gil: > 0 })
      .Select(w => w.TerritoryType.RowId)
      .Where(t => t != 0)
      .ToHashSet();
    Svc.Log.Debug($"[GilTrack] fare: {_gilWarpTerritories.Count} territories carry a gil warp");

    GilTracker.Seam.Fare.OnBooked = OnFareBooked;
    Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "SelectYesno", OnYesnoSetup);
    Plugin.Game.TerritoryChanged += OnTerritoryChanged;
  }

  public void Dispose()
  {
    Plugin.Game.TerritoryChanged -= OnTerritoryChanged;
    Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "SelectYesno", OnYesnoSetup);
    GilTracker.Seam.Fare.OnBooked = null;
  }

  private void OnYesnoSetup(AddonEvent type, AddonArgs args)
  {
    var territory = Plugin.Game.Territory;
    if (!_gilWarpTerritories.Contains(territory)) return;

    var addon = (AddonSelectYesno*)args.Addon.Address;
    if (addon == null || addon->PromptText == null) return;
    var text = addon->PromptText->NodeText.ToString();
    if (string.IsNullOrWhiteSpace(text)) return;

    if (!FarePrompt.TryParse(text, out var amount))
    {
      // The instrument for the grammar: a gil word with no amount in a warp town is worth a line.
      if (text.Contains("gil", StringComparison.OrdinalIgnoreCase))
        Svc.Log.Info($"[GilTrack] fare prompt without an amount (territory {territory}): {text}");
      return;
    }
    GilTracker.Seam.Fare.Arm(amount, text, territory, Plugin.Clock.NowMs);
    Svc.Log.Info($"[GilTrack] fare candidate: {amount:N0}g (territory {territory}): {text}");
  }

  /// <summary>The door booked the fare: the zone change that follows names where it went.</summary>
  private void OnFareBooked(long rowId)
  {
    _pendingDestination = (rowId, Plugin.Clock.UnixSeconds());
    Svc.Log.Info($"[GilTrack] fare: row {rowId} booked (destination lands with the zone change)");
  }

  /// <summary>The ZoneInit after a paid fare names where it went; a porter within the zone never fires this and keeps the prompt as its only witness.</summary>
  private void OnTerritoryChanged(uint territoryId)
  {
    if (_pendingDestination is not { } pending) return;
    _pendingDestination = null;
    var age = Plugin.Clock.UnixSeconds() - pending.BookedAt;
    if (age > DestinationLeashSeconds)
    {
      Svc.Log.Debug($"[GilTrack] fare row {pending.RowId} left without a destination - zone change came {age}s later");
      return;
    }
    if (!TerritoryDestination.TryResolve(territoryId, out var place, out var zone)) return;
    if (GilStorage.SetTeleportDestination(pending.RowId, place, zone) == 0)
    {
      Svc.Log.Warning($"[GilTrack] fare row {pending.RowId} not completed - the book holds no fare row by that id ({place}, {zone})");
      return;
    }
    Svc.Log.Debug($"[GilTrack] fare -> {place} ({zone}), territory {territoryId}");
  }
}
