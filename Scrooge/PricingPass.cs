using System;
using System.Collections.Generic;
using System.Linq;
using Scrooge.Windows;

namespace Scrooge;

/// <summary>
/// Pure decision core for a single pricing pass: takes one <see cref="PricingSnapshot"/>
/// and returns one <see cref="PricingVerdict"/> specifying fork choice, guard checks,
/// written price, run-log rows, flags, counters, receipt data, and recon bank writes.
/// <c>ItemPricingPipeline.ApplyVerdict</c> carries out the returned verdict.
///
/// <para>Pure over <see cref="PassReads"/>: touches no game state, storage, config
/// statics, or live item instances (works on a detached copy). Linked into
/// <c>Scrooge.Tests</c>.</para>
/// </summary>
internal static class PricingPass
{
  /// <summary>
  /// Disagreement tolerance percentage passed to <see cref="CachedPostVeto"/>. Currently
  /// inert while <see cref="PassReads.FreshBoard"/> returns null, and retained as a named
  /// constant for the arbitration call site.
  /// </summary>
  internal const int VetoDisagreeTolerancePct = 10;

  /// <summary>Decides one pricing pass.</summary>
  internal static PricingVerdict Decide(PricingSnapshot s)
  {
    var effects = new List<PassEffect>();
    // Work on a detached copy so evaluation never mutates the live item directly.
    var it = s.Item?.Copy();
    var clean = s.CleanName;
    long? adoptedReceipt = null;

    // Ban check - the item went through the MB lookup but its price is never changed.
    if (s.Panel is { } panel)
    {
      var banId = ItemVariant.Encode(panel.ItemId, panel.IsHq);
      if (s.BannedItemIds.Contains(banId))
      {
        var mb = it?.MbPrice;
        // Banned items during Hawk runs reside in bags with no prior listing price.
        var where = it?.CurrentListingPrice is int listed && listed > 0
          ? $"Listed at {listed:N0}"
          : "Not listed";
        var detail = mb.HasValue
          ? $"{where}, MB at {mb:N0}"
          : $"{where}, no MB data";
        effects.Add(new RunLogRow(ItemOutcome.Banned, clean, detail, Hover: null));
        if (it != null) it.Result = PricingResult.Banned;

        // Confirm only on standing Pinch reprices (preserves existing ask). Non-standing passes
        // (Hawk, Recon, and runless Post'n'Pinch) cancel so the panel's pre-filled 1-gil price
        // can never be confirmed onto the market.
        var banned = ItemLanding.Of(it);
        return new PricingVerdict(PassOutcome.Banned,
          s.Mode == RunMode.Pinch ? PanelClose.Confirm : PanelClose.Cancel,
          CachedRefused: false, AdoptedReceiptId: null, banned, banned, Receipt: null, effects);
      }
    }

    // Cached post path: when enqueue gated this item onto a fresh banked Recon decision,
    // no board query ran. Check identity parity (base ID + HQ flag, because bag-slot
    // tracking checks item ID only) and ask the FreshBoard veto seam before posting.
    // On an identity mismatch, fail closed without falling through to a boardless spine.
    var cachedRefused = false;
    var ridingCache = false;
    if (it?.CachedPost is { RidesCache: true } cached && !cached.Matches(it.ItemId, it.IsHq))
    {
      cachedRefused = true;
      it.Result = PricingResult.NoData;
      effects.Add(new PluginLogLine(PassLogLevel.Warning, $"[Bell] Cached post refused: the panel opened on "
        + $"{it.ItemId}{(it.IsHq ? " HQ" : "")}, the banked decision was for "
        + $"{cached.ItemId}{(cached.IsHq ? " HQ" : "")} - nothing posted."));
    }
    else if (it?.CachedPost is { RidesCache: true } banked)
    {
      var veto = CachedPostVeto.Decide(
        it.ItemId, it.IsHq, banked.Price, s.Reads.FreshBoard, VetoDisagreeTolerancePct);

      if (veto == VetoVerdict.PostCached)
      {
        ridingCache = true;
        it.FinalPrice = (int)Math.Min(banked.Price, int.MaxValue);
        it.Result = PricingResult.Pending;

        // Adopt Recon's banked receipt ID so PricingPassEnding updates its decided price
        // and listing retainer when this listing posts. See CachedPostTrueUp.
        if (CachedPostTrueUp.Adopt(banked, refused: false) is long adopted)
        {
          adoptedReceipt = adopted;
          it.ReceiptId = adopted;
        }

        effects.Add(RunLogRow.Of(ItemOutcome.PostedFromRecon, PricingVoice.VoiceName(it, clean),
          CachedPostNote.Line(banked.Price, banked.BankedAt, s.Clock.UnixSeconds())));
      }
      // RePriceOnFresh needs no branch of its own: the spine block below evaluates normally.
    }

    // --- Lane decision: the pricing spine ---
    // Runs across Pinch, Hawk, Recon, and triage-bypass passes alike (bypass skips holds
    // and raise caps, not lane anchor selection). Excludes own listings from foreignAsks
    // so a board holding only our listing counts as empty (0).
    // -1 marks that lane evaluation did not run.
    var laneForeignCount = -1;
    ReceiptWrite? receipt = null;
    if (it != null
        && it.ItemId != 0
        && !it.FromPriceCache
        // A refused cached post has no live board packet, so skip lane evaluation.
        && !cachedRefused
        // A cached post already carries Recon's evaluated price; re-running without a board
        // packet would overwrite it with an EmptyBoard or cold-tape hold.
        && !ridingCache)
    {
      if (it.MbTimedOut)
      {
        // A board that never answered across every retry window cannot distinguish
        // an empty board from a dropped response: hold before reading tape or board
        // and write no receipt or anchor.
        it.FinalPrice = null;
        it.Result = PricingResult.LaneHeld;
      }
      else
      {
        var laneCfg = LaneEvaluation.Config(s.Settings.Lane);
        var hqPricing = s.Settings.HqPricing && it.IsHq;
        var now = s.Clock.UnixSeconds();
        var sales = s.Reads.Tape(it.ItemId);

        var board = s.Reads.Board(it.ItemId, hqPricing);
        // The foreign asks, in board order: the count, the cheapest, the receipt's depth
        // and the grading's asks all read this one walk.
        var foreignAsks = ForeignAsks(board);
        laneForeignCount = foreignAsks.Count;

        // Evaluate lane pricing; community history and fallback velocity are queried lazily
        // only when the local lane or local sale window is too thin.
        var item = it;
        var answer = LaneEvaluation.Evaluate(
          sales, board, it.IsHq, hqPricing, laneCfg, now,
          communityProvider: () =>
          {
            var community = s.Reads.Community(item.ItemId);
            if (community == null)
              item.CommunityQueued = true; // miss queued a fetch; warm next pinch
            return community;
          },
          fallbackVelocityProvider: () => s.Reads.FallbackVelocity(item.ItemId, item.IsHq),
          it.CurrentListingPrice);
        var (window, lane, velocity, decision) =
          (answer.Window, answer.Lane, answer.Velocity, answer.Decision);

        // Evidence snapshot for decision memory: the world this hold is judged against.
        // Cheapest foreign board price is the undercut probe; newest quality-matched sale
        // + lane sample count are the "did history grow" probe; the standing listing is
        // the manual-price anchor.
        long cheapestForeign = 0;
        foreach (var ask in foreignAsks)
          if (cheapestForeign == 0 || ask < cheapestForeign)
            cheapestForeign = ask;
        long latestSale = 0;
        foreach (var sale in sales)
          if (sale.IsHq == hqPricing && sale.Timestamp > latestSale)
            latestSale = sale.Timestamp;
        it.LaneEvidence = new StandingMemory.EvidenceSnapshot(
          it.CurrentListingPrice ?? 0,
          lane?.SampleCount ?? 0,
          latestSale,
          cheapestForeign);

        it.Lane = decision;

        // A receipt that cannot be composed is a receipt that is not written, said at
        // Warning, and pricing goes on - the apply side's write failure says the same.
        // Runless Post'n'Pinch carries no retainer context (empty retainer name), so skip
        // writing a standing receipt rather than inserting an orphan row under "".
        if (s.Mode is not null)
        {
          try
          {
            receipt = Receipt(s, it, foreignAsks, sales, window, lane, velocity, decision, hqPricing);
          }
          catch (Exception ex)
          {
            effects.Add(new PluginLogLine(PassLogLevel.Warning, $"[Receipt] Failed to write decision receipt: {ex.Message}"));
          }
        }

        // Compute undercut ask using snapshot dice, then enforce the effective floor law.
        var vendorPrice = it.VendorPrice;
        var verdict = LaneEvaluation.WriteAnchor(decision,
          (listing, crossQuality) => UndercutWrite.Apply(
            listing, isOwnListing: false, crossQuality, s.Settings.Undercut, s.Reads.Dice),
          () => s.Settings.Floor(vendorPrice));

        if (verdict.Outcome == AnchorOutcome.HeldThinHistory)
        {
          // The player ordered this reprice (triage bypass); with no lane to consult his
          // call rides the first-pass anchor. Bypass beats the hold, not the lane.
          if (!it.BypassPriceGuards)
          {
            // No lane anywhere - never act on a guess wearing numbers. The own-sales
            // fallback below may still price a fully SILENT market; otherwise the item
            // holds and flags.
            it.FinalPrice = null;
            it.Result = PricingResult.LaneHeld;
          }
        }
        else if (verdict.Outcome == AnchorOutcome.BelowFloor)
        {
          it.FinalPrice = null;
          it.RejectedPrice = verdict.Price; // the operand that lost - narration renders THIS, not the board read
          it.Result = PricingResult.BelowFloor;
        }
        else if (verdict.Outcome == AnchorOutcome.Written)
        {
          it.FinalPrice = verdict.Price;
          it.Result = PricingResult.Pending;
        }
      }
    }

    // Own-sales fallback: when no listings and no usable history exist, price from the
    // player's own last sale (gated by StalePriceDays, never undercut). A lane hold with
    // competitor listings present never falls back to own sales.
    if (it != null
        && it.ItemId != 0
        // A refused cached post read no board, so never fall back to own sales as if the board were empty.
        && !cachedRefused
        && !it.MbTimedOut
        && it.Result != PricingResult.BelowFloor
        && (it.Result != PricingResult.LaneHeld || laneForeignCount == 0)
        && (it.FinalPrice == null || it.FinalPrice <= 0))
    {
      if (s.Reads.OwnLastSale(it.ItemId, it.IsHq) is (int salePrice, long saleTs) && salePrice > 0)
      {
        var ageDays = Durations.WholeDays(s.Clock.UnixSeconds() - saleTs);
        if (s.Settings.StalePriceDays <= 0 || ageDays <= s.Settings.StalePriceDays)
        {
          if (s.Settings.Floor(it.VendorPrice).Refuses(salePrice))
          {
            it.FinalPrice = null;
            it.RejectedPrice = salePrice;
            it.Result = PricingResult.BelowFloor;
          }
          else
          {
            it.FinalPrice = salePrice;
            it.Result = PricingResult.Pending;
            effects.Add(new ChatPrint(ChatVoice.OwnSalesFallback(s.RawName, salePrice, ageDays)));
          }
        }
      }
    }

    // FinalPrice is authoritative: missing/held passes leave it null so we fail closed.
    var newPrice = it?.FinalPrice;
    var priced = ItemLanding.Of(it);

    // Recon runs full lane evaluation for pinch-grade evidence, then banks the guarded ask
    // and cancels the sell panel before Act can be reached, guaranteeing Recon never lists.
    if (s.Mode == RunMode.Recon)
    {
      Look(s, it, newPrice, effects);
      return new PricingVerdict(PassOutcome.Reconned, PanelClose.Cancel,
        cachedRefused, adoptedReceipt, priced, ItemLanding.Of(it), receipt, effects);
    }

    var (outcome, close) = Act(s, it, newPrice, effects, ridingCache);
    return new PricingVerdict(outcome, close,
      cachedRefused, adoptedReceipt, priced, ItemLanding.Of(it), receipt, effects);
  }

