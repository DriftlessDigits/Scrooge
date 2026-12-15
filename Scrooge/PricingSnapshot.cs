using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>The item the sell panel opened on, as its raw name resolved against the item sheet.</summary>
/// <param name="ItemId">The item's base id.</param>
/// <param name="IsHq">Whether the panel's name carried the HQ mark.</param>
internal readonly record struct PanelIdentity(uint ItemId, bool IsHq);

/// <summary>
/// THE PRICING SETTINGS AS THEY STAND AT ONE READ: every knob the pricing decision
/// prices under. <c>LivePricingSettings.Read</c> reads them off the configuration for
/// every price decision (see its doc for which callers those are, and which reads of
/// the same knobs stay outside it), so no two price decisions read a knob two ways.
/// </summary>
internal sealed record PricingSettings
{
  /// <summary>The dreamer line, as the knob stores it (<c>UpwardRepriceMultiplier</c>).</summary>
  public required float UpwardRepriceMultiplier { get; init; }
  /// <summary>The fewest sales a lane prices off.</summary>
  public required int LaneMinHistorySamples { get; init; }
  /// <summary>The item's sale-age half-life, resolved for the item the settings were read for.</summary>
  public required double LaneHalfLifeDays { get; init; }
  /// <summary>The HQ premium over the NQ going rate, in percent as the knob stores it.</summary>
  public required int HqPremiumPercent { get; init; }
  /// <summary>How many seats the walk may step past.</summary>
  public required int SeatBudget { get; init; }
  /// <summary>The HQ toggle: an HQ item prices off its HQ lane only when it is on.</summary>
  public required bool HqPricing { get; init; }
  /// <summary>The mode half of the one floor law.</summary>
  public required PriceFloorMode PriceFloorMode { get; init; }
  /// <summary>The player's minimum, the other half of the one floor law.</summary>
  public required int MinimumListingPrice { get; init; }
  /// <summary>The undercut write style (the write, and the receipt's posture).</summary>
  public required UndercutMode UndercutMode { get; init; }
  /// <summary>The undercut amount (the write, and the receipt's posture).</summary>
  public required int UndercutAmount { get; init; }
  /// <summary>The Humanized style's largest pinch.</summary>
  public required int HumanizedMaxPinch { get; init; }
  /// <summary>Whether the first pass undercuts our own rows (the board feed, and the receipt's posture).</summary>
  public required bool UndercutSelf { get; init; }
  /// <summary>Whether the pinch's raise cap is on.</summary>
  public required bool EnableMaxPriceIncreaseCap { get; init; }
  /// <summary>The raise cap, percent per step.</summary>
  public required float MaxPriceIncreasePercentage { get; init; }
  /// <summary>How old the player's own last sale may be and still price a silent market (0 = no limit).</summary>
  public required int StalePriceDays { get; init; }
  /// <summary>Whether a hawk item the floor refuses goes to the vendor.</summary>
  public required bool AutoVendorSellOnPriceCheckFail { get; init; }

  /// <summary>The five lane knobs, as <see cref="LaneEvaluation.Config"/> takes them.</summary>
  public LaneSettings Lane => new(
    UpwardRepriceMultiplier, LaneMinHistorySamples, LaneHalfLifeDays, HqPremiumPercent, SeatBudget);

  /// <summary>The undercut write style, as <see cref="UndercutWrite.Apply"/> takes it.</summary>
  public UndercutStyle Undercut => new(UndercutMode, UndercutAmount, HumanizedMaxPinch);

  /// <summary>The settings the board feed reads (the first pass and its floor sentinel).</summary>
  public BoardSettings Board => new(HqPricing, UndercutSelf, Undercut, PriceFloorMode, MinimumListingPrice);

  /// <summary>The one floor law over these settings, for an item's vendor price.</summary>
  public EffectiveFloor Floor(long? vendorPrice)
    => PriceFloor.Effective(PriceFloorMode, vendorPrice, MinimumListingPrice);
}

