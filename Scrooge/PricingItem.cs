using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>User-assigned action for a triage item.</summary>
public enum StandingAction
{
  /// <summary>No action selected - item stays in the list.</summary>
  None,
  /// <summary>Pull from MB and vendor-sell to NPC.</summary>
  Vendor,
  /// <summary>Pull from MB back to inventory (no vendor).</summary>
  Pull,
  /// <summary>Reprice on the MB with price guards bypassed.</summary>
  Reprice,
  /// <summary>
  /// Pull from MB, then melt - the pull runs at the retainer, the melt at the
  /// next desynth stop, and the queued pull intent persists across the retainer-to-bag
  /// transition.
  /// </summary>
  Melt,
  /// <summary>Pull from MB, then GC turn-in - same contract as Melt.</summary>
  Gc,
}

/// <summary>Result state of evaluating a single item's price during a pricing pass.</summary>
public enum PricingResult
{
  /// <summary>Not yet processed.</summary>
  Pending,
  /// <summary>Price was set successfully (pinch run - existing listing repriced).</summary>
  Applied,
  /// <summary>New listing placed successfully (hawk run).</summary>
  Listed,
  /// <summary>Item skipped (mannequin, or other non-priceable state).</summary>
  Skipped,
  /// <summary>
  /// Candidate ask falls below the effective floor -
  /// <c>max(MinimumListingPrice, PriceFloor.For(mode, vendor))</c> - so no legal
  /// listing exists at this price. Legacy persisted rows carrying <c>below_minimum</c>
  /// fold to this value on read.
  /// </summary>
  BelowFloor,
  /// <summary>No MB listings found (was sentinel -1).</summary>
  NoData,
  /// <summary>
  /// Legacy persisted result kept for historical rows; capped price increases
  /// now step upward and record <see cref="Applied"/> instead of blocking.
  /// </summary>
  CapBlocked,
  /// <summary>
  /// Lane held: history too thin to build a lane (local and community).
  /// Pinch keeps the price and flags; a Hawk run does not auto-list.
  /// </summary>
  LaneHeld,
  /// <summary>Below floor + auto vendor sell enabled - will vendor-sell.</summary>
  VendorSell,
  /// <summary>Item is on the ban list - observed but not repriced.</summary>
  Banned,
  /// <summary>
  /// Standing ask contested because own-ledger desynths of this item pay more per
  /// attempt than the current market ask; routes an informational proposal to triage.
  /// </summary>
  MeltBeatsAsk,
  /// <summary>
  /// Recon evaluated the item through the pricing spine, banked the decision into
  /// <c>decision_cache</c>, and cancelled the panel without writing or listing.
  ///
  /// <para>Exists solely as an honest reporting state for logs and diagnostics; listing
  /// prevention is enforced structurally by <see cref="PricingPass.Decide"/> returning
  /// before the act path and passing <c>postedNothing: isReconRun</c> to accounting.</para>
  /// </summary>
  Reconned,
}

/// <summary>
/// Holds all identity, pricing, and result state for a single item being evaluated
/// during a pricing pass.
/// </summary>
internal class PricingItem
{
  // --- Identity (populated when item enters the pipeline) ---

  /// <summary>Position in the retainer sell list (0-based). Used for context menu targeting.</summary>
  public int SlotIndex { get; init; }

  /// <summary>Game item ID (base ID, no HQ offset).</summary>
  public uint ItemId { get; set; }

  /// <summary>Display name from the game addon (cleaned, no SeString control chars).</summary>
  public string ItemName { get; set; } = "";

  /// <summary>Whether this is a high-quality item.</summary>
  public bool IsHq { get; set; }

  /// <summary>Stack size of the listing.</summary>
  public int Quantity { get; set; }

  /// <summary>Name of the retainer this item is listed on.</summary>
  public string RetainerName { get; set; } = "";

  // --- Prices (populated as discovered during the pipeline) ---