  /// <summary>
  /// Composes the relative decision receipt for this pricing pass. <c>ArmId</c> is set to
  /// <c>'recon'</c> for Recon passes and cleared when adopted by Hawk; outcome fields settle
  /// later on sale confirmation or eviction, and prior receipt grading inputs accompany
  /// the write because grading executes right before insert.
  /// </summary>
  private static ReceiptWrite Receipt(
    PricingSnapshot s, PricingItem it, List<long> foreignAsks, IReadOnlyList<LaneSale> sales,
    IReadOnlyList<LaneSale> window, LaneModel? lane, double? velocity, LaneDecision decision, bool hqPricing)
  {
    // Spread reads the WINDOW, the same twenty sales lane_n counts - a spread measured
    // over sales that did not vote would describe a market this receipt did not price into.
    double spread = 0;
    long lo = long.MaxValue, hi = 0;
    foreach (var sale in window)
    {
      if (sale.UnitPrice < lo) lo = sale.UnitPrice;
      if (sale.UnitPrice > hi) hi = sale.UnitPrice;
    }
    if (window.Count > 1 && lane != null && lane.Median > 0)
      spread = (hi - lo) / lane.Median;

    long decidedPrice = decision.Anchor ?? it.CurrentListingPrice ?? 0;

    var coords = DecisionReceipts.Compute(new DecisionReceipts.ReceiptInputs(
      DecidedPrice: decidedPrice,
      LaneMedian: lane?.Median ?? 0,
      LaneSampleCount: lane?.SampleCount ?? 0,
      LaneWeightedAgeDays: lane?.WeightedAgeDays ?? 0,
      LaneSpread: spread,
      BoardDepth: foreignAsks.Count,
      VelocityPerDay: velocity,
      Quantity: it.Quantity,
      LaneStackNorm: null, // lane sale quantity not surfaced yet - column rides for later
      BandLow: lane?.BandLow ?? 0,
      BandHigh: lane?.BandHigh ?? 0,
      // Stepped-over low-ball count is the 0-based insertion index; null when held.
      QueuePosition: decision.Outcome == LaneOutcome.HeldThinHistory
        ? null : decision.CraziesSkipped,
      ClusterSize: decision.ClusterSize,
      // 1-based seat after applying the write; null when nothing was written (seat 0).
      SeatAtWrite: decision.Census.Seat > 0 ? decision.Census.Seat : null,
      // Total listings reported by the game; depth < total indicates a censored board read.
      BoardTotal: s.BoardTotal,
      // Gil spans for the stepped-over prefix and target cluster.
      CrasherFloor: decision.CrasherFloor,
      CrasherCeiling: decision.CrasherCeiling,
      ClusterFloor: decision.ClusterFloor,
      ClusterCeiling: decision.ClusterCeiling,
      // Competitor count behind the stepped-over prefix; null when no prefix was stepped.
      CrowdBehind: decision.CrowdBehind > 0 ? decision.CrowdBehind : null));

    var settles = new List<ReceiptGrading.Settle>();
    foreach (var sale in sales)
      if (sale.IsHq == hqPricing) settles.Add(new ReceiptGrading.Settle(sale.UnitPrice, sale.Timestamp));

    return new ReceiptWrite(
      it.ItemId, it.IsHq, it.RetainerName,
      // Mark unposted Recon receipts as 'recon' until Hawk adoption clears the mark.
      ArmId: s.Mode == RunMode.Recon ? "recon" : null,
      coords, decision.Outcome.ToString(), decision.Evidence, decidedPrice,
      // Capture active undercut/guard knobs alongside the decision for offline analysis.
      UndercutPosture: UndercutPosture.Compose(
        s.Settings.UndercutMode,
        s.Settings.UndercutAmount,
        s.Settings.UndercutSelf,
        s.Settings.EnableMaxPriceIncreaseCap,
        s.Settings.MaxPriceIncreasePercentage,
        s.Settings.UpwardRepriceMultiplier),
      settles, foreignAsks);
  }

