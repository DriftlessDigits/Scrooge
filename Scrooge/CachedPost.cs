using System;

namespace Scrooge;

/// <summary>Which door the list stage's per-item chain walks through.</summary>
internal enum CachedPostRoute
{
  /// <summary>The banked decision rides: set the price, confirm, no board asked.</summary>
  PostCached,
  /// <summary>The classic full chain - delay, Compare Prices, the await ladder, the spine.</summary>
  FullChain,
}

/// <summary>
/// Per-item cached-post routing plan deciding whether the bell listing leg can reuse a
/// banked recon decision or must query the full market board chain.
/// </summary>
/// <remarks>
/// <para><see cref="Reason"/> records every refusal to spend a cached answer so the run log
/// explains why an item re-queried the board.</para>
/// <para><see cref="ItemId"/> and <see cref="IsHq"/> preserve the exact planned variant
/// because upstream slot checks compare item IDs only and must not apply an NQ plan to
/// an HQ sell panel.</para>
/// <para><see cref="ReceiptId"/> links the recon receipt for post-time true-up of
/// <c>decided_price</c> via <see cref="CachedPostTrueUp"/>.</para>
/// </remarks>
internal readonly record struct CachedPostPlan(
  CachedPostRoute Route, uint ItemId, bool IsHq, long Price, long BankedAt, string Reason,
  long? ReceiptId = null)
{
  /// <summary>True when the banked decision may be posted as-is.</summary>
  internal bool RidesCache => Route == CachedPostRoute.PostCached;

  /// <summary>Does this plan describe the item actually in the panel?</summary>
  internal bool Matches(uint itemId, bool isHq) => ItemId == itemId && IsHq == isHq;

  /// <summary>The classic chain, with the sentence that sent it there.</summary>
  internal static CachedPostPlan Chain(string reason)
    => new(CachedPostRoute.FullChain, 0, false, 0, 0, reason);

  /// <summary>
  /// The true-up this plan owes once the listing is real, or null when it owes none.
  /// A chained plan owes nothing (the spine will write its own receipt this pass),
  /// and a banked decision with no receipt behind it - recon's receipt write failed,
  /// or the row predates the column - owes nothing either, because there is no record
  /// to correct. See <see cref="CachedPostTrueUp"/>.
  /// </summary>
  internal long? TrueUp => RidesCache ? ReceiptId : null;
}

/// <summary>
/// Pre-resolved effective price floor checked at post time against current settings.
/// Re-evaluating the floor prevents stale recon decisions from posting prices below a
/// newly raised minimum listing price. Zero means no floor; kept Dalamud-free.
/// </summary>
internal readonly record struct PostGuards(long EffectiveFloor);

/// <summary>
/// Pure gate deciding whether a bell item reuses a banked recon decision or pays the full
/// Compare Prices board-read chain.
///
/// <para><b>Unified freshness rule.</b> Uses <see cref="ReconFreshness"/> verbatim so
/// recon's scan skip rule and the bell's post-from-cache rule share one cutoff.</para>
///
/// <para><b>Fail-safe to full chain.</b> Missing rows, stale rows, held rows with null
/// prices, and prices below the current floor all fall back to the full Compare Prices
/// chain so a cached post never posts blind.</para>
/// </summary>
internal static class CachedPostGate
{
  internal static CachedPostPlan Decide(
    DecisionCacheRow? row, long nowUnix, int freshHours, PostGuards guards)
  {
    if (row is not { } banked)
      return CachedPostPlan.Chain("nothing banked for this item");

    if (!ReconFreshness.IsFresh(banked.BankedAt, nowUnix, freshHours))
      return CachedPostPlan.Chain("the banked decision is stale");

    if (banked.DecidedPrice is not long price || price <= 0)
      return CachedPostPlan.Chain("bag scan banked a hold, not a price");

    // Pre-resolved effective floor (max of minimum and mode floor); reject banked prices below it.
    if (guards.EffectiveFloor > 0 && price < guards.EffectiveFloor)
      return CachedPostPlan.Chain("the banked price is under today's floor");

    return new CachedPostPlan(CachedPostRoute.PostCached,
      banked.ItemId, banked.IsHq, price, banked.BankedAt, banked.Outcome,
      banked.ReceiptId);
  }
}

/// <summary>
/// Adopts the recon receipt id for post-time true-up when a cached post actually lists.
///
/// <para>Receipts record the anchor at decision time and are finalized with the applied ask
/// at post time. Because both UI readers and <see cref="ReceiptGrading"/> consume
/// <c>decided_price</c>, a cached post reuses the standard true-up path by adopting recon's
/// receipt id - unless the plan was refused at the panel, in which case nothing posted.</para>
/// </summary>
internal static class CachedPostTrueUp
{
  /// <summary>
  /// The receipt this pass should correct at its end, adopted from the banked row.
  /// Null = nothing to adopt, which is the answer for a chained item, a refusal, and
  /// a banked row with no receipt behind it (recon's receipt write failed, or the row
  /// predates the column).
  /// </summary>
  internal static long? Adopt(CachedPostPlan? plan, bool refused)
    => refused ? null : plan?.TrueUp;
}

