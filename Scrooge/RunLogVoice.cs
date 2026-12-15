using System;
using System.Collections.Generic;
using System.Globalization;

namespace Scrooge;

/// <summary>
/// ONE run-log row, in two layers: the sentence the player reads and the evidence
/// he gets by hovering it. Composed together because they are one statement split
/// by attention - the line is what the round DID, the hover is what it read to
/// decide - and a surface that composed them apart would eventually let them
/// disagree about the same board.
///
/// <para><see cref="Hover"/> is empty on rows with nothing behind them (a vendor
/// sale reads its own price off the item; there is no board census to show).</para>
/// </summary>
internal readonly record struct VoiceLine(string Line, string Hover);

/// <summary>
/// Centralized Run Log voice: <b>state first, options second, verbs named, tense
/// honest, evidence on hover.</b>
///
/// <list type="number">
/// <item><b>Verb prefix names the act</b> - List / Reprice / Held / Skip / Warn / Bag Scan / Vendor.</item>
/// <item><b>Honest tense</b> - executed actions use past tense ("Posted", "999 stands"), while
///   unacted recon reads use conditional/verdict wording ("Hold.", "Would ask 13,989").</item>
/// <item><b>Destination seat ordinal only</b> - prior seats describe direction ("further back",
///   "the back of the line") via <see cref="Behind"/> so outdated positions never read as current.</item>
/// <item><b>Plain words inline</b> - "low balls" inline; internal pricing terms stay in hover prose.</item>
/// <item><b>Second person</b> - speaks directly to the player.</item>
/// </list>
///
/// <para>Pure and Dalamud-free (linked into Scrooge.Tests): the UI renders <see cref="VoiceLine.Line"/>
/// and <see cref="VoiceLine.Hover"/> without composing separate wording.</para>
/// </summary>
internal static class RunLogVoice
{
  /// <summary>Item name with a plain " HQ" marker, so quality-split rows self-explain.</summary>
  internal static string Name(string itemName, bool isHq) => isHq ? $"{itemName} HQ" : itemName;

