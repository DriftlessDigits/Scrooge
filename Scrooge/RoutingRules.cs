using System;

namespace Scrooge;

/// <summary>
/// One of the five exits an item can route to, plus Hold for protected items.
/// Review is not an exit - it's a verdict state (see RoutingVerdict.IsReview).
/// </summary>
internal enum RoutingExit
{
  /// <summary>Earns real gil on the market board - Hawk run lists it.</summary>
  List,
  /// <summary>Worthless everywhere else - NPC vendor.</summary>
  Vendor,
  /// <summary>Player-marked never-touch. Observed, untouched.</summary>
  Ban,
  /// <summary>Skillup value or yields beat the alternatives - melt it.</summary>
  Desynth,
  /// <summary>GC Expert Delivery - seals beat gil, or venture stock demands it.</summary>
  Gc,
  /// <summary>Protected (gearset / spiritbond / materia) - never auto-routed.</summary>
  Hold,
}

/// <summary>
/// Provenance of a melt score so score cells, tooltips, and receipts distinguish
/// own-ledger measurements, ilvl-band estimates, and skillup overrides without
/// reparsing reason prose.
/// </summary>
internal enum MeltGrade
{
  /// <summary>No melt number at all.</summary>
  None,
  /// <summary>Own-ledger desynths of THIS item. Evidence.</summary>
  Measured,
  /// <summary>The ilvl band's average. A reasonable expectation, not a measurement of this item.</summary>
  Prior,
  /// <summary>The player's own skill-up knob. Not gil from mats at all.</summary>
  Skillup,
}

/// <summary>
/// The four gil-equivalent scores on the table at decision time for counterfactual
/// receipt analysis. Null means that exit had no evidence when the call was made.
/// List carries the pricing spine's write exactly as weighed by the router.
///
/// <para><see cref="MeltGrade"/> identifies how the melt score was derived so UI
/// cells and receipts tell measurements apart from estimates or skillup knobs.</para>
/// </summary>
internal readonly record struct RoutingScores(long? List, long? Gc, long? Melt, long? Vendor,
  MeltGrade MeltGrade = MeltGrade.None);

/// <summary>
/// The rules engine's answer for one item. The reason string explains the call
/// for Review; when two exits score too close to call, IsReview is set and both
/// reasons are carried. Scores rides along for the receipt (null on pre-value
/// early exits: ban / protected / always-vendor).
///
/// IsExcluded marks items with zero viable exits so the Ledger omits them rather
/// than routing them. Exit is set to Hold so anything bypassing the filter fails
/// safe rather than acting.
/// </summary>
internal readonly record struct RoutingVerdict(
  RoutingExit Exit,
  string Reason,
  bool IsReview = false,
  RoutingExit? RunnerUp = null,
  string RunnerUpReason = "",
  RoutingScores? Scores = null,
  bool IsExcluded = false,
  // True only when two exits tie within the review band. False for non-tie Review
  // referrals (thin melt lead, thin-evidence List write, no-evidence shrugs) so
  // Review only narrates genuine close calls as ties.
  bool BandTie = false);

/// <summary>
/// The routing brain's decision core. Deterministic rules over pre-gathered
/// evidence (RoutingItemInputs) and a batch-snapshotted config - same inputs,
/// same pile, every time. Pure functions: no game reads, no storage, no
/// statics - unit-testable without FFXIV (see Scrooge.Tests).
///
/// Rule order (first match wins): ban, protection, always-vendor flags;
/// then value rules - the pricing spine write as the List score, desynth
/// skillup, GC seals, melt-for-gil, vendor fallback. Ambiguous cases land in Review.
/// </summary>
internal static class RoutingRules
{
  /// <summary>
  /// Rule 7's "meaningfully": melt must beat vendor by this factor before
  /// desynth-for-gil wins. A melt value barely above vendor isn't worth the
  /// attempt time; between 1x and this factor the call goes to Review.
  /// </summary>
  private const double MeltOverVendorFactor = 1.5;

  /// <summary>
  /// Velocity window, in days, used to describe movement on unpriced items:
  /// a rate at or above 1 unit per window is narrated as moving. Both branches
  /// still return a List referral and differ only in explanation text.
  /// </summary>
  private const int MarketVelocityWindowDays = 10;

  /// <summary>
  /// Universalis's home-world velocity (units/day) at or above this rate means a
  /// unit moves inside <see cref="MarketVelocityWindowDays"/>.
  /// </summary>
  private const double MarketVelocityFloor = 1.0 / MarketVelocityWindowDays;

