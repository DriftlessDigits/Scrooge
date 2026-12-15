using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Scrooge.Capture;
using Scrooge.Capture.Adapters;

namespace Scrooge;

/// <summary>
/// Subscribes to game events for passive gil tracking outside of pinch/hawk runs.
/// Captures balance snapshots on zone change, summoning bell visits, and logout.
/// Parses chat messages for NPC vendor transactions and teleport costs.
/// Owned by Plugin, disposed on unload.
/// </summary>
internal sealed class GilTrackEventListener : IDisposable
{
  /// <summary>The teleport row booked off the "You spent" line, waiting for the ZoneInit that names where it went.</summary>
  private (long RowId, long BookedAt)? _pendingTeleport;

  /// <summary>True between duty enter and leave; the span that books the duty's changes is the seam's duty adapter.</summary>
  private bool _inDuty;

  private static readonly HashSet<TerritoryIntendedUseEnum> DutyExclusions =
  [
    TerritoryIntendedUseEnum.Eureka,
    TerritoryIntendedUseEnum.Bozja,
    TerritoryIntendedUseEnum.Occult_Crescent,
  ];

  // The seam's adapters this listener drives: the chat lines it hands over and the spans it opens and closes.
  private readonly TeleportAdapter _teleport;
  private readonly VendorSaleAdapter _vendorSale;
  private readonly NpcPurchaseAdapter _npcPurchase;
  private readonly RetainerSaleAdapter _retainerSale;
  private readonly BoardPurchaseAdapter _board;
  private readonly RepairAdapter _repair;
  private readonly SpanAdapter _quest;
  private readonly SpanAdapter _fate;
  private readonly SpanAdapter _duty;

