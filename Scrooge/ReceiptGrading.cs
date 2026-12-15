using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Receipt grading - pure core (no game reads, no storage, no statics; linked into Scrooge.Tests).
/// Computes interim and final decision verdicts and post-exit margin measurements from caller-supplied
/// operands while <c>GilStorage</c> handles persistence.
///
/// <para><b>The receipt scores the decision, not the price.</b> Instead of judging whether a price
/// prediction hit an exact target, verdicts measure whether the chosen queue seat cleared or had
/// to be moved: repricing down means competitors pushed through our seat (<see cref="FinalGrade.Chased"/>),
/// repricing up means the market healed above us (<see cref="FinalGrade.Outgrown"/>), an un-superseded
/// confirmed sale means the seat cleared (<see cref="FinalGrade.Cleared"/>), and leaving without a sale
/// means the seat was never tested (<see cref="FinalGrade.NeverTested"/>). A successor at the same
/// price is a re-confirmation, not a supersession - see <see cref="GradeChain"/>.</para>
///
/// <para><b>A settle below our ask is ambiguous on its own.</b> A sale below our ask only shows that
/// a listing ahead of us cleared - either the queue draining toward our seat or undercutters inserting
/// ahead of it. Queue depth disambiguates the two, so drain decides and price only opens the question.</para>
///
/// <para><b>Readout only.</b> Grades feed no pricing logic, seeds, or auto-tuning; they exist
/// purely for post-hoc evaluation and audit readouts.</para>
///
/// <para><b>Survivorship caveat (owned here; <see cref="DecisionReceipts"/> points here).</b>
/// A sold listing always stamps PASS and closes as CLEARED because whether waiting out a race would
/// have earned more is not scored as a seat failure. As a result, a CLEARED board shows that listings
/// sold rather than that maximum margin was captured. <see cref="MarginDonated"/> supplies the
/// quantitative counterweight by measuring how much higher the market settled immediately after exit.</para>
/// </summary>
internal static class ReceiptGrading
{
  /// <summary>
  /// The interim verdict on a receipt whose listing is still held - the in-flight
  /// story, told from still-held receipts. Four outcomes, none terminal but PASS.
  /// </summary>
  internal enum InterimGrade
  {
    /// <summary>Our listing sold since the receipt was written. Terminal, and
    /// deliberately unscored - see the asymmetry note on the class. Stamped by the
    /// sale confirm in GilStorage, never by <see cref="GradeInterim"/>.</summary>
    Pass,
    /// <summary>Settles landed below our ask and the queue ahead of us shrank: the
    /// line is advancing toward our seat.</summary>
    LineMoving,
    /// <summary>Settles landed below our ask and the queue ahead of us held or
    /// grew: insertions keep eating the demand before it reaches us. The in-flight
    /// forecast of CHASED.</summary>
    CutOff,
    /// <summary>The window convicted nobody. A slow market is not a bad spot - and
    /// neither is a busy one we cannot measure the queue against.</summary>
    Silence,
  }

  /// <summary>
  /// The verdict on a receipt whose ask has stopped standing. Named FinalGrade for
  /// the column it lands in (final_grade); it is a verdict on the DECISION, read off
  /// the receipt chain and the outcome state, and it touches no tape.
  /// </summary>
  internal enum FinalGrade
  {
    /// <summary>No successor, and our own sale confirmed: the seat call was right,
    /// whatever its depth. Says nothing about whether it was the BEST seat - that is
    /// what <see cref="MarginDonated"/> measures.</summary>
    Cleared,
    /// <summary>The successor sits at a LOWER price: the market moved down through
    /// us, and the right spot was in front of where we sat.</summary>
    Chased,
    /// <summary>The successor sits at a HIGHER price: the board healed above us. We
    /// were wrong in the timid direction.</summary>
    Outgrown,
    /// <summary>No successor, and the listing left the board without a confirmed
    /// sale (pulled/evicted). The spot never got its turn; the absence is the
    /// finding.</summary>
    NeverTested,
  }

  /// <summary>The storage-side TEXT spelling of an interim verdict.</summary>
  internal static string Name(InterimGrade g) => g switch
  {
    InterimGrade.Pass => "PASS",
    InterimGrade.LineMoving => "LINE_MOVING",
    InterimGrade.CutOff => "CUT_OFF",
    _ => "SILENCE",
  };

  /// <summary>The storage-side TEXT spelling of a final verdict.</summary>
  internal static string Name(FinalGrade g) => g switch
  {
    FinalGrade.Cleared => "CLEARED",
    FinalGrade.Chased => "CHASED",
    FinalGrade.Outgrown => "OUTGROWN",
    _ => "NEVER_TESTED",
  };