  /// <summary>
  /// RECON'S ONLY WRITE: the spine's answer, banked for the act half to spend. No price
  /// is applied, no listing posted, no standing book entry made - recon changed nothing
  /// about the world except what we know about it.
  ///
  /// <para><b>Banked only when there is a decision to bank.</b> A null lane means the
  /// spine never ran for this item - the per-run price cache short-circuited it, or
  /// identity never resolved - and banking "no answer" as a fresh row would be the worst
  /// of both doors: recon would skip the item for the next 24 hours and the act half
  /// would find a row with nothing to post from. Writing nothing leaves the item stale,
  /// which is the honest state and the one that self-corrects.</para>
  ///
  /// <para><paramref name="decidedPrice"/> is the item's FinalPrice - the guarded ask,
  /// after the undercut step, the floor and the minimum - not the raw lane anchor. That
  /// is what a listing pass would actually have written, and therefore the only number
  /// the act half can honestly post from cache. Null is a real answer: the spine held.</para>
  /// </summary>
  private static void Look(PricingSnapshot s, PricingItem? it, int? decidedPrice, List<PassEffect> effects)
  {
    if (it == null || it.ItemId == 0) return;

    // A hold still raises its flag - see LaneHeldFlag for why the self-heal round makes
    // this mandatory rather than merely tidy.
    if (it.Result == PricingResult.LaneHeld && LaneHeldFlag(s, it, PricingVoice.HeldEvidence(it)) is { } flag)
      effects.Add(flag);

    if (it.Lane is not { } decision)
    {
      if (it.MbTimedOut)
      {
        effects.Add(RunLogRow.Of(ItemOutcome.Reconned, PricingVoice.VoiceName(it, s.CleanName),
          RunLogVoice.Recon(null, default, RunLogVoice.Reasons.BoardSilent, PricingVoice.HeldEvidence(it))));
      }
      else
      {
        // No spine ran (price-cache hit, or unresolved identity). Say so plainly and leave
        // the item stale rather than banking an answer nobody computed.
        effects.Add(new PluginLogLine(PassLogLevel.Debug,
          $"[Recon] {s.CleanName}: no lane decision this pass - nothing banked, stays stale"));
      }
      it.Result = PricingResult.Reconned;
      return;
    }

    // A guard rejection (below floor) is a real verdict about the price, and the price
    // it rejected is not one we would ever post - so the cache banks a HOLD.
    var held = decidedPrice is not int price || price <= 0;

    // Use guard outcome names when a guard rejected the price so the cache does not
    // record a below-floor item as priced; LaneHeld retains the lane's own outcome.
    var outcome = held && it.Result is PricingResult.BelowFloor
        or PricingResult.CapBlocked
      ? it.Result.ToString()
      : decision.Outcome.ToString();

    effects.Add(new LookBank(
      it.ItemId, it.IsHq, held ? null : decidedPrice, outcome, decision.Evidence,
      s.RoundRunId, s.Clock.UnixSeconds()));

    // Recon writes no listings, so log the projected price and hypothetical board seat.
    effects.Add(RunLogRow.Of(ItemOutcome.Reconned, PricingVoice.VoiceName(it, s.CleanName),
      RunLogVoice.Recon(held ? null : decidedPrice, decision.Census,
        PricingVoice.ReconHoldReason(it, decision, s.Settings.Floor(it.VendorPrice)),
        decision.Evidence)));

    it.Result = PricingResult.Reconned;
  }

