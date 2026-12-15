namespace Scrooge;

/// <summary>
/// Pure mapping from <see cref="RoutingRules.Evaluate"/> to the Hawk window's Route
/// column tag. It gates nothing; it displays the router's verdict beside each checkbox
/// so the displayed tag and routed pile always match.
/// </summary>
internal static class RouteTagMap
{
  internal enum Verdict
  {
    /// <summary>Not routable (non-equipment, banned, always-vendor) - no opinion.</summary>
    None,
    /// <summary>The router would list it.</summary>
    Pass,
    /// <summary>No confident call (never sold, or verdicts too close).</summary>
    Unknown,
    /// <summary>Better exit: vendor - the router would sell it at the counter.</summary>
    GateVendor,
    /// <summary>Better exit: desynth (yield value beats the sale price).</summary>
    GateDesynth,
    /// <summary>Better exit: GC Expert Delivery (low/slow on the MB, has seal value).</summary>
    GateGc,
  }

  /// <summary>
  /// One row's tag, its reason, and the two scores the decision turned on: what the
  /// winning exit was worth and what the best loser was worth. The Route column keeps
  /// its one word; the hover leads with these before the router's prose, because
  /// "why turn-in and not list" is answered by the pair and only illustrated by the
  /// sentence. Both are null on pre-value early exits (ban, protection, always-vendor)
  /// where no comparison ran, and the runner-up alone is null for an uncontested win.
  /// </summary>
  internal readonly record struct Result(Verdict Verdict, string Reason,
    long? WinnerScore = null, long? RunnerUpScore = null);

  /// <summary>
  /// Evaluates one item by asking the rules engine and mapping its exit to a
  /// tag. Two deliberate carve-outs: banned/always-vendor items get no tag (the
  /// Hawk window handles both separately), and a List verdict with no price
  /// behind it maps to Unknown rather than Pass so missing price evidence never
  /// auto-passes. Price evidence comes from the write (the List score); any
  /// thin-ice write already lands in Review, so a confident List maps to Pass.
  /// </summary>
  internal static Result Evaluate(RoutingItemInputs item, RoutingBatch batch)
  {
    // Equipment and desynthables (including fish); plain non-gear carries no tag.
    if (!(item.IsEquipment || item.IsDesynthable) || item.IsBanned || item.IsAlwaysVendor)
      return new Result(Verdict.None, "");

    var verdict = RoutingRules.Evaluate(item, batch);
    return FromVerdict(verdict);
  }

  /// <summary>Maps an already-evaluated <see cref="RoutingVerdict"/> onto the front-door tag.</summary>
  internal static Result FromVerdict(RoutingVerdict verdict)
  {
    var (winner, runnerUp) = Numbers(verdict);

    if (verdict.IsReview)
      return new Result(Verdict.Unknown, verdict.Reason, winner, runnerUp);

    return verdict.Exit switch
    {
      RoutingExit.List => verdict.Scores?.List is null
        ? new Result(Verdict.Unknown, verdict.Reason, winner, runnerUp)
        : new Result(Verdict.Pass, verdict.Reason, winner, runnerUp),
      RoutingExit.Desynth => new Result(Verdict.GateDesynth, verdict.Reason, winner, runnerUp),
      RoutingExit.Gc => new Result(Verdict.GateGc, verdict.Reason, winner, runnerUp),
      RoutingExit.Vendor => new Result(Verdict.GateVendor, verdict.Reason, winner, runnerUp),
      _ => new Result(Verdict.None, ""),
    };
  }

  /// <summary>
  /// The winning exit's score and the best score any other exit reached, off the
  /// four the verdict already carries. Reads <see cref="RoutingVerdict.Scores"/> and
  /// nothing else - so the pair the hover shows is the pair the router compared,
  /// never a second scoring pass that could disagree with the first.
  /// </summary>
  private static (long? Winner, long? RunnerUp) Numbers(RoutingVerdict verdict)
  {
    if (verdict.Scores is not { } scores) return (null, null);

    long? winner = null, runnerUp = null;
    foreach (var exit in ReviewExits.Columns)
    {
      if (ReviewExits.ScoreOf(scores, exit) is not long score) continue;
      if (exit == verdict.Exit) winner = score;
      else if (runnerUp is not long best || score > best) runnerUp = score;
    }
    return (winner, runnerUp);
  }
}