  /// <summary>One settled sale off the tape, already quality-matched by the caller.</summary>
  internal readonly record struct Settle(long UnitPrice, long SaleTime);

  /// <summary>
  /// Everything the interim verdict is computed from. The caller gathers operands;
  /// this record is the full grading contract.
  /// </summary>
  internal readonly record struct InterimOperands(
    // The absolute gil the receipt wrote. Null when no absolute ask was recorded (ungradeable).
    long? DecidedPrice,
    // The receipt's own queue_position: foreign rows ahead when we listed.
    // Null when never listed (held), so there is no queue to measure.
    int? QueuePosition,
    // Quality-matched settles with sale_time AFTER the receipt's created_at.
    IReadOnlyList<Settle> SettlesSince,
    // Foreign rows on the CURRENT board strictly below our ask. Null when no board
    // was read this pass, leaving nothing to compare the queue against.
    int? ForeignRowsBelowNow);

  /// <summary>
  /// The in-flight verdict on a still-held receipt. Pure and total.
  ///
  /// <para><b>The drain decides; the price only opens the question.</b> A settle
  /// below our ask means a row in front of us sold - either the line advancing toward
  /// our seat or cutters feeding in ahead of us. Queue measurement separates the two,
  /// so drain decides and the price check only opens the question.</para>
  ///
  /// <para><b>Only a WITNESSED non-shrinking queue convicts.</b> If we cannot
  /// compare - a null queue_position (held or unrecorded) or no board in hand this
  /// pass - both stories remain open, so the answer is SILENCE, never CUT_OFF.</para>
  ///
  /// <para><b>The below-boundary is STRICT.</b> A settle AT our exact ask is not the
  /// line moving in front of us - it is the market clearing at our number. Only strictly
  /// below opens the question at all.</para>
  ///
  /// <para><b>SILENCE is stamped, not left NULL,</b> and acts as the catch-all so NULL
  /// unambiguously means the grader never evaluated the receipt. SILENCE covers "nothing
  /// settled", "everything settled at or above ask", and "settles below ask without a
  /// comparable queue reading".</para>
  ///
  /// <para>Returns null only when the receipt cannot be graded at all (no absolute
  /// ask to compare against). PASS is never returned here: it is stamped where the sale
  /// is confirmed (GilStorage.FillReceiptOutcomeOnSale).</para>
  /// </summary>
  internal static InterimGrade? GradeInterim(InterimOperands o)
  {
    if (o.DecidedPrice is not long ask)
      return null; // no absolute price to compare settles against

    var settles = o.SettlesSince;
    if (settles == null || settles.Count == 0)
      return InterimGrade.Silence;

    var anyBelow = false;
    foreach (var s in settles)
      if (s.UnitPrice < ask) { anyBelow = true; break; }

    if (!anyBelow)
      return InterimGrade.Silence; // the market cleared at or above our number

    // Something in front of us sold. Which story? Only the queue knows.
    if (o.QueuePosition is int recorded && o.ForeignRowsBelowNow is int nowBelow)
      return nowBelow < recorded ? InterimGrade.LineMoving : InterimGrade.CutOff;

    return InterimGrade.Silence; // no way to compare - both stories still alive
  }

  /// <summary>
  /// Everything the chain verdict is computed from. <b>No tape</b> - that absence is
  /// the design, not an oversight: the verdict on a decision is the direction of the
  /// next decision, plus how the listing actually ended.
  /// </summary>
  internal readonly record struct ChainOperands(
    // The absolute gil this receipt wrote (null when no absolute ask was recorded).
    long? DecidedPrice,
    // Is there a later receipt in the same lane? True means this ask stopped
    // standing when that one was written, whatever the outcome column says.
    bool HasSuccessor,
    // The successor's decided_price. Null with HasSuccessor true means the successor
    // named no price (held or unpriced), so the direction cannot be read.
    long? SuccessorDecidedPrice,
    // How the listing itself ended. Only consulted when there is no successor.
    DecisionReceipts.OutcomeState Outcome);

