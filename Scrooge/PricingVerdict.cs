using System.Collections.Generic;
using System.Linq;
using Scrooge.Windows;

namespace Scrooge;

/// <summary>How the pass closes the sell panel.</summary>
internal enum PanelClose
{
  /// <summary>Confirm: the asking-price box lists as it stands (the written ask, or the standing one kept).</summary>
  Confirm,
  /// <summary>Cancel: nothing is listed and nothing changes.</summary>
  Cancel,
}

/// <summary>Which branch the pass ended on. A name for the outcome; apply never reads it.</summary>
internal enum PassOutcome
{
  /// <summary>On the ban list: the ask stands untouched (recon cancels).</summary>
  Banned,
  /// <summary>Recon decided and cancelled: a Look banked, or no lane to bank (and the item stays stale).</summary>
  Reconned,
  /// <summary>The hawk wrote a fresh ask.</summary>
  Listed,
  /// <summary>The pinch's raise was clamped by the cap and climbed one step.</summary>
  Capped,
  /// <summary>The ask moved.</summary>
  Repriced,
  /// <summary>The decided ask equals the standing one: kept, counted held.</summary>
  Kept,
  /// <summary>Thin history: the pinch keeps its ask and flags, the hawk cancels and flags.</summary>
  LaneHeld,
  /// <summary>Under the floor at the hawk with auto-vendor on: the item goes to the vendor.</summary>
  VendorSell,
  /// <summary>Under the floor: no legal ask, the panel cancels.</summary>
  BelowFloor,
  /// <summary>No price to set: the panel cancels.</summary>
  NoData,
}

/// <summary>
/// What lands on the <see cref="PricingItem"/>: the fields the decision decides. Taken
/// whole from the decision's working copy, so a field the pass did not touch lands as
/// the value it already had.
/// </summary>
internal sealed record ItemLanding(
  PricingResult Result,
  int? FinalPrice,
  int? RejectedPrice,
  float? PriceChangePercent,
  PricingResult? VendorFallbackFrom,
  LaneDecision? Lane,
  StandingMemory.EvidenceSnapshot? LaneEvidence,
  bool CommunityQueued)
{
  /// <summary>The fields as they stand on <paramref name="item"/>, or null for no item.</summary>
  internal static ItemLanding? Of(PricingItem? item) => item == null ? null : new(
    item.Result, item.FinalPrice, item.RejectedPrice, item.PriceChangePercent,
    item.VendorFallbackFrom, item.Lane, item.LaneEvidence, item.CommunityQueued);

  /// <summary>Sets every field on <paramref name="item"/>.</summary>
  internal void LandOn(PricingItem item)
  {
    item.Result = Result;
    item.FinalPrice = FinalPrice;
    item.RejectedPrice = RejectedPrice;
    item.PriceChangePercent = PriceChangePercent;
    item.VendorFallbackFrom = VendorFallbackFrom;
    item.Lane = Lane;
    item.LaneEvidence = LaneEvidence;
    item.CommunityQueued = CommunityQueued;
  }
}

/// <summary>
/// The decision receipt to write, and the receipts to grade before it lands (once the
/// new row is in, "the newest receipt" would be the one just written rather than the
/// prior receipt being judged). The item's category is resolved at write time.
/// </summary>
/// <param name="ArmId">'recon' on a Look's receipt (cleared at adoption), else null.</param>
/// <param name="DecidedPrice">The decision's anchor, or the standing ask when it named none - trued up to the write at the pass's end.</param>
/// <param name="GradeSettles">The quality-matched settled sales the old receipts are graded against.</param>
/// <param name="GradeForeignAsks">The foreign asks on the board the old receipts are graded against.</param>
internal sealed record ReceiptWrite(
  uint ItemId,
  bool IsHq,
  string RetainerName,
  string? ArmId,
  DecisionReceipts.ReceiptCoordinates Coordinates,
  string Outcome,
  string Evidence,
  long DecidedPrice,
  string UndercutPosture,
  IReadOnlyList<ReceiptGrading.Settle> GradeSettles,
  IReadOnlyList<long> GradeForeignAsks);

/// <summary>Which run counter a pass bumps.</summary>
internal enum PassCounter
{
  /// <summary>The ask moved (or a fresh one was written).</summary>
  Adjusted,
  /// <summary>The ask was evaluated and kept.</summary>
  Held,
}

/// <summary>A plugin-log line's level.</summary>
internal enum PassLogLevel
{
  /// <summary><c>Svc.Log.Debug</c>.</summary>
  Debug,
  /// <summary><c>Svc.Log.Warning</c>.</summary>
  Warning,
}

/// <summary>One effect of a pricing pass, executed in sequence by the apply loop.</summary>
internal abstract record PassEffect;

/// <summary>A line for the plugin log.</summary>
internal sealed record PluginLogLine(PassLogLevel Level, string Text) : PassEffect;

