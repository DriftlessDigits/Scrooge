using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Dalamud-side helpers outside <see cref="IGame"/>: Lumina sheet reads (desynth level cap,
/// Challenge Log rows, localized bell name) and summoning bell sightings (acts go through
/// <see cref="LiveActor.InteractWith"/>; live memory reads go through <see cref="IGame"/> /
/// <see cref="LiveGame"/> at <c>Plugin.Game</c>).
/// </summary>
internal static unsafe class GameSafe
{
  /// <summary>
  /// The desynth ladder's top: the highest LevelItem among desynthable items
  /// (Desynth &gt; 0) in the sheet - a skill at or past it can never gain again,
  /// which is the color cascade's Green cap branch. Resolved once per load
  /// (patch data); 0 when the sheet is unavailable, which disables the cap
  /// branch rather than painting everything Green.
  /// </summary>
  private static int? _maxDesynthLevel;

  internal static int MaxDesynthLevel()
  {
    if (_maxDesynthLevel is { } cached) return cached;
    var max = 0;
    try
    {
      foreach (var item in ECommons.DalamudServices.Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>())
      {
        if (item.Desynth > 0 && (int)item.LevelItem.RowId > max)
          max = (int)item.LevelItem.RowId;
      }
    }
    catch { /* sheet unavailable - leave 0, retry next call */ }
    if (max > 0) _maxDesynthLevel = max;
    return max;
  }

  /// <summary>
  /// The Challenge Log's entries on the ContentsNote sheet: every row with an id and a
  /// name, in sheet order - the entry list the watch looks a completion line's name up in.
  /// </summary>
  internal static IEnumerable<Lumina.Excel.Sheets.ContentsNote> ChallengeLogRows()
    => ECommons.DalamudServices.Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.ContentsNote>()
      .Where(r => r.RowId > 0 && !r.Name.IsEmpty);

  // ==========================================================================
  // Reaching for the bell
  // ==========================================================================

  /// <summary>
  /// The EObjName sheet row for the retainer bell (2000401), which is what makes the
  /// name match LOCALIZED rather than English-only: the sheet is served in the client's
  /// own language, so a DE/FR/JP/CN/KR install reads its own literal without a table
  /// here. Matched on NAME rather than on a data id list because the bells are many
  /// objects, not one - every city plaza, inn, housing plot and apartment lobby carries
  /// its own, and an id list would be a maintenance debt that silently stops working in
  /// a zone nobody tested.
  ///
  /// <para><b>Provenance:</b> the row id and the JP fallback literal below are
  /// AutoRetainer's <c>Lang.BellName</c>. Reference, not integration - Scrooge does not
  /// talk to AutoRetainer (standing rule); it simply stops guessing at semantics that
  /// plugin has field-proven across its userbase.</para>
  /// </summary>
  private const uint SummoningBellEObjNameRow = 2000401;

  private static string? _bellName;

  /// <summary>
  /// The bell's name in the client's language, resolved once. A sheet miss falls back
  /// to the EN literal rather than matching nothing - a degraded reach is still better
  /// than a reach that silently never fires. The JP literal AutoRetainer carries beside
  /// it is <see cref="Rounds.RoundLocation.BellNameJp"/> (pure, so the Round's flow reaches it).
  /// </summary>
  internal static string BellName => _bellName ??= ReadBellName();

  private static string ReadBellName()
  {
    try
    {
      if (ECommons.DalamudServices.Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.EObjName>()
            .TryGetRow(SummoningBellEObjNameRow, out var row))
      {
        var name = row.Singular.ToString();
        if (!string.IsNullOrWhiteSpace(name)) return name;
      }
    }
    catch { /* sheet unavailable - fall through to the literal */ }
    return "Summoning Bell";
  }

  /// <summary>
  /// The nearest Summoning Bell to the player at ANY distance, or null when there is
  /// none in the object table (or the player is not loaded). The Viewer answers the
  /// player and the event objects (<see cref="IGame.Player"/>, <see cref="IGame.EventObjects"/>);
  /// this hands the lookup (<see cref="Rounds.RoundLocation.NearestBell"/>) the bell's localized name.
  ///
  /// <para><b>Distance and object rules</b> (matching AutoRetainer's interaction checks;
  /// reference only, never an integration):</para>
  /// <list type="bullet">
  ///   <item>Distance is RAW centre-to-centre with no <c>HitboxRadius</c> subtraction.</item>
  ///   <item>Valid range is 4.6y normally and 6.5y for a <c>HousingEventObject</c>.</item>
  ///   <item>Housing bells use <c>HousingEventObject</c> rather than <c>EventObj</c>.</item>
  /// </list>
  ///
  /// <para><c>IsTargetable</c> is required so non-targetable objects are never picked.
  /// Unbounded on purpose so callers own the range check and can log exact distances.</para>
  /// </summary>
  internal static BellSighting? NearestSummoningBell()
    => Rounds.RoundLocation.NearestBell(Plugin.Game, BellName);

  /// <summary>The nearest bell, but only if the game would honour an interact with it.</summary>
  internal static BellSighting? NearestReachableSummoningBell()
    => NearestSummoningBell() is { InRange: true } s ? s : null;
}