/// <summary>
/// THE READS THE DECISION MAKES ONLY ON THE PATH THAT NEEDS THEM. Laziness is behavior
/// here: the community lookup queues a fetch on a miss, the tape is a storage read, the
/// undercut rolls the dice, so each one is asked exactly where the pass always asked
/// it, and never on a path that did not.
///
/// <para>Live, these are live functions - the storage, the board feed, the Universalis
/// caches, and the shared dice instance - and serve as the recording boundary. The decision
/// is pure over them: tests or replays pass lookups over recorded answers.</para>
/// </summary>
internal sealed record PassReads
{
  /// <summary>The lane's evidence for an item: the banked tape, or the packet in hand when the tape reads empty.</summary>
  public required Func<uint, IReadOnlyList<LaneSale>> Tape { get; init; }
  /// <summary>The captured board for an item (item id, HQ-only), own rows flagged.</summary>
  public required Func<uint, bool, List<LaneListing>> Board { get; init; }
  /// <summary>DC-scope settled sales for an item, or null on a miss (live, a miss queues the fetch).</summary>
  public required Func<uint, IReadOnlyList<LaneSale>?> Community { get; init; }
  /// <summary>The pace when no local window reports one: the packet's rate, else the almanac's (item id, HQ).</summary>
  public required Func<uint, bool, double?> FallbackVelocity { get; init; }
  /// <summary>The player's own last sale of an item (item id, HQ): price and unix time, or null.</summary>
  public required Func<uint, bool, (int Price, long Timestamp)?> OwnLastSale { get; init; }
  /// <summary>The dice the undercut write rolls (a Humanized style's rolls); live, the one <c>Plugin.Dice</c> the board feed rolls too.</summary>
  public required IDice Dice { get; init; }
  /// <summary>The cached post's veto seam: fresh board data for a variant (item id, HQ), or null.</summary>
  public required Func<uint, bool, FreshBoardRead?> FreshBoard { get; init; }
}

/// <summary>
/// Immutable snapshot of all inputs to a single pricing pass, captured once at entry:
/// sell panel state, run mode, board data, sale tape, community answers, settings,
/// vendor price, banked Look, own last sale, ban list, and clock.
/// <see cref="PricingPass.Decide"/> reads nothing outside this snapshot.
/// </summary>
internal sealed record PricingSnapshot
{
  /// <summary>
  /// The pass running, read once at the door off the live run: Pinch (which the standing
  /// reprice runs as), Hawk or Recon - or null on the runless hotkey door. The exception
  /// door can tear a recon run down mid-pass, so the live run is never asked twice.
  /// </summary>
  public required RunMode? Mode { get; init; }
  /// <summary>The panel's item name as the addon gave it (SeString control characters included): the chat link's source and the price cache's key.</summary>
  public required string RawName { get; init; }
  /// <summary>The same name cleaned: the run log's name column.</summary>
  public required string CleanName { get; init; }
  /// <summary>The panel's item as its name resolved, or null when the item sheet did not know the name.</summary>
  public required PanelIdentity? Panel { get; init; }
  /// <summary>The panel's asking-price box as it stood when the pass opened it.</summary>
  public required int PanelAsk { get; init; }
  /// <summary>
  /// A detached copy of the item under pricing, as the door populated it and the board
  /// read left it: identity, the standing ask, the vendor price, the first pass's price
  /// and verdict, the board-wait state, the banked Look (<see cref="PricingItem.CachedPost"/>),
  /// the per-run cache hit. Null on the runless hotkey door.
  /// </summary>
  public required PricingItem? Item { get; init; }
  /// <summary>The runless door's first-pass price (the hotkey path has no item to carry it).</summary>
  public required int? HotKeyPrice { get; init; }
  /// <summary>The pricing knobs.</summary>
  public required PricingSettings Settings { get; init; }
  /// <summary>The ban list: base ids, HQ variants at +1,000,000.</summary>
  public required IReadOnlySet<uint> BannedItemIds { get; init; }
  /// <summary>The game's own listing count for the board this pass read (x-of-y), or null when the proxy said nothing.</summary>
  public required int? BoardTotal { get; init; }
  /// <summary>The Round's run id, banked on recon's Look.</summary>
  public required long RoundRunId { get; init; }
  /// <summary>The one clock (read where the pass always read it: the lane's now, the sale age, the cached post's age, the Look's stamp).</summary>
  public required IClock Clock { get; init; }
  /// <summary>The path-dependent reads.</summary>
  public required PassReads Reads { get; init; }
}