  /// <summary>
  /// The zero-exit determination: an item every router exit is closed for. All
  /// four exits, expressed as the existing evidence signals - never new
  /// eligibility logic:
  ///   List   - <see cref="RoutingItemInputs.IsMarketable"/> (has a market category)
  ///   Melt   - <see cref="RoutingItemInputs.IsDesynthable"/> (sheet Desynth != 0),
  ///            or any melt evidence / skillup eligibility (which only exist for a
  ///            desynthable item, OR'd in so a melt-carrying item is never a dead end)
  ///   Gc     - <see cref="RoutingItemInputs.SealValue"/> (GcSeals.For, which itself
  ///            returns null when PriceLow == 0 - the "too new" gate)
  ///   Vendor - <see cref="RoutingItemInputs.VendorPrice"/> &gt; 0 (PriceLow)
  /// When every one is closed there is no gil/seal/list destination the item can
  /// reach, so it is no decision at all. Pure - same inputs, same answer; it is
  /// recomputed from the sheet on every scan, so re-inclusion is automatic once
  /// SE flips any signal.
  /// </summary>
  internal static bool HasNoViableExit(RoutingItemInputs item)
  {
    var meltExit = item.IsDesynthable
      || item.MeltValuePerAttempt is not null
      || item.DesynthSkillupEligible;
    return !item.IsMarketable
      && !meltExit
      && item.SealValue is null
      && item.VendorPrice <= 0;
  }

  /// <summary>
  /// THE batch's seal rate - one derivation, so scoring and the receipts can never
  /// disagree about what a turn-in was actually worth.
  ///
  /// <para>It exists as its own method because the receipt writer needs the SAME
  /// answer <see cref="Evaluate"/> scored with, including the stock normalization
  /// (a non-positive token read is "unknown", not "zero"). Re-deriving it at the
  /// insert site would be two numbers that agree until the day one of them
  /// changes - and the whole point of <see cref="SealRunway"/> is that a
  /// discounted score must never narrate, or persist, as a full-rate one.</para>
  /// </summary>
  internal static SealRate SealRateFor(RoutingBatch batch)
    => SealRunway.Effective(
      batch.SealToGilRate,
      batch.VentureStock is int s && s > 0 ? s : null,
      batch.Rules.SealCurveFullBelow,
      batch.Rules.SealCurveZeroAbove);

