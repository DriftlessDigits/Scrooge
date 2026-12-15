using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// One source item's realized melt record, as the almanac already knows it:
/// how many attempts, and what those attempts' yields were worth at the same
/// mat prices the per-item melt value is computed from.
/// </summary>
/// <param name="Ilvl">The SOURCE item's item level, read from the game sheet.</param>
internal readonly record struct MeltObservation(int Ilvl, int Attempts, long YieldValue);

/// <summary>
/// A melt value we did not measure for THIS item - the band it belongs to did.
/// It travels with its own provenance because a prior that renders like item
/// history is a lie the player can act on.
/// </summary>
internal readonly record struct MeltPrior(
  long ValuePerAttempt,
  int BandFloor,
  int BandCeiling,
  int Attempts,
  int SourceItems,
  bool Widened,
  bool IsBuiltIn = false)
{
  /// <summary>How the band names itself in narration - "ilvl 650-699".</summary>
  internal string BandLabel => $"ilvl {BandFloor}-{BandCeiling}";
}

/// <summary>
/// Item-level-banded desynth value estimator for equipment lacking per-item melt
/// history. Computes pooled gil-per-attempt (<c>sum(YieldValue) / sum(Attempts)</c>)
/// across <see cref="BandWidth"/>-ilvl bands so high-volume items dominate over outliers,
/// avoiding automatic forfeit to GC turn-in when item-specific desynth data is absent.
///
/// <para>Requires at least <see cref="MinBandAttempts"/> attempts (widening once to the
/// two neighboring bands, then falling back to built-in equipment baselines, or returning
/// null if inapplicable). Quality-blind, pure, and Dalamud-free (linked into tests).</para>
/// </summary>
internal sealed class MeltPriorTable
{
  /// <summary>
  /// 50 ilvl. The realized data has a real gradient across the range (sub-250 gear
  /// returns a few hundred gil an attempt, 400+ returns four figures) but it is
  /// nowhere near monotonic, so the band has to be narrow enough to track the
  /// slope and wide enough to pool. 50 is roughly one gear tier cluster.
  /// </summary>
  internal const int BandWidth = 50;

  /// <summary>
  /// The floor is on ATTEMPTS, not on source items, because an attempt is the unit
  /// the value is denominated in - ten items melted once each is the same evidence
  /// as one item melted ten times. Five is not a confidence bar; it is the line
  /// under which a "band average" is one player's afternoon.
  /// </summary>
  internal const int MinBandAttempts = 5;

  private const int MaxBuiltInBandFloor = 750;

  /// <summary>
  /// Anonymized 50-ilvl equipment desynth baselines (gil per attempt), used only when
  /// the player's own desynth history has fewer than <see cref="MinBandAttempts"/> in
  /// both the band and its 3-band widened window.
  /// </summary>
  private static readonly IReadOnlyDictionary<int, long> BuiltInBaselines = new Dictionary<int, long>
  {
    [0] = 1_050,
    [50] = 2_000,
    [100] = 1_500,
    [150] = 1_200,
    [200] = 1_700,
    [250] = 1_400,
    [300] = 1_450,
    [350] = 1_500,
    [400] = 1_350,
    [450] = 1_800,
    [500] = 1_700,
    [550] = 2_050,
    [600] = 2_550,
    [650] = 1_300,
    [700] = 1_850,
    [750] = 2_750,
  };

  /// <summary>An empty personal table that still resolves the built-in 16-band equipment baselines.</summary>
  internal static readonly MeltPriorTable Empty = new(new Dictionary<int, (int, long, int)>());

  private readonly Dictionary<int, (int Attempts, long Value, int Items)> _bands;

  private MeltPriorTable(Dictionary<int, (int, long, int)> bands) => _bands = bands;

  /// <summary>The band an ilvl falls in, named by its floor.</summary>
  internal static int BandOf(int ilvl) => ilvl <= 0 ? 0 : ilvl / BandWidth * BandWidth;

  /// <summary>
  /// Rolls the almanac up into bands. Observations with no ilvl (0 or less - mats,
  /// tokens, anything the sheet has no gear level for) are dropped rather than
  /// piled into the lowest band, where they would drag every low-level gear
  /// estimate toward a number that was never about gear.
  /// </summary>
  internal static MeltPriorTable Build(IEnumerable<MeltObservation> observations)
  {
    var bands = new Dictionary<int, (int Attempts, long Value, int Items)>();
    foreach (var o in observations)
    {
      if (o.Ilvl <= 0 || o.Attempts <= 0) continue;
      var band = BandOf(o.Ilvl);
      bands.TryGetValue(band, out var acc);
      bands[band] = (acc.Attempts + o.Attempts, acc.Value + o.YieldValue, acc.Items + 1);
    }
    return new MeltPriorTable(bands);
  }

  /// <summary>How many bands cleared the floor on their own - the log line's operand.</summary>
  internal int SolidBandCount
  {
    get
    {
      var n = 0;
      foreach (var b in _bands.Values) if (b.Attempts >= MinBandAttempts) n++;
      return n;
    }
  }

  /// <summary>
  /// What an equipment item of this ilvl can be expected to melt for: (1) own personal
  /// band >= 5 attempts, (2) widened 3-band personal window >= 5 attempts, or (3) the
  /// built-in 16-band baseline. Returns null for ilvl &lt;= 0 or when a personal band
  /// has enough attempts whose mat yields are all unpriced (0 gil).
  /// </summary>
  internal MeltPrior? For(int ilvl)
  {
    if (ilvl <= 0) return null;
    var band = BandOf(ilvl);

    if (_bands.TryGetValue(band, out var own) && own.Attempts >= MinBandAttempts)
      return Made(band, band + BandWidth - 1, own, widened: false);

    // Widen ONCE to the neighbours, then fall back to the built-in gear baseline.
    var attempts = 0; long value = 0; var items = 0;
    for (var b = band - BandWidth; b <= band + BandWidth; b += BandWidth)
      if (b >= 0 && _bands.TryGetValue(b, out var acc))
        { attempts += acc.Attempts; value += acc.Value; items += acc.Items; }

    if (attempts >= MinBandAttempts)
    {
      var floor = band - BandWidth < 0 ? 0 : band - BandWidth;
      return Made(floor, band + BandWidth * 2 - 1, (attempts, value, items), widened: true);
    }

    var builtInBand = band > MaxBuiltInBandFloor ? MaxBuiltInBandFloor : band;
    return BuiltInBaselines.TryGetValue(builtInBand, out var baseline)
      ? new MeltPrior(baseline, builtInBand, builtInBand + BandWidth - 1, 0, 0, Widened: false, IsBuiltIn: true)
      : null;
  }

  /// <summary>
  /// Equipment-and-desynthability gated lookup so fish, furnishings, and non-desynthable
  /// items never borrow the gear baseline.
  /// </summary>
  internal MeltPrior? For(int ilvl, bool isEquipment, bool isDesynthable)
    => isEquipment && isDesynthable ? For(ilvl) : null;

  private static MeltPrior? Made(int floor, int ceiling, (int Attempts, long Value, int Items) acc, bool widened)
  {
    var per = acc.Value / acc.Attempts;
    return per <= 0 ? null : new MeltPrior(per, floor, ceiling, acc.Attempts, acc.Items, widened);
  }
}