/// <summary>A run-log row, in its finished words.</summary>
/// <param name="Hover">The hover layer, or null for a row with none.</param>
internal sealed record RunLogRow(ItemOutcome Outcome, string Name, string Line, string? Hover) : PassEffect
{
  /// <summary>A row in the house voice: the line and its hover, composed together.</summary>
  internal static RunLogRow Of(ItemOutcome outcome, string name, VoiceLine voice)
    => new(outcome, name, voice.Line, voice.Hover);
}

/// <summary>A chat line, in its finished words.</summary>
internal sealed record ChatPrint(ChatLine Line) : PassEffect;

/// <summary>A run counter bump.</summary>
internal sealed record CounterBump(PassCounter Counter) : PassEffect;

/// <summary>
/// A standing flag raised: its reason joins the item's raised set (so the pass-end
/// self-heal keeps it), and the flag row is upserted, evidence-keyed.
/// </summary>
internal sealed record FlagRaise(
  string Reason,
  uint ItemId,
  bool IsHq,
  string RetainerName,
  int SlotIndex,
  string Detail,
  int OldPrice,
  int FlaggedPrice,
  StandingMemory.EvidenceSnapshot? Evidence,
  int MinHistorySamples,
  string Scope) : PassEffect;

/// <summary>An entry for the run's price cache, keyed by the raw item name (the first one in wins).</summary>
internal sealed record PriceCacheEntry(string Key, int? Price) : PassEffect;

/// <summary>The ask written into the sell panel's price box.</summary>
internal sealed record AskWrite(int Ask) : PassEffect;

/// <summary>
/// RECON'S LOOK, banked to <c>decision_cache</c>: the spine's answer for the act half to
/// spend. The receipt it points at is the one this pass wrote, which only the write
/// knows, so the apply side supplies it.
/// </summary>
/// <param name="Price">The guarded ask a listing pass would have written, or null for a hold.</param>
/// <param name="Outcome">The lane's outcome, or the guard's when a guard turned the price down.</param>
internal sealed record LookBank(
  uint ItemId, bool IsHq, long? Price, string Outcome, string Evidence, long RunId, long BankedAt) : PassEffect;

/// <summary>
/// Full verdict returned by <see cref="PricingPass.Decide"/> for
/// <c>ItemPricingPipeline.ApplyVerdict</c> to carry out: lands <see cref="Priced"/>,
/// writes <see cref="Receipt"/>, executes <see cref="Effects"/> in order, lands
/// <see cref="Final"/>, and closes the panel per <see cref="Close"/>.
/// </summary>
/// <param name="Outcome">The branch the pass ended on.</param>
/// <param name="Close">Confirm or cancel the panel.</param>
/// <param name="CachedRefused">A cached post met a panel it was not built for: no board was read, nothing posts.</param>
/// <param name="AdoptedReceiptId">The receipt a cached post adopts from recon's Look, set on the item before anything else.</param>
/// <param name="Priced">The item as the pricing half leaves it, landed before the receipt is written. Null with no item.</param>
/// <param name="Final">The item as the pass leaves it, landed before the panel closes. Null with no item.</param>
/// <param name="Receipt">The decision receipt to write (and the old ones to grade first), or null when the spine did not run.</param>
/// <param name="Effects">Every other effect, in order.</param>
internal sealed record PricingVerdict(
  PassOutcome Outcome,
  PanelClose Close,
  bool CachedRefused,
  long? AdoptedReceiptId,
  ItemLanding? Priced,
  ItemLanding? Final,
  ReceiptWrite? Receipt,
  IReadOnlyList<PassEffect> Effects)
{
  /// <summary>The ask written into the panel, or null when the box is left as it stands.</summary>
  internal int? Ask => Effects.OfType<AskWrite>().Select(a => (int?)a.Ask).SingleOrDefault();

  /// <summary>Recon's Look, or null.</summary>
  internal LookBank? Look => Effects.OfType<LookBank>().SingleOrDefault();

  /// <summary>The run-log rows, in order.</summary>
  internal IEnumerable<RunLogRow> Rows => Effects.OfType<RunLogRow>();

  /// <summary>The chat lines, in order.</summary>
  internal IEnumerable<ChatLine> Chat => Effects.OfType<ChatPrint>().Select(c => c.Line);

  /// <summary>The flags raised, in order.</summary>
  internal IEnumerable<FlagRaise> Flags => Effects.OfType<FlagRaise>();

  /// <summary>The counter bumped, or null.</summary>
  internal PassCounter? Counter => Effects.OfType<CounterBump>().Select(c => (PassCounter?)c.Counter).SingleOrDefault();

  /// <summary>The price-cache entry, or null.</summary>
  internal PriceCacheEntry? PriceCache => Effects.OfType<PriceCacheEntry>().SingleOrDefault();

  /// <summary>The plugin-log lines, in order.</summary>
  internal IEnumerable<PluginLogLine> LogLines => Effects.OfType<PluginLogLine>();
}