  /// <summary>Current listing price on the retainer (what we have it listed at).</summary>
  public int? CurrentListingPrice { get; set; }

  /// <summary>Calculated MB undercut price (from MarketBoardHandler). Null if not yet received.</summary>
  public int? MbPrice { get; set; }

  /// <summary>Number of sales in the last 14 days from sale history.</summary>
  public int HistorySaleCount { get; set; }

  /// <summary>Median sale price from the last 14 days.</summary>
  public int? HistoryMedianPrice { get; set; }

  /// <summary>NPC vendor sell price from Lumina (Item.PriceLow).</summary>
  public int VendorPrice { get; set; }

  // --- Result ---

  /// <summary>Outcome of the pricing evaluation. Set by the pipeline, read by orchestrators.</summary>
  public PricingResult Result { get; set; } = PricingResult.Pending;

  /// <summary>Maximum price-increase step percentage recorded when a capped rise applies.</summary>
  public float? PriceChangePercent { get; set; }

  /// <summary>The final price that was applied (if Result is Applied or Listed).</summary>
  public int? FinalPrice { get; set; }

  /// <summary>
  /// Inserted <c>decision_receipts</c> row ID for this decision, stored so
  /// post-application true-up can record the final applied price and retainer.
  /// </summary>
  public long? ReceiptId { get; set; }

  /// <summary>
  /// Candidate price rejected by a guard or deferred by the raise cap, kept so
  /// narration reports the compared operand rather than the raw board read:
  /// <list type="bullet">
  ///   <item>On the floor-rejection path, holds the rejected lane or own-sale candidate
  ///     after <see cref="FinalPrice"/> is cleared (distinct from <see cref="MbPrice"/>).</item>
  ///   <item>On the capped-reprice path, holds the uncapped target proposal deferred by
  ///     the raise cap.</item>
  /// </list>
  /// </summary>
  public int? RejectedPrice { get; set; }

  /// <summary>
  /// Failing pricing verdict (<see cref="PricingResult.BelowFloor"/> or
  /// <see cref="PricingResult.NoData"/>) captured before <see cref="Result"/> is
  /// overwritten with <see cref="PricingResult.VendorSell"/>, so vendor-sale logging
  /// preserves why the item fell back. Null for Always Vendor or non-fallback items.
  /// </summary>
  public PricingResult? VendorFallbackFrom { get; set; }

  /// <summary>When true, cap and hold guards are skipped for this item (set by triage reprice); lane evaluation still runs to choose the anchor.</summary>
  public bool BypassPriceGuards { get; set; }

  /// <summary>True when the target price came from the per-run price cache, so lane evaluation skips while this retainer still applies its own raise cap independently.</summary>
  public bool FromPriceCache { get; set; }

  /// <summary>
  /// Banked recon decision plan spent by this Hawk listing pass, or null when running
  /// the live board-read chain.
  ///
  /// <para>Stamped at enqueue time by the list stage so cached posts omit Compare Prices
  /// and the board-read await ladder from their task queue entirely.</para>
  ///
  /// <para>Distinct from <see cref="FromPriceCache"/>, which is the per-run price memo
  /// across identical item names within one Pinch run; <see cref="CachedPost"/> spans
  /// runs using a prior Recon pass's banked decision.</para>
  /// </summary>
  public CachedPostPlan? CachedPost { get; set; }

  // --- Market-board await/retry state (transient, per item) ---

  /// <summary>Deadline for the current MB await window. MinValue = window not yet armed.</summary>
  public DateTime MbAwaitDeadline { get; set; } = DateTime.MinValue;

  /// <summary>MB request attempts completed (1 initial + up to 3 retries). Reported in the timeout hold.</summary>
  public int MbAttempts { get; set; }

  /// <summary>True when every MB request attempt elapsed with no response - hold and retry next pinch.</summary>
  public bool MbTimedOut { get; set; }

