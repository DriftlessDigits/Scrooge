using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Single source of truth for routing knob defaults. Both <c>Configuration</c>
/// (player settings) and <see cref="RoutingConfig"/> (per-batch snapshot) initialize
/// from these constants so defaults cannot drift apart.
/// </summary>
internal static class RoutingDefaults
{
  internal const int ReviewBandPct = 15;
  internal const int MinHistorySamples = 3;
  internal const int VentureBandFull = 1250;
  internal const int SealCurveFullBelow = 1_000;
  internal const int SealCurveZeroAbove = 3_000;
  internal const int SkillupWorthYellow = 50_000;
  internal const int SkillupWorthRed = 100_000;
}

/// <summary>
/// The routing thresholds as plain data, snapshotted once per batch from
/// Configuration by RoutingInputService.BeginBatch. The rules engine and the
/// listing gate read ONLY this - keeping them pure functions that tests can
/// drive without Dalamud. Defaults come from <see cref="RoutingDefaults"/>.
/// </summary>
internal sealed record RoutingConfig
{
  public int RoutingReviewBandPct { get; init; } = RoutingDefaults.ReviewBandPct;
  /// <summary>Minimum DC-scope settled sales before community evidence counts (snapshot of LaneMinHistorySamples - same bar the lane uses).</summary>
  public int CommunityMinSamples { get; init; } = RoutingDefaults.MinHistorySamples;
  public int VentureBandFull { get; init; } = RoutingDefaults.VentureBandFull;
  /// <summary>
  /// Seal S-curve anchors: at or below FullBelow, seals score at full value; at or above
  /// ZeroAbove, at nothing; smoothstep between (midpoint 2,000 tokens). Stock-anchored
  /// to keep venture token reserves hovering near the midpoint. See <see cref="SealRunway"/>.
  /// </summary>
  public int SealCurveFullBelow { get; init; } = RoutingDefaults.SealCurveFullBelow;
  /// <summary>The curve's zero-value ceiling - see <see cref="SealCurveFullBelow"/>.</summary>
  public int SealCurveZeroAbove { get; init; } = RoutingDefaults.SealCurveZeroAbove;
  /// <summary>
  /// Gil value assigned to a desynth skillup so skillup-eligible items compete
  /// inside ordinary value comparisons rather than gating exits; very high market
  /// prices still outbid skillups, and red is valued above yellow.
  /// </summary>
  public int SkillupWorthYellow { get; init; } = RoutingDefaults.SkillupWorthYellow;
  public int SkillupWorthRed { get; init; } = RoutingDefaults.SkillupWorthRed;

  /// <summary>
  /// Price floor rule matching pinch pricing: asks must clear
  /// <c>max(MinimumListingPrice, PriceFloor.For(mode, vendor))</c> so the router
  /// never proposes a List exit the pinch would refuse to write.
  /// </summary>
  public PriceFloorMode FloorMode { get; init; } = PriceFloorMode.None;

  /// <summary>The player's own floor, snapshotted with the mode. 0 = disabled.</summary>
  public int MinimumListingPrice { get; init; }
}

/// <summary>
/// Batch-scoped context for routing evaluations: one DB pass for sales and
/// melt values, one venture-stock read, one config snapshot. Build once per
/// evaluation round (e.g. a Hawk window refresh), then Collect() per item is
/// pure lookups. Pure data - no game or storage references.
/// </summary>
internal sealed class RoutingBatch
{
  public Dictionary<(uint ItemId, bool IsHq), (int Price, long Timestamp, int? SoldAfterDays)> LastSales { get; init; } = [];
  public Dictionary<(uint ItemId, bool IsHq), long> MeltValues { get; init; } = [];
  /// <summary>
  /// Ilvl-banded melt prior rolled up once per batch from the same yield rollup
  /// <see cref="MeltValues"/> is built from. Defaults to <see cref="MeltPriorTable.Empty"/>
  /// so the built-in 16-band equipment baselines remain available when storage is unavailable or empty.
  /// </summary>
  public MeltPriorTable MeltPriors { get; init; } = MeltPriorTable.Empty;
  /// <summary>Venture token stock, or null when the inventory read failed (the seal S-curve's stock operand).</summary>
  public int? VentureStock { get; init; }
  /// <summary>Seals-to-gil rate for this batch: empirical (venture returns) when enough data exists, else the config placeholder.</summary>
  public int SealToGilRate { get; init; }
  /// <summary>True when SealToGilRate was measured from venture returns; false = config placeholder (reasons say so).</summary>
  public bool SealRateEmpirical { get; init; }
  /// <summary>The routing thresholds this batch evaluates under.</summary>
  public required RoutingConfig Rules { get; init; }
  /// <summary>
  /// The batch's wall clock, unix seconds - stamped once by BeginBatch off the one
  /// clock so every item's sale-age reads against the same instant (and pure tests
  /// can pin it). Required: a batch cannot be built without its time, and
  /// RoutingInputService.Collect refuses one stamped 0.
  /// </summary>
  public required long NowUnix { get; init; }
}