  /// <summary>"1st", "2nd", "3rd", "11th". Empty for a seat nobody knows.</summary>
  internal static string Ordinal(int seat)
  {
    if (seat <= 0)
      return "";
    var suffix = seat % 100 is >= 11 and <= 13
      ? "th"
      : (seat % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
    return $"{seat}{suffix}";
  }

  /// <summary>The destination, spelled out: "3rd in line".</summary>
  internal static string InLine(int seat) => $"{Ordinal(seat)} in line";

  /// <summary>
  /// WHERE YOU WERE, WITHOUT AN ORDINAL (rule 3). A seat behind everybody is the
  /// back of the line; any other old seat is just "further back", because the only
  /// thing the reader needs from the old position is the direction of travel - and
  /// numbering it would dress a position that no longer exists as a fact.
  /// Null when the item was not on the board at all.
  /// </summary>
  internal static string? Behind(int priorSeat, int sellers)
    => priorSeat <= 0 ? null
     : priorSeat > sellers ? "the back of the line"
     : "further back";

  /// <summary>
  /// The move, as a clause hung off the price ("<c>, moving you from the back of
  /// the line to 3rd</c>"). Empty when the seat is unknown - a line that cannot
  /// say where you landed says nothing about it rather than guessing.
  /// </summary>
  internal static string MoveClause(LaneCensus census)
  {
    if (census.Seat <= 0)
      return "";
    if (census.PriorSeat <= 0)
      return $", landing you {InLine(census.Seat)}";
    if (census.PriorSeat == census.Seat)
      return $", still {InLine(census.Seat)}";
    if (census.PriorSeat < census.Seat)
      return $", dropping you to {InLine(census.Seat)}";
    return $", moving you from {Behind(census.PriorSeat, census.Sellers)} to {Ordinal(census.Seat)}";
  }

  /// <summary>
  /// The rows we stepped over, in plain words. A span rather than a single price
  /// when they disagree - "at 150" would be a claim about two different numbers.
  /// </summary>
  internal static string LowBallClause(int count, long? floor, long? ceiling)
  {
    if (count <= 0 || floor is not long low)
      return "";
    var money = ceiling is long high && high != low ? $"from {MoneyText.Gil(low)} to {MoneyText.Gil(high)}" : $"at {MoneyText.Gil(low)}";
    return count == 1
      ? $" The one in front is a low ball {money}."
      : $" Front {count} are low balls {money}.";
  }

  /// <summary>
  /// Ensures "undercut" only appears when the written price is strictly below the
  /// cheapest competitor. Lane prose is generated before matching modes (such as
  /// Gentleman's Match) clamp an ask equal to the floor, so this rewrites "undercut
  /// the cheapest" to "matched the cheapest" when the posted ask did not undercut.
  /// </summary>
  private static string TrueVerb(string prose, long writtenPrice, long? cheapest)
    => writtenPrice <= 0 || cheapest is not long floor || writtenPrice < floor
      ? prose
      : prose.Replace("undercut the cheapest", "matched the cheapest");

  /// <summary>
  /// THE EVIDENCE LAYER. Emits the concise market census summary line (sellers,
  /// reachable competitors and their span, dreamers past the line, sales band, and
  /// pace) without duplicating the multi-clause walk prose essay underneath.
  ///
  /// <para>When the census builds no summary line (e.g. a silent board or thin
  /// tape hold), falls back to <paramref name="evidence"/> with <see cref="TrueVerb"/>
  /// applied against <paramref name="writtenPrice"/> (0 = nothing written).</para>
  /// </summary>
  internal static string Hover(LaneCensus census, string? evidence, long writtenPrice = 0)
  {
    var facts = new List<string>();
    if (census.Sellers > 0)
      facts.Add($"{census.Sellers} seller{(census.Sellers == 1 ? "" : "s")}");
    if (census.Competitors > 0 && census.CompetitorFloor is long lo)
      facts.Add(census.CompetitorCeiling is long hi && hi != lo
        ? $"{census.Competitors} from {MoneyText.Gil(lo)}-{MoneyText.Gil(hi)}"
        : $"{census.Competitors} at {MoneyText.Gil(lo)}");
    // Quote DreamerMult dynamically off the census since the multiplier is configurable.
    if (census.Dreamers > 0)
      facts.Add($"{census.Dreamers} asking past {census.DreamerMult.ToString("0.#", CultureInfo.InvariantCulture)}x the going rate");
    // Compare rounded bounds so identical endpoints collapse into a single "sells at X" point.
    if (census.BandLow is double bandLow && census.BandHigh is double bandHigh)
    {
      var low = (long)Math.Round(bandLow);
      var high = (long)Math.Round(bandHigh);
      facts.Add(high != low ? $"sells {MoneyText.Gil(low)}-{MoneyText.Gil(high)}" : $"sells at {MoneyText.Gil(low)}");
    }
    if (census.PerDay is double pace)
      facts.Add($"~{pace.ToString("0.##", CultureInfo.InvariantCulture)}/day");

    var line = string.Join("; ", facts);
    if (line.Length > 0) return line;
    return TrueVerb((evidence ?? "").Trim(), writtenPrice, census.CompetitorFloor);
  }

  /// <summary>
  /// Past-tense line for a price evaluated at the board: List for new posts, Held
  /// when the existing ask stayed unchanged, and Reprice when the ask moved.
  /// </summary>
  internal static VoiceLine Priced(
    long? oldPrice, long newPrice, LaneCensus census,
    int lowBalls, long? lowBallFloor, long? lowBallCeiling, string? evidence)
  {
    var lowBallTail = LowBallClause(lowBalls, lowBallFloor, lowBallCeiling);
    if (oldPrice is not long old || old <= 0)
    {
      var seat = census.Seat > 0 ? $", {InLine(census.Seat)}" : "";
      return new VoiceLine($"List: Posted at {MoneyText.Gil(newPrice)}{seat}.{lowBallTail}", Hover(census, evidence, newPrice));
    }
    if (old == newPrice)
      return new VoiceLine($"Held: {MoneyText.Gil(newPrice)} stands{MoveClause(census)}.{lowBallTail}", Hover(census, evidence, newPrice));
    return new VoiceLine($"Reprice: From {MoneyText.Gil(old)} to {MoneyText.Gil(newPrice)}{MoveClause(census)}.{lowBallTail}", Hover(census, evidence, newPrice));
  }

  /// <summary>
  /// The climb the increase cap deferred. The destination seat is deliberately NOT
  /// spoken here: the capped step lands somewhere the walk never chose, and naming
  /// a seat we did not aim for would read as the decision rather than the brake.
  ///
  /// <para><b>States the observed behavior, not knob configuration.</b> Emitted only
  /// when <c>RunMode.Pinch &amp;&amp; EnableMaxPriceIncreaseCap</c> deferred a full climb.</para>
  /// </summary>
  internal static VoiceLine RepriceCapped(long oldPrice, long stepPrice, long wanted, LaneCensus census, string? evidence)
    => new($"Reprice: From {MoneyText.Gil(oldPrice)} to {MoneyText.Gil(stepPrice)}, climbing toward {MoneyText.Gil(wanted)}"
           + " - capped, one step per pinch.",
           Hover(census, evidence));

  /// <summary>
  /// NOTHING MOVED, and the line says which price is still standing. "Left at X"
  /// is the past tense a skip earns: the ask really is sitting there. An item with
  /// no listing behind it has nothing to have been left at, so it says so.
  /// </summary>
  internal static VoiceLine Skip(long? standingPrice, string reason, LaneCensus census = default, string? evidence = null)
  {
    var head = standingPrice is long p && p > 0 ? $"Left at {MoneyText.Gil(p)}" : "Nothing posted";
    return new VoiceLine($"Skip: {head}. {Sentence(reason)}", Hover(census, evidence));
  }

  /// <summary>
  /// Press-time warning line for an ask blocked on player confirmation rather than skipped.
  /// </summary>
  internal static VoiceLine Warn(string reason, LaneCensus census = default, string? evidence = null)
    => new($"Warn: {Sentence(reason)}", Hover(census, evidence));

  /// <summary>
  /// Held summary roll-up derived directly from the held rows' spoken lines (thin tape
  /// vs board silent). Omits the breakdown when all held rows share one cause, and keeps
  /// fixed order (thin tape, then board silent).
  /// </summary>
  /// <param name="heldLines">Every held row's spoken line, this run.</param>
  internal static string HeldRollup(IReadOnlyCollection<string> heldLines)
  {
    var n = heldLines.Count;
    var silent = 0;
    foreach (var line in heldLines)
      if (line.Contains(Reasons.BoardSilent, StringComparison.Ordinal)) silent++;
    var thin = n - silent;

    if (silent == 0 || thin == 0) return $"{n} held";
    return $"{n} held - {thin} {Reasons.ThinTapeTag}, {silent} {Reasons.BoardSilentTag}";
  }

  /// <summary>
  /// Conditional recon verdict: nothing was listed, so wording stays conditional
  /// ("Hold." / "Would ask ...").
  /// </summary>
  internal static VoiceLine Recon(long? wouldAsk, LaneCensus census, string reason, string? evidence)
  {
    if (wouldAsk is not long ask || ask <= 0)
      return new VoiceLine($"Bag Scan: Hold. {Sentence(reason)}", Hover(census, evidence));

    var seat = "";
    if (census.Seat > 0)
    {
      var behind = Math.Max(0, census.Sellers - (census.Seat - 1));
      seat = behind > 0
        ? $" You'd be {InLine(census.Seat)} - {behind} seller{(behind == 1 ? "" : "s")} behind you."
        : $" You'd be {InLine(census.Seat)}.";
    }
    return new VoiceLine($"Bag Scan: Would ask {MoneyText.Gil(ask)}.{seat}", Hover(census, evidence, ask));
  }

  /// <summary>
  /// A LISTING POSTED FROM A DECISION TAKEN EARLIER. Past tense on the act, and
  /// the provenance said out loud in the same breath - a cached post that read
  /// like a fresh board read is the fossilised-measurement failure the receipts
  /// already paid for once. No seat: no board was read this pass, so there is no
  /// honest position to claim.
  /// </summary>
  internal static VoiceLine Posted(long price, int seat, string provenance)
  {
    var line = seat > 0 ? $"List: Posted at {MoneyText.Gil(price)}, {InLine(seat)}." : $"List: Posted at {MoneyText.Gil(price)}.";
    return new VoiceLine($"{line} {Sentence(provenance)}", "");
  }

  /// <summary>
  /// Formats the empty-board count summary line for a completed run, distinguishing
  /// newly listed items (<paramref name="isHawkRun"/>) from repriced standing listings,
  /// or returns null when <paramref name="count"/> is zero.
  /// </summary>
  internal static string? EmptyBoardSummary(bool isHawkRun, int count)
  {
    if (count <= 0)
      return null;
    var noun = count == 1 ? "empty board" : "empty boards";
    var verb = isHawkRun ? "listed" : "repriced";
    return $"{count} {noun} {verb}";
  }

  /// <summary>
  /// Formats the run-end total listing gil summary line, distinguishing newly listed
  /// gil (<paramref name="isHawkRun"/>) from checked standing asks.
  /// </summary>
  internal static string ListingTotalSummary(bool isHawkRun, long totalListingGil)
    => isHawkRun
      ? $"{MoneyText.Gil(totalListingGil)} gil put on market this run"
      : $"{MoneyText.Gil(totalListingGil)} gil on market (checked)";

  /// <summary>The item left the board for the vendor's counter, at the vendor's price.</summary>
  internal static VoiceLine Vendor(int quantity, long gil, string reason)
    => new($"Vendor: Sold {quantity} for {MoneyText.Gil(gil)}. {Sentence(reason)}", "");

  /// <summary>
  /// Summary line when routed desynth items could not be reached in bags (for example,
  /// items sitting in retainer stock); returns null when all routed items were reachable.
  /// </summary>
  internal static string? MeltUnreachable(int routed, int reachable)
  {
    var missing = routed - reachable;
    if (missing <= 0)
      return null;
    var verb = missing == 1 ? "isn't" : "aren't";
    // The desynth runner walks every bag category itself, so remaining missing items
    // are outside the player's bags (for instance, in retainer stock).
    return $"{missing} of the {routed} routed to desynth {verb} in your bags - "
         + "desynth can only reach bag items. If they're in retainer stock, "
         + "pull them to your bags first.";
  }

  /// <summary>
  /// Emits a line when cycling a bag category finds queued desynth items, or null
  /// when the category held nothing. Any remaining unreachable items are reported
  /// by <see cref="MeltUnreachable"/> at run end.
  /// </summary>
  internal static string? MeltWalkPickup(int count, string categoryLabel)
  {
    if (count <= 0)
      return null;
    var noun = count == 1 ? "item" : "items";
    return $"Cycled the filter to {categoryLabel} - {count} more {noun} from the desynth queue.";
  }

  /// <summary>
  /// Shared second sentences in plain vocabulary; detailed numbers stay in hover evidence.
  /// </summary>
  internal static class Reasons
  {
    internal const string TooFewSales = "Not enough sales to judge the board against.";
    // Explicitly names "the market board" so game-board timeouts cannot be confused
    // with Universalis advisories or an empty board. Shared with HeldRollup's matcher.
    internal const string BoardSilent = "The market board didn't respond - trying again next pinch.";
    /// <summary>The held roll-up's two-word names for the same two reasons - a summary
    /// line has no room for a sentence, and inventing a third spelling would be how the
    /// roll-up and its rows come to disagree.</summary>
    internal const string ThinTapeTag = "thin tape";
    /// <summary>See <see cref="ThinTapeTag"/>.</summary>
    internal const string BoardSilentTag = "board silent";
    internal const string NoBoardData = "Nothing came back from the board.";
    /// <summary>A routed Vendor verdict executing at the counter - the router's words, never dressed as a player rule.</summary>
    internal const string NoBetterExit = "Best exit.";
    internal const string NothingWorthStandingBehind =
      "The board makes no sense right now - nothing worth standing behind.";
    internal const string BelowWhatTheBoardPays = "The line sits under what the vendor pays.";
    /// <summary>Standing listing pulled and vendored from Review.</summary>
    internal const string PulledAndVendoredFromReview = "Pulled & vendored from Review.";

    /// <summary>
    /// THE BINDING FLOOR, in plain English - "your 75g minimum", "vendor (1,159g)",
    /// "Doman Enclave (2,318g)". The number rides the clause so the player can tell
    /// which floor applied.
    ///
    /// <para><b>None has no numeric floor</b> and omits vendor or Enclave wording.</para>
    /// </summary>
    internal static string FloorClause(EffectiveFloor floor) => floor.Binding switch
    {
      FloorBinding.PlayerMinimum => $"your {MoneyText.Gil(floor.Floor)}g minimum",
      FloorBinding.DomanEnclave => $"Doman Enclave ({MoneyText.Gil(floor.Floor)}g)",
      FloorBinding.Vendor => $"vendor ({MoneyText.Gil(floor.Floor)}g)",
      FloorBinding.None => "your price floor",
      _ => "your price floor",
    };

    /// <summary>
    /// States the market price and binding floor in plain English so the player
    /// sees why the item was not listed or repriced.
    /// </summary>
    internal static string BelowFloor(EffectiveFloor floor, long honestAsk)
      => $"Market price ({MoneyText.Gil(honestAsk)}g) is below {FloorClause(floor)}.";

    /// <summary>
    /// The auto-vendor line's reason when a failed floor sent the item to the counter.
    /// Names the binding floor in the same plain-English voice as <see cref="BelowFloor"/>.
    /// </summary>
    internal static string SoldUnderFloor(EffectiveFloor floor)
      => $"Market price is below {FloorClause(floor)}.";

    /// <summary>
    /// The cached post's provenance. Spelled out in words rather than the "23m old"
    /// shorthand: the whole job of this clause is to stop a decision taken hours ago
    /// from reading like a fresh board read, and an abbreviation is easier to skim
    /// past than a sentence.
    /// </summary>
    internal static string FromTheLook(string age) => $"Priced from your bag scan, {age}.";
  }

  /// <summary>
  /// How old a banked decision is, in the coarsest unit that is still honest and in
  /// plain words. Deliberately not precise: the age is a trust cue, not a
  /// measurement, and "2 hours old" is the true sentence where "2h 14m old" would
  /// claim a precision the freshness rule does not use.
  ///
  /// <para>Uses <see cref="Durations.Coarse"/> bucketing while spelling out units in full
  /// words so staleness cues are harder to skim past than abbreviations.</para>
  /// </summary>
  internal static string Age(long seconds)
    => Durations.Coarse(seconds, Durations.RunLogDaysBeginAt) switch
    {
      (AgeUnit.JustNow, _) => "just now",
      (AgeUnit.Minutes, var n) => Plural(n, "minute") + " old",
      (AgeUnit.Hours, var n) => Plural(n, "hour") + " old",
      var (_, n) => Plural(n, "day") + " old",
    };

  private static string Plural(long count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

  /// <summary>
  /// One trailing period, never two. The reason clauses come from four different
  /// places - the guards, the spine, the config - and half of them already end in
  /// one.
  /// </summary>
  private static string Sentence(string text)
  {
    var trimmed = (text ?? "").Trim();
    if (trimmed.Length == 0)
      return "";
    return trimmed[^1] is '.' or '!' or '?' ? trimmed : trimmed + ".";
  }
}