  internal static RoutingVerdict Evaluate(RoutingItemInputs item, RoutingBatch batch)
  {
    // --- Flag rules: the player already decided these ---

    if (item.IsBanned)
      return new(RoutingExit.Ban, "On your ban list.");

    if (item.IsProtected)
      return new(RoutingExit.Hold, item.ProtectionReason.Length > 0
        ? $"Protected: {item.ProtectionReason}."
        : "Protected.");

    if (item.IsAlwaysVendor)
      return new(RoutingExit.Vendor, "Always-vendor flag.");

    // --- No viable exit: not a decision, so not in the Ledger at all ---
    // Gear that cannot be listed, melted, turned in, or vendored has no exit to weigh;
    // the materializer filters on IsExcluded so it never joins a pile, bulk count, or
    // receipt. Runs after player-flag rules (explicit ban / protection / always-vendor
    // stay visible) and recomputes from sheet flags each scan so patch updates unlock
    // items automatically.
    if (HasNoViableExit(item))
      return new(RoutingExit.Hold,
        "No viable exit (untradable, not desynthable, no seals, no vendor value) — nothing to decide. Ignored until the game gives it a sale value.",
        IsExcluded: true);

    // Tilt only acts on a positive token read; null (read failed) and 0 (ambiguous)
    // disable devaluing so missing evidence never tilts. Seal value scales smoothly
    // across the full stock range via the S-curve in SealRunway.
    var cfg = batch.Rules;
    var stock = batch.VentureStock is int s && s > 0 ? s : (int?)null;

    // --- Value rules: gil-equivalent scores from local evidence ---

    // Seal S-curve: seal value scales smoothly with venture token stock from full
    // below FullBelow to zero above ZeroAbove via SealRunway so rate and narration stay paired.
    var seal = SealRateFor(batch);
    var sealRate = seal.EffectiveRate;
    // Placeholder rate is an unmeasured fallback; reason text tags it until venture returns measure one.
    var rateTag = batch.SealRateEmpirical ? "" : ", rough";
    var gcScore = item.SealValue is int seals ? (long)Math.Round(seals * sealRate) : (long?)null;
    var gcReason = item.SealValue is int gs
      ? $"Turn in: {gs:N0} seals (~{gcScore:N0} gil at {sealRate:0.##} gil/seal{rateTag}).{seal.Narration}"
      : "";

    // Non-equipment desynthables (fish, furnishings) melt only for skillups;
    // without skillup eligibility, measured yield is ignored.
    var skillupIsTheOnlyMeltCase = !item.IsEquipment && !item.DesynthSkillupEligible;

    var meltScore = skillupIsTheOnlyMeltCase ? null : item.MeltValuePerAttempt;
    var meltGrade = meltScore is null ? MeltGrade.None : MeltGrade.Measured;
    var meltReason = meltScore is long mv ? $"Desynth: yields ~{mv:N0} gil/attempt from your ledger." : "";

    // Ilvl-banded melt prior: fills null measured yield for desynthable equipment so
    // unmelted gear still competes fairly against turn-in, superseded whenever item
    // history exists. Reason text states the band and sample count explicitly so an
    // estimate is never mistaken for a direct item measurement. Equipment only.
    if (meltScore is null && item.IsEquipment && item.IsDesynthable && item.MeltBandPrior is { } prior)
    {
      meltScore = prior.ValuePerAttempt;
      meltGrade = MeltGrade.Prior;
      var reach = prior.Widened ? " widened" : "";
      meltReason = prior.IsBuiltIn
        ? $"Desynth: ~{prior.ValuePerAttempt:N0} gil expected (Estimated for {prior.BandLabel} gear - your own desynths replace this)."
        : $"Desynth: ~{prior.ValuePerAttempt:N0} gil expected ({prior.BandLabel}{reach} band average over {prior.Attempts:N0} desynths of {prior.SourceItems:N0} items - no history for this one).";
    }

    // Skillup pricing: skillup-eligible items score at least the configured skillup gil
    // worth and compete inside ordinary value scoring so very high sale values can still
    // outbid a skillup and borderline differences land in Review.
    if (item.DesynthSkillupEligible)
    {
      long worth = item.DesynthColor == DesynthSkillupColor.Red
        ? cfg.SkillupWorthRed : cfg.SkillupWorthYellow;
      if (worth > (meltScore ?? 0))
      {
        meltScore = worth;
        // Override yields with skillup value and mark grade accordingly.
        meltGrade = MeltGrade.Skillup;
        meltReason = $"Skillup: {item.DesynthColor?.ToString().ToLowerInvariant()} desynth at ilvl {item.Ilvl} — worth {worth:N0} gil to you (skillups are scarce).";
        // Outbid clause is appended below once the List operand is resolved.
      }
    }

    var vendorScore = item.VendorPrice > 0 ? (long)item.VendorPrice : (long?)null;
    var vendorReason = vendorScore is long vv ? $"Vendor: {vv:N0} gil." : "";

    // Price floor check matching pinch pricing: asks that cannot clear the effective
    // floor forfeit List so remaining exits compete without clamping prices upward.
    var floor = PriceFloor.Effective(cfg.FloorMode, item.VendorPrice, cfg.MinimumListingPrice);

    // The List operand is the pricing spine write from banked board evidence,
    // matching Review's List cell. A spine hold leaves List unscored.
    var write = item.Write;
    long? listScore = write?.Ask;
    var listReason = write?.Reason() ?? "";

    // THE WITNESS IS THE ASIDE. Your own last sale rides under the operand as
    // the one receipt the plugin holds in your name - never as the number.
    if (listScore is not null && item.LastSale is { } witness)
      listReason += item.LastSaleAgeDays is int witnessAge
        ? $" You last sold one at {MoneyText.Gil(witness.Price)}, {Durations.DayAge(witnessAge)}."
        : $" You last sold one at {MoneyText.Gil(witness.Price)}.";

    // Every verdict from here down carries the four scores as weighed - the
    // receipt's alternatives.
    RoutingVerdict Scored(RoutingVerdict v)
      => v with { Scores = new RoutingScores(listScore, gcScore, meltScore, vendorScore, meltGrade) };

    var floorForfeitsList = listScore is long ask && floor.Refuses(ask);

    if (floorForfeitsList)
    {
      // The List exit simply produces no score; the others compete normally.
      listScore = null;
      listReason = "";

      // Under Doman Enclave floor, forfeiting List closes vendor as well because
      // the Enclave pays twice vendor; remaining exits compete or the item holds in bags.
      if (cfg.FloorMode == PriceFloorMode.DomanEnclave)
      {
        vendorScore = null;
        vendorReason = "";
      }
    }

    // Quote the outbid List write only when List stayed scored and skillup exceeded it.
    if (meltGrade == MeltGrade.Skillup && meltScore is long meltWorth
        && listScore is long seated && meltWorth > seated)
      meltReason += $" Outbids what you'd write, {seated:N0}.";

    // List winner check: List wins outright when the write beats every scored exit.
    if (listScore is long list
        && list >= (meltScore ?? 0) && list >= (gcScore ?? 0) && list >= (vendorScore ?? 0))
    {
      // A List win carrying a spine doubt branch routes to Review with the runner-up
      // so the player makes the final call.
      if (write!.Doubt != DoubtBranch.None)
      {
        var best = BestOf((RoutingExit.Desynth, meltScore, meltReason),
                          (RoutingExit.Gc, gcScore, gcReason),
                          (RoutingExit.Vendor, vendorScore, vendorReason));
        return Scored(new(RoutingExit.List,
          $"{listReason} On thin ice - {ListWrite.DoubtClause(write.Doubt)} - your call.",
          IsReview: true, RunnerUp: best.Exit, RunnerUpReason: best.Reason));
      }
      return Scored(Resolve(RoutingExit.List, list, listReason,
        BestOf((RoutingExit.Desynth, meltScore, meltReason),
               (RoutingExit.Gc, gcScore, gcReason),
               (RoutingExit.Vendor, vendorScore, vendorReason)),
        stock, cfg));
    }

    // GC turn-in: seals beat every gil exit, or low token stock scales seal value up.
    if (gcScore is long gc)
    {
      var bestGil = Math.Max(meltScore ?? 0, vendorScore ?? 0);
      // Exits compete strictly on score; low token stock scales seal value up via the
      // S-curve rather than overriding gil exits by a fixed threshold.
      if (gc > bestGil)
        return Scored(Resolve(RoutingExit.Gc, gc, gcReason,
          BestOf((RoutingExit.Desynth, meltScore, meltReason),
                 (RoutingExit.Vendor, vendorScore, vendorReason)),
          stock, cfg));
    }

    // Melt for gil: yields must beat vendor meaningfully. Missing vendor price defaults
    // to 0 so unvendorable gear with positive melt value retains a valid gil exit.
    if (meltScore is long melt && melt > 0)
    {
      var vendorFloor = vendorScore ?? 0;
      if (melt > vendorFloor * MeltOverVendorFactor)
        // List rides as a runner-up candidate: a sale just under a priced
        // skillup's worth reaches here, and the review band should see it.
        return Scored(Resolve(RoutingExit.Desynth, melt, meltReason,
          BestOf((RoutingExit.Vendor, vendorScore, vendorReason),
                 (RoutingExit.List, listScore, listReason)),
          stock, cfg));
      if (melt > vendorFloor)
        return Scored(new(RoutingExit.Desynth, meltReason, IsReview: true,
          RunnerUp: RoutingExit.Vendor,
          RunnerUpReason: $"{vendorReason} Desynth lead is thin — attempt time may not pay."));
    }

    // Enclave hold: List forfeited under Doman Enclave floor and neither melt nor GC won,
    // while vendor was closed deliberately so the item stays in bags for the Enclave.
    if (floorForfeitsList && cfg.FloorMode == PriceFloorMode.DomanEnclave)
    {
      // Enclave pays twice vendor (not floor.Floor, which may reflect MinimumListingPrice);
      // mention the player minimum when it is the binding constraint.
      var enclavePays = PriceFloor.For(PriceFloorMode.DomanEnclave, item.VendorPrice);
      var boundBy = floor.Binding == FloorBinding.PlayerMinimum
        ? $" Your {floor.Floor:N0} minimum kept it off the board."
        : "";
      return Scored(new(RoutingExit.Hold,
        $"Kept in bags for the Enclave - worth {enclavePays:N0} there vs {item.VendorPrice:N0} at a vendor.{boundBy}"));
    }

    // Evidence-only: gear with no spine write, melt score, or GC score avoids defaulting
    // straight to vendor when marketable; Universalis velocity enriches the Review reason.
    // Floor-forfeited and scored-but-outbid writes fall through to the vendor fallback instead.
    if ((item.IsEquipment || item.IsDesynthable) && listScore is null && !floorForfeitsList
        && meltScore is null && gcScore is null)
    {
      // Untradable gear with no melt or seal evidence has vendor as its only executable
      // exit (confident verdict rather than Review).
      if (!item.IsMarketable)
      {
        if (vendorScore is long uv)
          return Scored(new(RoutingExit.Vendor,
            $"Untradable, no desynth or seal evidence - vendor is the only exit: {uv:N0} gil."));
        // True zero-exit gear was excluded up top; reaching here means desynth is the sole exit.
        return Scored(new(RoutingExit.Desynth,
          "Untradable, no seal or vendor value - desynth is the only exit, but you've no yield history yet. Desynth one to learn what it gives, or hold it.",
          IsReview: true));
      }

      if (item.MarketVelocity is double marketV)
      {
        // Velocity measures movement, not price. Without a price witness (spine hold),
        // neither high nor zero local velocity can confidently route an item; lean List
        // in Review so the player decides.
        var moves = marketV >= MarketVelocityFloor;
        return Scored(new(RoutingExit.List,
          moves
            ? $"Moves here (~{marketV:0.##}/day on your world, Universalis) but you've never sold one — no price on record. List and let the Hawk run price it, or vendor if it's junk."
            : $"Doesn't move on your world (~{marketV:0.##}/day, Universalis), but it's DC-tradable — dead-world listings still sell to world-hoppers. List-and-forget, or vendor if you know it's junk.",
          IsReview: true,
          RunnerUp: RoutingExit.Vendor,
          RunnerUpReason: vendorReason.Length > 0 ? vendorReason : "Vendor if you know it's junk."));
      }
      return Scored(new(RoutingExit.List,
        "No local evidence for this gear — never sold or desynthed one. Check the MB if it looks valuable.",
        IsReview: true, RunnerUp: RoutingExit.Vendor, RunnerUpReason: vendorReason));
    }

    // Vendor fallback: nothing beat vendor. Include LastSale context when List lost or forfeited.
    if (vendorScore is long vendor)
    {
      // Distinguish a sale that competed and lost from one forfeited by the price floor.
      var soldNote = item.LastSale is { } ls
        ? floorForfeitsList
          ? $" Sold at {ls.Price:N0} once — under today's floor, so no legal listing exists."
          : $" Sold at {ls.Price:N0} once — no exit scored better than the counter."
        : "";
      return Scored(new(RoutingExit.Vendor, $"Vendor: {vendor:N0} gil — no better exit in evidence.{soldNote}"));
    }

    // Unvendorable, no evidence for anything else - fall back to Review.
    return Scored(new(RoutingExit.Vendor, "No viable exit known (can't even vendor it).",
      IsReview: true));
  }