  /// <summary>
  /// THE ACT: what the panel gets, given the price the pricing half landed on. The
  /// valid-price path writes (the hawk posts; the pinch writes, clamps a capped raise,
  /// or keeps an equal ask); the error path routes the refusal (a lane hold, the floor,
  /// no data). Confirm = an ask was written or kept; cancel = nothing lists.
  /// </summary>
  private static (PassOutcome Outcome, PanelClose Close) Act(
    PricingSnapshot s, PricingItem? it, int? newPrice, List<PassEffect> effects, bool ridingCache)
  {
    var clean = s.CleanName;

    // --- Valid price path ---
    if (newPrice.HasValue && newPrice > 0)
    {
      if (s.Mode is RunMode.Hawk or null)
      {
        effects.Add(new PluginLogLine(PassLogLevel.Debug, "Setting new listing price"));
        effects.Add(new AskWrite(newPrice.Value));
        // Skip chat price-change narration when no prior standing listing price exists.
        var cut = it?.CurrentListingPrice is int oldAsk && oldAsk > 0
          ? ((float)newPrice.Value - oldAsk) / oldAsk * 100f
          : 0f;
        Chat(effects, ChatVoice.PriceUpdate(s.RawName, it?.CurrentListingPrice, newPrice.Value, cut));
        if (s.Mode == RunMode.Hawk)
          effects.Add(new CounterBump(PassCounter.Adjusted));
        if (it != null) it.Result = PricingResult.Listed;
        if (s.Mode == RunMode.Hawk)
        {
          var emitted = LaneOutcomeRow(effects, it, clean);
          if (!ridingCache && !emitted)
            effects.Add(RunLogRow.Of(ItemOutcome.Listed, PricingVoice.VoiceName(it, clean),
              RunLogVoice.Priced(null, newPrice.Value, it?.Lane?.Census ?? default,
                it?.Lane?.CraziesSkipped ?? 0, it?.Lane?.CrasherFloor, it?.Lane?.CrasherCeiling, it?.Lane?.Evidence)));
        }
        // A genuinely silent market holds instead of listing at an unguarded anchor.
        return (PassOutcome.Listed, PanelClose.Confirm);
      }

      // Raise cap governs standing Pinch upward steps against this retainer's current listing price.
      var oldPrice = it?.CurrentListingPrice ?? s.PanelAsk;
      var cutPercentage = oldPrice > 0 ? ((float)newPrice.Value - oldPrice) / oldPrice * 100f : 0f;

      if (s.Mode == RunMode.Pinch && s.Settings.EnableMaxPriceIncreaseCap
          && cutPercentage > s.Settings.MaxPriceIncreasePercentage
          && it?.BypassPriceGuards != true)
      {
        // Clamp-and-climb: step upward by at most MaxPriceIncreasePercentage per pinch
        // so crushed listings recover over successive runs without exceeding the cap.
        var cappedPrice = (int)Math.Max(
          oldPrice + 1,
          Math.Floor(oldPrice * (1.0 + s.Settings.MaxPriceIncreasePercentage / 100.0)));
        // Key the per-run cache on RawName (distinct per HQ marker) and store the uncapped
        // lane target newPrice rather than cappedPrice, isolating retainers so one retainer's
        // clamped step never poisons another retainer's raise-cap evaluation.
        effects.Add(new PriceCacheEntry(s.RawName, newPrice));
        effects.Add(new AskWrite(cappedPrice));
        Chat(effects, ChatVoice.PriceUpdate(s.RawName, oldPrice, cappedPrice, s.Settings.MaxPriceIncreasePercentage));
        effects.Add(new CounterBump(PassCounter.Adjusted));
        // Emit RepriceCapped rather than Skipped because a valid stepped ask was written.
        effects.Add(RunLogRow.Of(ItemOutcome.RepriceCapped, PricingVoice.VoiceName(it, clean),
          RunLogVoice.RepriceCapped(oldPrice, cappedPrice, newPrice.Value,
            it?.Lane?.Census ?? default, it?.Lane?.Evidence)));
        if (it != null)
        {
          it.Result = PricingResult.Applied;
          it.PriceChangePercent = s.Settings.MaxPriceIncreasePercentage;
          it.RejectedPrice = newPrice.Value; // the full proposal the cap deferred
        }
        return (PassOutcome.Capped, PanelClose.Confirm);
      }

      effects.Add(new PluginLogLine(PassLogLevel.Debug, "Setting new price"));
      // Keyed by RawName (HQ-distinct); caches the uncapped lane target for subsequent retainers in this run.
      effects.Add(new PriceCacheEntry(s.RawName, newPrice));
      effects.Add(new AskWrite(newPrice.Value));
      Chat(effects, ChatVoice.PriceUpdate(s.RawName, oldPrice, newPrice.Value, cutPercentage));
      // A kept ask counts under Held rather than Adjusted to match the run log verb.
      var kept = newPrice.Value == oldPrice;
      if (kept)
      {
        effects.Add(new CounterBump(PassCounter.Held));
        // Test held first-seat asks for crasher-seat triage flagging against the reachable line.
        if (CrasherSeatFlag(s, it, oldPrice) is { } crasher)
          effects.Add(crasher);
      }
      else effects.Add(new CounterBump(PassCounter.Adjusted));
      if (it != null) it.Result = PricingResult.Applied;
      LaneOutcomeRow(effects, it, clean);
      return (kept ? PassOutcome.Kept : PassOutcome.Repriced, PanelClose.Confirm);
    }

    // --- Error path: no valid price ---
    var result = it?.Result ?? PricingResult.NoData;

    switch (result)
    {
      case PricingResult.LaneHeld:
      {
        // "Held (thin history)" - verdicts unify, execution stays local: keep the price
        // and flag at the pinch, don't auto-price in a Hawk run. A genuine MB no-response
        // reads identically to thin history here; MbTimedOut distinguishes it so the flag
        // says "didn't respond" instead of "too thin".
        var evidence = PricingVoice.HeldEvidence(it);
        var heldReason = PricingVoice.HeldReason(it);
        effects.Add(RunLogRow.Of(ItemOutcome.LaneHeld, PricingVoice.VoiceName(it, clean),
          RunLogVoice.Skip(it?.CurrentListingPrice, heldReason,
            it?.Lane?.Census ?? default, evidence)));
        effects.Add(new ChatPrint(ChatVoice.LaneHeld(s.RawName, heldReason)));
        if (s.Mode is not null && LaneHeldFlag(s, it, evidence) is { } flag)
          effects.Add(flag);
        // Pinch: confirm keeps the old price (no-op). Hawk and Post'n'Pinch: cancel - never list
        // or confirm a pre-filled 1-gil price at an unguarded anchor.
        return (PassOutcome.LaneHeld, s.Mode == RunMode.Pinch ? PanelClose.Confirm : PanelClose.Cancel);
      }

      case PricingResult.BelowFloor:
        // Doman Enclave yields 2x vendor counter price, so auto-vendor-sell is disallowed
        // when DomanEnclave floor mode is active regardless of the toggle state.
        if (s.Mode == RunMode.Hawk && s.Settings.AutoVendorSellOnPriceCheckFail
            && s.Settings.PriceFloorMode != PriceFloorMode.DomanEnclave
            && it is { VendorPrice: > 0 })
        {
          // Capture the failing verdict before overwriting Result so vendor logging preserves the cause.
          if (it != null)
          {
            it.VendorFallbackFrom = result;
            it.Result = PricingResult.VendorSell;
          }
          effects.Add(new PluginLogLine(PassLogLevel.Debug, "[HawkRun] Price check failed — will vendor-sell"));
          return (PassOutcome.VendorSell, PanelClose.Cancel);
        }

        {
          // Render the rejected lane/own-sale candidate (RejectedPrice) rather than MbPrice
          // when present, since raw board prices can sit well above a rejected lane ask.
          var floor = s.Settings.Floor(it?.VendorPrice);
          var honestAsk = (long)(it?.RejectedPrice ?? it?.MbPrice ?? 0);
          effects.Add(new ChatPrint(ChatVoice.BelowFloor(s.RawName, floor, honestAsk)));
          effects.Add(RunLogRow.Of(ItemOutcome.Skipped, PricingVoice.VoiceName(it, clean),
            RunLogVoice.Skip(it?.CurrentListingPrice,
              RunLogVoice.Reasons.BelowFloor(floor, honestAsk),
              it?.Lane?.Census ?? default, it?.Lane?.Evidence)));
          return (PassOutcome.BelowFloor, PanelClose.Cancel);
        }

      default:
        effects.Add(new PluginLogLine(PassLogLevel.Warning, "SetNewPrice: No price to set"));
        effects.Add(new ChatPrint(ChatVoice.NoPriceToSet(s.RawName, clean)));
        effects.Add(RunLogRow.Of(ItemOutcome.NoData, PricingVoice.VoiceName(it, clean),
          RunLogVoice.Skip(it?.CurrentListingPrice, RunLogVoice.Reasons.NoBoardData)));
        if (it != null) it.Result = PricingResult.NoData;
        return (PassOutcome.NoData, PanelClose.Cancel);
    }
  }