  /// <summary>Board depth when the current MB await window was armed - the pager's progress baseline. -1 = not armed.</summary>
  public int MbDepthAtArm { get; set; } = -1;

  /// <summary>
  /// Resets all market-board await and retry state back to its initial unarmed values.
  /// Must be called whenever a board completes or before re-pricing a reused
  /// <see cref="PricingItem"/> so a stale deadline cannot prematurely advance retry
  /// windows and double-click Compare Prices.
  /// </summary>
  public void ResetBoardWait()
  {
    MbAwaitDeadline = DateTime.MinValue;
    MbDepthAtArm = -1;
    MbAttempts = 0;
    MbTimedOut = false;
  }

  /// <summary>True when the local lane was thin and a community history fetch was queued this pass (warm next pinch).</summary>
  public bool CommunityQueued { get; set; }

  /// <summary>
  /// Lane pricing decision for this item. Populated whenever lane pricing evaluates the item
  /// (including triage bypass and runless hotkey passes); <c>null</c> when skipped or excluded
  /// before lane evaluation (banned item, unresolved identity, run price-cache hit, recon
  /// cached post, or board timeout).
  /// </summary>
  public LaneDecision? Lane { get; set; }

  /// <summary>
  /// Snapshot of the world this pass was judged against (standing listing, sale
  /// count, newest sale, cheapest competitor). Built in the lane block, read at
  /// the flag-raise site so a held flag remembers what it was asked about. Null
  /// when the lane block didn't run.
  /// </summary>
  public StandingMemory.EvidenceSnapshot? LaneEvidence { get; set; }

  /// <summary>
  /// Standing-listing reasons whose rule FIRED this pass (<c>lane_held</c>, <c>crasher_seat</c>).
  /// Drives self-heal: on pass completion, any open flag on this (item, retainer) whose reason is
  /// NOT here has resolved and closes itself.
  /// </summary>
  public HashSet<string> RaisedFlagReasons { get; } = new();

  /// <summary>Action assigned by the user in the triage window. Used by the orchestrator.</summary>
  public StandingAction QueuedAction { get; set; } = StandingAction.None;

  /// <summary>
  /// Detached copy of this item with its own <see cref="RaisedFlagReasons"/> set.
  /// <see cref="PricingPass.Decide"/> works on its own copy so decision evaluation never
  /// mutates the live item directly; verdict application updates the live item afterward.
  /// <c>PricingItemCopyTests</c> fails if a property is added and omitted here.
  /// </summary>
  internal PricingItem Copy()
  {
    var copy = new PricingItem
    {
      SlotIndex = SlotIndex,
      ItemId = ItemId,
      ItemName = ItemName,
      IsHq = IsHq,
      Quantity = Quantity,
      RetainerName = RetainerName,
      CurrentListingPrice = CurrentListingPrice,
      MbPrice = MbPrice,
      HistorySaleCount = HistorySaleCount,
      HistoryMedianPrice = HistoryMedianPrice,
      VendorPrice = VendorPrice,
      Result = Result,
      PriceChangePercent = PriceChangePercent,
      FinalPrice = FinalPrice,
      ReceiptId = ReceiptId,
      RejectedPrice = RejectedPrice,
      VendorFallbackFrom = VendorFallbackFrom,
      BypassPriceGuards = BypassPriceGuards,
      FromPriceCache = FromPriceCache,
      CachedPost = CachedPost,
      MbAwaitDeadline = MbAwaitDeadline,
      MbAttempts = MbAttempts,
      MbTimedOut = MbTimedOut,
      MbDepthAtArm = MbDepthAtArm,
      CommunityQueued = CommunityQueued,
      Lane = Lane,
      LaneEvidence = LaneEvidence,
      QueuedAction = QueuedAction,
    };
    copy.RaisedFlagReasons.UnionWith(RaisedFlagReasons);
    return copy;
  }
}