  /// <summary>
  /// Finalizes a value-rule winner against its best-scoring alternative.
  /// Within the review band the verdict degrades to Review - unless venture
  /// stock is below <c>SealCurveFullBelow</c>, which tilts borderline GC ties
  /// to turn-in.
  /// </summary>
  private static RoutingVerdict Resolve(
    RoutingExit winner, long winnerScore, string winnerReason,
    (RoutingExit Exit, long? Score, string Reason) runnerUp,
    int? ventureStock, RoutingConfig cfg)
  {
    if (runnerUp.Score is not long rScore || rScore <= 0)
      return new(winner, winnerReason);

    var withinBand = winnerScore > 0
      && Math.Abs(winnerScore - rScore) <= winnerScore * cfg.RoutingReviewBandPct / 100.0;

    if (!withinBand)
      return new(winner, winnerReason);

    // Borderline + thin venture stock (below the S-curve full-value floor): tie-break goes to turn-in.
    var gcContender = winner == RoutingExit.Gc ? winner
      : runnerUp.Exit == RoutingExit.Gc ? runnerUp.Exit
      : (RoutingExit?)null;
    var tiltBelow = cfg.SealCurveFullBelow;
    if (gcContender is RoutingExit gcExit
        && ventureStock is int stock && stock < tiltBelow)
    {
      var (reason, other, otherReason) = gcExit == winner
        ? (winnerReason, runnerUp.Exit, runnerUp.Reason)
        : (runnerUp.Reason, winner, winnerReason);
      return new(RoutingExit.Gc,
        $"{reason} Borderline vs {other} - tilted to turn-in ({stock:N0} tokens < {tiltBelow:N0}).",
        RunnerUp: other, RunnerUpReason: otherReason);
    }

    // The band's own door - the ONE review that is genuinely a tie, and the only
    // verdict allowed to carry BandTie (the case page's "a dead heat" keys off it).
    return new(winner, winnerReason, IsReview: true,
      RunnerUp: runnerUp.Exit, RunnerUpReason: runnerUp.Reason, BandTie: true);
  }

  /// <summary>Highest-scoring alternative among candidates that have evidence.</summary>
  private static (RoutingExit Exit, long? Score, string Reason) BestOf(
    params (RoutingExit Exit, long? Score, string Reason)[] candidates)
  {
    (RoutingExit, long?, string) best = (RoutingExit.Vendor, null, "");
    foreach (var c in candidates)
      if (c.Score is long score && score > (best.Item2 ?? long.MinValue))
        best = c;
    return best;
  }
}