  /// <summary>The foreign rows' asks, in board order. Our own listing is the thing being repriced, never the queue.</summary>
  private static List<long> ForeignAsks(List<LaneListing> board)
    => board.Where(l => !l.IsOwn).Select(l => l.UnitPrice).ToList();

  /// <summary>A chat line when there is one to say.</summary>
  private static void Chat(List<PassEffect> effects, ChatLine? line)
  {
    if (line is { } said)
      effects.Add(new ChatPrint(said));
  }

  /// <summary>The composed lane-outcome row, if the outcome has anything to say (<see cref="PricingVoice.LaneOutcomeEntry"/>).</summary>
  private static bool LaneOutcomeRow(List<PassEffect> effects, PricingItem? it, string cleanName)
  {
    if (PricingVoice.LaneOutcomeEntry(it, cleanName) is not { } row)
      return false;
    effects.Add(RunLogRow.Of(row.Outcome, row.Name, row.Voice));
    return true;
  }

  /// <summary>
  /// The lane_held triage flag for a held item, or null with no item to flag.
  ///
  /// <para>THIS IS NOT OPTIONAL FOR RECON, and the reason is structural.
  /// <c>PricingPassEnding</c> runs the self-heal round for every item that was really
  /// evaluated: any open flag whose rule did NOT re-fire this pass has resolved, so it
  /// closes. Recon evaluates in full, so the self-heal fires - and a recon that held an
  /// item without recording that the rule fired would CLOSE the very flag it just
  /// re-earned. The raise and the heal are two halves of one mechanism; a pass may skip
  /// both or run both, never one.</para>
  ///
  /// <para>Scope tags the container the flag points at, for the zombie round: a pinch
  /// holds an item in the retainer's sell LISTINGS (board); a hawk run - and recon,
  /// which walks the same bags - holds an unlisted item in the sell INVENTORY. Only a
  /// run that walks the matching container may later close it as item_gone.</para>
  /// </summary>
  private static FlagRaise? LaneHeldFlag(PricingSnapshot s, PricingItem? it, string evidence)
  {
    if (it == null || it.ItemId == 0) return null;

    return new FlagRaise("lane_held", it.ItemId, it.IsHq, it.RetainerName, it.SlotIndex,
      // Flag detail displays directly in triage UI rows alongside the numeric evidence.
      it.MbTimedOut
        ? $"Held (board didn't answer) - {evidence}"
        : $"Held (not enough sales) - {evidence}",
      it.CurrentListingPrice ?? 0, 0,
      it.LaneEvidence, s.Settings.LaneMinHistorySamples,
      s.Mode is RunMode.Hawk or RunMode.Recon
        ? StandingMemory.ScopeTag(StandingMemory.FlagScope.Inventory)
        : StandingMemory.ScopeTag(StandingMemory.FlagScope.Board));
  }