/// <summary>
/// Summary of an incidental post-time board read used for cached-post veto arbitration:
/// completeness and cheapest foreign ask.
/// </summary>
internal readonly record struct FreshBoardRead(bool Complete, long? FrontOfLine);

/// <summary>What the veto decided about one cached post.</summary>
internal enum VetoVerdict
{
  /// <summary>Nothing fresh disagreed loudly enough: the banked decision rides.</summary>
  PostCached,
  /// <summary>
  /// Fresh data is in hand and worth re-deriving from: run the spine. VERDICT ONLY -
  /// <see cref="FreshBoardRead"/> carries no listings, so the re-derivation this
  /// verdict calls for has no data seam behind it yet. See the class remarks on
  /// <see cref="CachedPostVeto"/> before acting on this branch.
  /// </summary>
  RePriceOnFresh,
}

/// <summary>
/// Arbitrates whether fresh incidental board data should override a cached post decision.
///
/// <para>Opening RetainerSell without Compare Prices produces no market-board packets, so
/// the live provider currently returns null and Case 3 runs. The arbitration seam exists
/// so any future passive/community provider follows defined rules, though
/// <see cref="FreshBoardRead"/> intentionally carries no listing rows yet - connecting a
/// real provider requires wiring the listings hand-off in the same change.</para>
///
/// <para><b>Rules:</b> (1) a fresh complete board always triggers re-pricing; (2) a fresh
/// partial read overrides only when the front-of-line ask diverges beyond the configured
/// tolerance; (3) no fresh data keeps the cached price. Pure and Dalamud-free.</para>
/// </summary>
internal static class CachedPostVeto
{
  internal static VetoVerdict Arbitrate(long cachedPrice, FreshBoardRead? fresh, int disagreePct)
  {
    // Case 3: no fresh data. The banked answer is the best answer in the room.
    if (fresh is not { } read)
      return VetoVerdict.PostCached;

    // Case 1: a whole board in hand. Free recalculation beats any threshold.
    if (read.Complete)
      return VetoVerdict.RePriceOnFresh;

    // Case 2: a partial read votes with the one number it actually knows. With no
    // front of line - or no banked anchor to compare it against - it knows nothing,
    // and a partial read that knows nothing must not outvote a complete board.
    if (read.FrontOfLine is not long front || front <= 0 || cachedPrice <= 0)
      return VetoVerdict.PostCached;

    var disagreement = Math.Abs(front - cachedPrice) * 100.0 / cachedPrice;
    // BEYOND the threshold, not at it: the knob names the tolerance, so a
    // disagreement equal to it is still tolerated.
    return disagreement > Math.Max(0, disagreePct)
      ? VetoVerdict.RePriceOnFresh
      : VetoVerdict.PostCached;
  }

  /// <summary>
  /// Asks the seam, then arbitrates. A provider that throws is a provider that
  /// answered nothing - the cached post is not the place to take a run down over an
  /// optional read, and "no fresh data" is the honest reading of a source that
  /// failed to produce any.
  /// </summary>
  internal static VetoVerdict Decide(
    uint itemId, bool isHq, long cachedPrice,
    Func<uint, bool, FreshBoardRead?>? provider, int disagreePct)
  {
    FreshBoardRead? fresh;
    try { fresh = provider?.Invoke(itemId, isHq); }
    catch { fresh = null; }
    return Arbitrate(cachedPrice, fresh, disagreePct);
  }
}

/// <summary>
/// Formats cached-post run-log entries with the age of the underlying recon decision so
/// cached posts remain distinguishable from fresh market-board reads.
/// </summary>
internal static class CachedPostNote
{
  /// <summary>
  /// How old the banked decision is. The coarsening rule lives in
  /// <see cref="RunLogVoice.Age"/> - one house voice, and the age of a cached post
  /// is not a different kind of age from anything else the log says out loud.
  /// </summary>
  internal static string Age(long bankedAt, long nowUnix) => RunLogVoice.Age(nowUnix - bankedAt);

  /// <summary>
  /// The transcript line for one cached post. NO SEAT: no board was read this pass,
  /// so there is no position this listing can honestly claim - and claiming one
  /// would be exactly the fresh-read costume this line exists to refuse.
  /// </summary>
  internal static VoiceLine Line(long price, long bankedAt, long nowUnix)
    => RunLogVoice.Posted(price, seat: 0, RunLogVoice.Reasons.FromTheLook(Age(bankedAt, nowUnix)));
}