  /// <summary>
  /// The verdict on a decision, read off the receipt chain. Pure, total, tape-free.
  ///
  /// <para><b>Supersession beats sale,</b> the same rule the tab's standing-ask
  /// picker uses: a repriced ask stopped standing the moment its successor was
  /// written, so the successor's direction is the verdict even if a sale landed
  /// later on the lane.</para>
  ///
  /// <para><b>A successor at the SAME price stamps NOTHING, on purpose.</b> A
  /// re-affirmed spot is not a supersession - it is the same decision, made again,
  /// usually because a pinch re-checked a listing and confirmed the seat still fit.
  /// Stamping a verdict there would score a decision that was never reversed, and it
  /// would score it once per re-check, drowning the real reversals in noise. The
  /// verdict instead lands on the LAST receipt of a same-price run: that is the one
  /// whose successor finally moved, and it is the one whose seat the market actually
  /// answered. Every earlier receipt of the run keeps its NULL, which reads honestly
  /// as "this ask was re-affirmed, not overturned".</para>
  ///
  /// <para><b>Ambiguous ends stay unstamped.</b> An open listing has no verdict yet
  /// (the backfill looks again next recurrence). A listing the pinch reconciler
  /// found merely ABSENT (gone_unobserved) is provisional by construction - a late
  /// sale confirm upgrades it to cleared - and a final verdict is written once and
  /// never moves, so stamping NEVER_TESTED on an ambiguity would freeze a possible
  /// lie. Only a listing we KNOW was pulled convicts as NEVER_TESTED.</para>
  /// </summary>
  internal static FinalGrade? GradeChain(ChainOperands o)
  {
    if (o.DecidedPrice is not long price)
      return null; // no ask on this receipt - there is no seat to have a verdict about

    if (o.HasSuccessor)
    {
      if (o.SuccessorDecidedPrice is not long next)
        return null; // a successor with no price cannot name a direction
      if (next < price) return FinalGrade.Chased;
      if (next > price) return FinalGrade.Outgrown;
      return null;   // re-affirmed, not superseded - the run's last receipt carries it
    }

    return o.Outcome switch
    {
      DecisionReceipts.OutcomeState.Cleared => FinalGrade.Cleared,
      DecisionReceipts.OutcomeState.NeverCleared => FinalGrade.NeverTested,
      _ => null, // still open, or gone_unobserved (provisional - look again later)
    };
  }

  /// <summary>
  /// Everything the margin measurement is computed from. This is the one place sale
  /// tape enters receipt grading, and it enters as a measurement rather than a grade.
  /// </summary>
  internal readonly record struct MarginOperands(
    // The absolute gil the receipt wrote (null when no absolute ask was recorded).
    long? DecidedPrice,
    // When the receipt's ask stopped standing: the successor's created_at for a
    // superseded ask, or closed_at for a listing that left the board.
    long? ClosedAt,
    // The oldest sale_time we still hold for this item+quality. Null = no tape.
    long? OldestBankedSaleTime,
    // Quality-matched settles with sale_time AFTER ClosedAt.
    IReadOnlyList<Settle> SettlesAfterClose);

  /// <summary>
  /// Measures how much higher the market settled in gil after our ask stopped standing.
  /// Not a grade - a tape fact banked beside the verdict, and the only signal here that
  /// reports potential upside left behind after exit.
  ///
  /// <para><b>Read-only measurement.</b> Nothing in pricing logic reads this column; it
  /// records frequency (non-null and positive) and magnitude (gil above our exit price)
  /// purely for post-hoc evaluation.</para>
  ///
  /// <para><b>0 means measured-and-nothing-donated; NULL means never measured.</b>
  /// Distinguishing "the market paid no premium" from "we lack coverage" keeps frequency
  /// denominators accurate. NULL occurs when the receipt is still open, when banked tape
  /// starts newer than our close (leaving an unmeasured gap), or when the gap is covered
  /// but no settles have landed yet (re-checked on later passes).</para>
  ///
  /// <para><b>The above-boundary is STRICT,</b> mirroring the interim check: a settle AT
  /// our price is zero donation, and the result floors at 0 so settles below our ask report 0.</para>
  ///
  /// <para><b>A CLEARED receipt can carry a positive margin.</b> That pairing captures both
  /// outcomes cleanly: the seat sold (CLEARED), and subsequent sales cleared higher.</para>
  /// </summary>
  internal static long? MarginDonated(MarginOperands o)
  {
    if (o.DecidedPrice is not long price || o.ClosedAt is not long closedAt)
      return null; // no ask, or the ask is still standing - nothing to measure yet

    // No tape at all, or a ring that starts after our exit: the gap is gone.
    if (o.OldestBankedSaleTime is not long oldest || oldest > closedAt)
      return null;

    var settles = o.SettlesAfterClose;
    if (settles == null || settles.Count == 0)
      return null; // covered, but the market has not spoken yet - look again later

    long best = 0;
    foreach (var s in settles)
    {
      var over = s.UnitPrice - price;
      if (over > best) best = over;
    }
    return best;
  }
}