/// <summary>
/// Protection flags read off the inventory slot + gearset module at scan time.
/// Any set flag routes the item to Hold - never auto-routed.
/// </summary>
internal readonly record struct ItemProtections(bool InGearset, bool Spiritbond100, bool HasMateria)
{
  public bool Any => InGearset || Spiritbond100 || HasMateria;

  public string Describe()
  {
    if (!Any) return "";
    var parts = new List<string>(3);
    if (InGearset) parts.Add("in a gearset");
    if (Spiritbond100) parts.Add("spiritbond 100%");
    if (HasMateria) parts.Add("has materia");
    return string.Join(", ", parts);
  }
}

/// <summary>
/// Everything the routing rules need to know about one item variant.
/// Inputs only - no verdicts here. All evidence is local and free
/// (own sales, own yields, game sheets, player flags).
/// </summary>
internal sealed record RoutingItemInputs
{
  // Identity + sheet facts
  public required uint ItemId { get; init; }
  public required bool IsHq { get; init; }
  public string Name { get; init; } = "";
  public int Ilvl { get; init; }
  public bool IsEquipment { get; init; }
  /// <summary>Has a market search category - can be listed at all. Untradable gear's only exits are melt/GC/vendor.</summary>
  public bool IsMarketable { get; init; }
  /// <summary>
  /// The sheet's Desynth flag is non-zero - the item can be melted (some gear carries
  /// a repair class with Desynth=0 and cannot desynth). Remains independent of whether
  /// yield history exists yet, and closes the desynth exit when false.
  /// </summary>
  public bool IsDesynthable { get; init; }
  public int VendorPrice { get; init; }

  // Evidence
  /// <summary>Own last sale for this variant (price, when, days listed before selling).</summary>
  public (int Price, long Timestamp, int? SoldAfterDays)? LastSale { get; init; }
  /// <summary>
  /// How many days ago that sale settled, against the batch's clock. Null when
  /// there is no sale or the batch is unstamped. Narration context only: displayed
  /// alongside the List score.
  /// </summary>
  public int? LastSaleAgeDays { get; init; }
  /// <summary>Yield gil per desynth attempt from the player's own ledger.</summary>
  public long? MeltValuePerAttempt { get; init; }
  /// <summary>
  /// The ilvl band's expected melt value, for a DESYNTHABLE item the ledger has no
  /// history for. Strictly subordinate to <see cref="MeltValuePerAttempt"/> - the
  /// same seed-then-measured arc as the seal rate, where the measurement supersedes
  /// the estimate the moment it exists. Null when the item is not desynthable, or
  /// when its band could not clear the evidence floor.
  /// </summary>
  public MeltPrior? MeltBandPrior { get; init; }
  /// <summary>GC Expert Delivery seals, when eligible.</summary>
  public int? SealValue { get; init; }

  /// <summary>
  /// Home-world sale velocity for this quality (units/day) from the
  /// Universalis almanac. Null = no trusted data (offline, stale past the
  /// trust window, unmarketable, or still fetching).
  /// </summary>
  public double? MarketVelocity { get; init; }
  /// <summary>Days since ANYONE last bought this item here (Universalis).</summary>
  public int? MarketLastSaleDays { get; init; }

  /// <summary>
  /// The router's single List operand: what the pricing spine would list this
  /// variant at today from the banked board read and going rate via
  /// <see cref="Scrooge.Board.BoardCache.EvaluateBanked"/>, matching Review's List cell and the
  /// relist preview so recommendations and displayed prices stay aligned. Null when
  /// unmarketable or storage fails; a write whose <see cref="ListWrite.Ask"/> is null
  /// represents an intentional spine hold.
  /// </summary>
  public ListWrite? Write { get; init; }

  /// <summary>
  /// Median DC-scope settled sale price for this quality (Universalis
  /// community history). Used for narration and confidence axes; DC pricing enters
  /// List through <see cref="Write"/>'s community substitute lane rather than as a
  /// separate List operand.
  /// </summary>
  public long? CommunityMedian { get; init; }
  /// <summary>How many DC settled sales back that median (0 = none).</summary>
  public int CommunitySampleCount { get; init; }

  // Desynth skill state (null color = not desynthesizable / no repair class)
  public DesynthSkillupColor? DesynthColor { get; init; }
  public bool DesynthSkillupEligible { get; init; }

  // Player flags
  public bool IsBanned { get; init; }
  public bool IsAlwaysVendor { get; init; }

  // Protections (gearset / spiritbond / materia) - Hold pile material.
  // Slot-level facts the caller reads at scan time; default = unprotected.
  public bool IsProtected { get; init; }
  public string ProtectionReason { get; init; } = "";
}

/// <summary>Which exits exist as real doors for a given item (marketable, desynthable, sealable, vendorable).</summary>
internal readonly record struct ExitDoors(bool List, bool Desynth, bool Gc, bool Vendor)
{
  /// <summary>Default when no sheet facts exist yet: every door open.</summary>
  internal static readonly ExitDoors AllOpen = new(true, true, true, true);

  /// <summary>True when <paramref name="exit"/> is legal on this item.</summary>
  internal bool Has(RoutingExit exit) => exit switch
  {
    RoutingExit.List => List,
    RoutingExit.Desynth => Desynth,
    RoutingExit.Gc => Gc,
    RoutingExit.Vendor => Vendor,
    _ => false,
  };
}