  /// <summary>
  /// Raises a <c>crasher_seat</c> triage flag when a held Pinch ask sits crasher-far below
  /// the reachable competitor cluster, or returns null otherwise. Raised into the item's
  /// active set so pass-end self-heal keeps it open until the gap resolves.
  /// </summary>
  private static FlagRaise? CrasherSeatFlag(PricingSnapshot s, PricingItem? it, long heldAsk)
  {
    if (it == null || it.ItemId == 0) return null;
    if (it.Lane is not { } lane) return null;
    if (!LanePricing.HeldAskReadsAsCrasher(heldAsk, lane.Census)) return null;

    var floor = lane.Census.CompetitorFloor ?? 0;
    var gapPct = heldAsk > 0 ? (int)Math.Round((floor - (double)heldAsk) / heldAsk * 100) : 0;
    return new FlagRaise("crasher_seat", it.ItemId, it.IsHq, it.RetainerName, it.SlotIndex,
      $"You read as the crasher here - your {heldAsk:N0} stands alone, and the "
        + $"{lane.Census.Competitors} real seller{(lane.Census.Competitors == 1 ? "" : "s")} "
        + $"behind you start {gapPct}% higher at {floor:N0}. A lone lowball puts no "
        + "pressure on them, and a buyer takes your discount first. Raise?",
      (int)heldAsk, (int)floor,
      it.LaneEvidence, s.Settings.LaneMinHistorySamples,
      StandingMemory.ScopeTag(StandingMemory.FlagScope.Board));
  }
}