  internal GilTrackEventListener()
  {
    var seam = GilTracker.Seam;
    _teleport = seam.Teleport;
    _vendorSale = seam.VendorSale;
    _npcPurchase = seam.NpcPurchase;
    _retainerSale = seam.RetainerSale;
    _board = seam.Board;
    _repair = seam.Repair;
    _quest = seam.Quest;
    _fate = seam.Fate;
    _duty = seam.Duty;

    Plugin.Game.TerritoryChanged += OnTerritoryChanged;
    Plugin.Game.Logout += OnLogout;
    Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "RetainerList", OnRetainerListSetup);
    Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "ItemSearch", OnMarketBoardOpen);
    Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, "ItemSearch", OnMarketBoardClose);
    Svc.Chat.ChatMessage += OnChatMessage;
    _teleport.OnBooked = OnTeleportBooked;
    _repair.OnCountCompleted = c => GilStorage.SetRepairCount(c.RowId, c.Quantity, c.UnitPrice) > 0;

    // Tier 1 capture points
    Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "JournalResult", OnQuestRewardSetup);
    Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, "JournalResult", OnQuestRewardFinalize);
    Svc.AddonLifecycle.RegisterListener(AddonEvent.PreSetup, "FateReward", OnFateRewardPreSetup);
    Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "FateReward", OnFateRewardPostSetup);
    Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, "FateReward", OnFateRewardFinalize);
  }

  public void Dispose()
  {
    Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, "FateReward", OnFateRewardFinalize);
    Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "FateReward", OnFateRewardPostSetup);
    Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreSetup, "FateReward", OnFateRewardPreSetup);
    Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, "JournalResult", OnQuestRewardFinalize);
    Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "JournalResult", OnQuestRewardSetup);
    _teleport.OnBooked = null;
    _repair.OnCountCompleted = null;
    Svc.Chat.ChatMessage -= OnChatMessage;
    Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, "ItemSearch", OnMarketBoardClose);
    Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "ItemSearch", OnMarketBoardOpen);
    Plugin.Game.TerritoryChanged -= OnTerritoryChanged;
    Plugin.Game.Logout -= OnLogout;
    Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "RetainerList", OnRetainerListSetup);

    // A span left open past unload would claim every later change under a stale name.
    if (_board.IsOpen) _board.Close();
    if (_quest.IsOpen) _quest.Close();
    if (_fate.IsOpen) _fate.Close();
    if (_duty.IsOpen) _duty.Close();
    _inDuty = false;
  }

  private unsafe void OnTerritoryChanged(uint territoryId)
  {
    GilTracker.TakeBalanceSnapshot("zone_change");
    CompleteTeleport(territoryId);

    // Debug: log untracked gap between the last two snapshots
    var gap = GilStorage.GetLatestSnapshotGap();
    if (gap.HasValue && gap.Value.Untracked != 0)
    {
      Svc.Log.Debug(
        $"[GilTrack] Untracked change: {gap.Value.Untracked:N0}g " +
        $"(snapshot diff: {gap.Value.SnapshotDiff:N0}g, tracked net: {gap.Value.TrackedNet:N0}g)");
    }

    var cfcId = Content.ContentFinderConditionRowId;
    var intendedUse = Content.TerritoryIntendedUse;
    var isExcluded = intendedUse.HasValue && DutyExclusions.Contains(intendedUse.Value);

    if (cfcId is > 0 && !isExcluded && !_inDuty)
    {
      // Entering a duty: every wallet change from here to leave books under its name.
      _inDuty = true;
      var dutyName = Content.ContentName ?? $"Duty {cfcId}";
      _duty.Open(dutyName);
      Svc.Log.Debug($"[GilTrack] Entered duty: {dutyName} (CFC {cfcId})");
    }
    else if (_inDuty && (cfcId is null or 0 || isExcluded))
    {
      _inDuty = false;
      Svc.Log.Debug($"[GilTrack] Left duty: {_duty.Name}");
      _duty.Close();
    }
  }

  private void OnLogout(int type, int code)
  {
    GilTracker.TakeBalanceSnapshot("logout");
    // The session is over: close the spans this listener opened, so none claims the next
    // character's changes. The board books a drop it still holds as "unknown item" and books
    // nothing when it holds none; the next duty enter reopens the duty span.
    if (_board.IsOpen) _board.Close();
    if (_quest.IsOpen) _quest.Close();
    if (_fate.IsOpen) _fate.Close();
    if (_duty.IsOpen) _duty.Close();
    _inDuty = false;
  }

  /// <summary>
  /// Summoning bell - we're at the bell so retainer data IS available.
  /// Captures full snapshot including per-retainer balances.
  /// </summary>
  private unsafe void OnRetainerListSetup(AddonEvent type, AddonArgs args)
  {
    if (Plugin.Game.PlayerGil() is not long playerGil) return;

    var now = Plugin.Clock.UnixSeconds();
    var retainers = Plugin.Game.RetainerBalances();

    // Dedup: skip only if last snapshot < 60s ago and both player gil and every
    // retainer balance match the latest banked reads.
    var last = GilStorage.GetLatestSnapshot();
    if (BellSnapshotDedupe.ShouldSkip(
          now, playerGil, retainers,
          last?.Timestamp, last?.PlayerGil, last?.RetainerGil))
      return;

    // Venture-token stock piggybacks the bell snapshot (V15) - burn/acquire
    // rate falls out of the deltas. Null when the read fails; never guessed.
    var snapshotId = GilStorage.InsertGilSnapshot(now, playerGil, "summoning_bell",
      ventureTokens: Plugin.Game.VentureTokens);

    // At the bell, retainer balances are populated
    foreach (var (name, gil) in retainers)
      GilStorage.InsertRetainerSnapshot(snapshotId, name, gil);

    Svc.Log.Debug($"[GilTrack] Bell snapshot: {playerGil:N0}g player + retainer balances");

    GilGoals.Evaluate();
  }

  // --- Market Board purchase tracking (the board span) ---

  private void OnMarketBoardOpen(AddonEvent type, AddonArgs args) => _board.Open();

  /// <summary>
  /// Parses a board purchase line (<see cref="MarketPurchaseLine"/>): item id and HQ ride
  /// the line's ItemPayload while quantity comes from the text; total gil comes from the
  /// paired wallet drop (fee included).
  /// </summary>
  private void BookMarketPurchase(SeString message, string text, MarketPurchaseLine line)
  {
    Svc.Log.Info($"[GilTrack] mb_purchase line: {text}");
    var itemPayload = message.Payloads.OfType<ItemPayload>().FirstOrDefault();
    var itemId = itemPayload?.ItemId ?? 0u;
    var itemName = itemId != 0 ? GilTracker.GetItemName(itemId) : "unknown item";
    var isHq = itemPayload?.IsHQ ?? false;

    var rowId = _board.OnPurchaseLine(itemId, itemName, line.Quantity, isHq);
    Svc.Log.Debug($"[GilTrack] mb_purchase: {itemName} x{line.Quantity} ("
      + (rowId is long id ? $"booked #{id}" : "waiting for its wallet drop") + ")");
  }

  private void OnMarketBoardClose(AddonEvent type, AddonArgs args)
  {
    Svc.Log.Debug($"[GilTrack] mb close: {_board.Waiting} line(s) waiting");
    _board.Close();
  }

  // --- Chat message transaction capture ---

  private void OnChatMessage(IHandleableChatMessage chatMessage)
  {
    var typeId = (int)chatMessage.LogKind;
    var message = chatMessage.Message;

    // Retainer sale notifications. Pattern match is the gate - chat type still TBD,
    // but the "sold for X gil (after fees)" phrasing is unique enough to avoid
    // false positives across all chat channels. Parser logs the observed chat type
    // so we can tighten the filter later if needed.
    if (ParseRetainerSale(message, typeId)) return;
    if (ParseGilSpent(message, typeId)) return;

    // Repair counts pattern-match across all chat kinds; observed kind is logged for diagnostics.
    if (RepairLine.TryParse(message.TextValue, out var repaired))
    {
      Svc.Log.Info($"[GilTrack] repair line on kind {typeId}: {message.TextValue}");
      _repair.OnCountLine(repaired, Plugin.Clock.NowMs);
      return;
    }

    if (typeId == 57)
      ParseSystemMessage(message);
  }

  /// <summary>
  /// Parses type 57 (SystemMessage) for NPC vendor buy/sell and MB purchase counting.
  /// "You purchase a [item] for X gil." → npc_purchase (spent)
  /// "You sell [N ][item] for X gil." → vendor_sale (earned) - the ONE writer, see VendorSaleLine
  /// "You purchase [N ][item]." (no price) → mb_purchase, naming the wallet drop the board span claims (MarketPurchaseLine)
  /// </summary>
  private void ParseSystemMessage(SeString message)
  {
    var text = message.TextValue;

    if (text.StartsWith("You purchase", StringComparison.OrdinalIgnoreCase))
    {
      // Check if it has a price - NPC purchases have "for X gil", MB purchases don't
      if (NpcPurchaseLine.TryParse(text) is int price)
      {
        // NPC purchase with price
        ParseNpcBuySell(message, text, price);
      }
      else if (MarketPurchaseLine.TryParse(text, out var purchase))
      {
        // MB purchase - no price in the line; item + count here, gil off the wallet drop
        BookMarketPurchase(message, text, purchase);
      }
    }
    else if (VendorSaleLine.TryParse(text, out var sale))
    {
      // Single writer of vendor_sale: executors handle run-log, chat notice, and receipt
      // stamps, leaving gil booking to this chat line. Log raw text until confirmed stable.
      Svc.Log.Info($"[GilTrack] vendor_sale line: {text}");
      BookVendorSale(message, sale);
    }
  }

  private void BookVendorSale(SeString message, VendorSaleLine sale)
  {
    if (sale.TotalGil <= 0) return;
    var itemPayload = message.Payloads.OfType<ItemPayload>().FirstOrDefault();
    if (itemPayload == null) return;

    var itemId = itemPayload.ItemId;
    var itemName = GilTracker.GetItemName(itemId);

    var now = Plugin.Clock.UnixSeconds();
    var rowId = _vendorSale.Offer(sale, itemId, itemName, GilTracker.GetItemCategory(itemId),
      itemPayload.IsHQ, now, Plugin.Clock.NowMs);

    Svc.Log.Debug($"[GilTrack] vendor_sale: {itemName} x{sale.Quantity} = {sale.TotalGil:N0}g ({Claimed(rowId)})");
  }

  /// <summary>Hands a priced NPC purchase line to its adapter, which books it against the wallet.</summary>
  private void ParseNpcBuySell(SeString message, string text, int amount)
  {
    if (amount <= 0) return;

    var itemPayload = message.Payloads.OfType<ItemPayload>().FirstOrDefault();
    if (itemPayload == null) return;

    var itemId = itemPayload.ItemId;
    var isHq = itemPayload.IsHQ;
    var itemName = GilTracker.GetItemName(itemId);
    var category = GilTracker.GetItemCategory(itemId);

    // "for X gil" is the total - check for quantity in text ("3 [item]" pattern)
    var qtyMatch = Regex.Match(text, @"(\d+)\s+" + Regex.Escape(itemName));
    var quantity = qtyMatch.Success ? int.Parse(qtyMatch.Groups[1].Value) : 1;

    var now = Plugin.Clock.UnixSeconds();
    var rowId = _npcPurchase.Offer(amount, itemId, itemName, category, quantity, isHq, now, Plugin.Clock.NowMs);

    Svc.Log.Debug($"[GilTrack] {GilSources.NpcPurchase}: {itemName} x{quantity} = {amount:N0}g ({Claimed(rowId)})");
  }

  /// <summary>
  /// Parses a retainer sale notification from chat into a pending retainer_sale transaction.
  /// The line's grammar lives in <see cref="RetainerSaleLine"/> (pure, tested); the
  /// city it names is the only witness to which market tax the amount already paid.
  ///
  /// Pending rows get enriched (retainer_name, buyer_name, real server timestamp) when
  /// the RetainerHistoryHook later reconciles them via ProcessSaleHistory.
  ///
  /// Returns true if this message was a retainer sale (whether or not it parsed cleanly),
  /// so the caller knows to skip other chat handlers.
  /// </summary>
  private bool ParseRetainerSale(SeString message, int typeId)
  {
    var text = message.TextValue;
    if (!RetainerSaleLine.TryParse(text, out var line)) return false;

    // Log observed chat type on every match until we've confirmed it's stable.
    // Tighten to a typeId filter once we're sure the game only uses one channel.
    Svc.Log.Info($"[GilTrack] retainer_sale chat type={typeId}: {text}");

    var totalGil = line.TotalGil;
    if (totalGil <= 0) return true;

    var itemPayload = message.Payloads.OfType<ItemPayload>().FirstOrDefault();
    if (itemPayload == null)
    {
      Svc.Log.Warning($"[GilTrack] retainer_sale: no ItemPayload in chat message — skipping. Text: {text}");
      return true;
    }

    var itemId = itemPayload.ItemId;
    var isHq = itemPayload.IsHQ;
    var itemName = GilTracker.GetItemName(itemId);
    var category = GilTracker.GetItemCategory(itemId);

    var now = Plugin.Clock.UnixSeconds();
    _retainerSale.BookPending(line, itemId, itemName, category, isHq, now);

    Svc.Log.Debug($"[GilTrack] retainer_sale (pending): {itemName} x{line.Quantity} = {totalGil:N0}g in {(line.City.Length > 0 ? line.City : "an unknown city")}");
    return true;
  }

  // --- Tier 1: Quest Rewards (JournalResult addon) ---

  /// <summary>
  /// The reward window opened: the quest span opens under the quest's name, read here so the
  /// rows booked while the window is up carry it.
  /// </summary>
  private unsafe void OnQuestRewardSetup(AddonEvent type, AddonArgs args)
  {
    var questName = "";
    try
    {
      var addon = (AtkUnitBase*)args.Addon.Address;
      if (addon->AtkValues[1].Type != 0)
        questName = addon->AtkValues[1].GetValueAsString();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[GilTrack] Failed to read quest name: {ex.Message}");
    }
    _quest.Open(questName);
    Svc.Log.Debug($"[GilTrack] Quest reward window opened: '{questName}'");
  }

  private void OnQuestRewardFinalize(AddonEvent type, AddonArgs args)
  {
    Svc.Log.Debug($"[GilTrack] Quest reward window closed: '{_quest.Name}'");
    _quest.Close();
  }

  // --- Tier 1: FATE Rewards (FateReward addon) ---

  /// <summary>
  /// The FATE span runs from the window's PreSetup to its PreFinalize. The wallet witness
  /// reads on the framework tick after the window's setup has run, so closing at
  /// PostSetup would close before the witness saw the reward.
  /// </summary>
  private void OnFateRewardPreSetup(AddonEvent type, AddonArgs args)
  {
    _fate.Open();
    Svc.Log.Debug("[GilTrack] FATE reward window opening");
  }

  /// <summary>The window is set up: its title names the span's rows.</summary>
  private unsafe void OnFateRewardPostSetup(AddonEvent type, AddonArgs args)
  {
    var fateName = "";
    try
    {
      var addon = (AtkUnitBase*)args.Addon.Address;
      if (GenericHelpers.IsAddonReady(addon))
      {
        var textNode = addon->GetTextNodeById(6);
        if (textNode != null)
          fateName = textNode->NodeText.ToString();
      }
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[GilTrack] Failed to read FATE name: {ex.Message}");
    }
    _fate.Rename(fateName);
    Svc.Log.Debug($"[GilTrack] FATE reward: '{fateName}'");
  }

  private void OnFateRewardFinalize(AddonEvent type, AddonArgs args) => _fate.Close();

  // --- Shared helpers ---

  /// <summary>
  /// Parses the teleport fee line ("You spent X gil.") across all chat kinds and logs the
  /// observed chat type so channel filtering can be refined once confirmed.
  /// </summary>
  private bool ParseGilSpent(SeString message, int typeId)
  {
    var text = message.TextValue;

    if (TeleportLine.TryParse(text) is not int amount) return false;

    Svc.Log.Info($"[GilTrack] teleport chat type={typeId}: {text}");

    if (amount <= 0) return true;

    var now = Plugin.Clock.UnixSeconds();
    var rowId = _teleport.Offer(amount, now, Plugin.Clock.NowMs);

    Svc.Log.Debug($"[GilTrack] teleport: {amount:N0}g ({Claimed(rowId)}; destination lands with the zone change)");
    return true;
  }

  /// <summary>The door booked a teleport, on either order: the next ZoneInit names where it went.</summary>
  private void OnTeleportBooked(long rowId) =>
    _pendingTeleport = (rowId, Plugin.Clock.UnixSeconds());

  /// <summary>How a chat line's offer landed, for its debug line: booked now, or armed for its wallet change.</summary>
  private static string Claimed(long? rowId) =>
    rowId is long id ? $"booked #{id}" : "armed for its wallet change";

  /// <summary>
  /// Completes a pending teleport row once the subsequent ZoneInit arrives within 10s,
  /// resolving territory place and PlaceNameZone city from the sheet via
  /// <see cref="TerritoryDestination.TryResolve"/>.
  /// </summary>
  private void CompleteTeleport(uint territoryId)
  {
    if (_pendingTeleport is not { } pending) return;
    _pendingTeleport = null;
    var age = Plugin.Clock.UnixSeconds() - pending.BookedAt;
    if (age > 10)
    {
      Svc.Log.Debug($"[GilTrack] teleport row {pending.RowId} left without a destination - zone change came {age}s later");
      return;
    }

    // Place + city off the sheet, residential zones standing alone - shared with the fare writer.
    if (!TerritoryDestination.TryResolve(territoryId, out var place, out var zone)) return;

    if (GilStorage.SetTeleportDestination(pending.RowId, place, zone) == 0)
    {
      Svc.Log.Warning($"[GilTrack] teleport row {pending.RowId} not completed - the book holds no teleport row by that id ({place}, {zone})");
      return;
    }
    Svc.Log.Debug($"[GilTrack] teleport -> {place} ({zone}), territory {territoryId}");
  }
}
