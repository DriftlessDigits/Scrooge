using System.Numerics;

namespace Scrooge.Windows;

/// <summary>
/// The Scrooge palette - one semantic color per meaning, shared by every
/// window. Push these instead of inline Vector4s so "earned green" and
/// "spent red" are the same green and red everywhere.
/// </summary>
internal static class ScroogeColors
{
  // Money movement
  internal static readonly Vector4 Earned = new(0.45f, 0.85f, 0.45f, 1f); // gil in
  internal static readonly Vector4 Spent  = new(0.95f, 0.35f, 0.35f, 1f); // gil out
  internal static readonly Vector4 Gold   = new(0.98f, 0.80f, 0.35f, 1f); // headline gil, coin glyph, milestones
  internal static readonly Vector4 HqGold = new(1.00f, 0.85f, 0.45f, 1f); // HQ glyph tint

  // State
  internal static readonly Vector4 Warning = new(0.95f, 0.85f, 0.30f, 1f); // needs attention
  internal static readonly Vector4 Amber   = new(1.00f, 0.70f, 0.20f, 1f); // aging data, soft caution
  internal static readonly Vector4 Stale   = new(0.60f, 0.60f, 0.60f, 1f); // stale/expired data
  internal static readonly Vector4 Muted   = new(0.55f, 0.55f, 0.55f, 1f); // secondary text
  internal static readonly Vector4 Info    = new(0.60f, 0.80f, 1.00f, 1f); // summary/info lines
  internal static readonly Vector4 Banned  = new(0.40f, 0.60f, 1.00f, 1f); // ban-list tag
  internal static readonly Vector4 Header  = new(0.90f, 0.80f, 0.55f, 1f); // section headers - counting-house parchment
  internal static readonly Vector4 TextPrimary = new(0.96f, 0.97f, 1.00f, 1f); // high-contrast primary text / active pill text

  // Counting House card surfaces & chart accents
  internal static readonly Vector4 CardBg           = new(0.11f, 0.12f, 0.15f, 0.90f);
  internal static readonly Vector4 CardBorder       = new(0.24f, 0.27f, 0.33f, 0.80f);
  internal static readonly Vector4 CardActiveBorder = new(0.98f, 0.80f, 0.35f, 0.90f);
  internal static readonly Vector4 SurfaceInset     = new(0.08f, 0.09f, 0.11f, 0.95f);
  internal static readonly Vector4 BadgeBg          = new(0.16f, 0.18f, 0.22f, 0.90f);
  internal static readonly Vector4 DangerBorder     = new(0.75f, 0.28f, 0.28f, 0.75f);
  internal static readonly Vector4 PillActiveBg     = new(0.24f, 0.44f, 0.66f, 0.90f);
  internal static readonly Vector4 PillInactiveBg   = new(0.20f, 0.22f, 0.25f, 0.65f);
  internal static readonly Vector4 RowHoverTint     = new(0.24f, 0.44f, 0.66f, 0.14f);
  internal static readonly Vector4 RowSelectedTint  = new(0.24f, 0.44f, 0.66f, 0.26f);
  internal static readonly Vector4 AmberOverlay     = new(1.00f, 0.70f, 0.20f, 0.22f);
  internal static readonly Vector4 GoldFill         = new(0.98f, 0.80f, 0.35f, 0.16f);

  // Live bag & sell-list overlay veils
  internal static readonly Vector4 VeilIncluded     = new(0.20f, 1.00f, 0.20f, 0.35f);
  internal static readonly Vector4 VeilVendor       = new(1.00f, 0.70f, 0.20f, 0.35f);
  internal static readonly Vector4 VeilBanned       = new(1.00f, 0.20f, 0.20f, 0.35f);
  internal static readonly Vector4 BanStripe        = new(1.00f, 0.20f, 0.20f, 0.25f);
  internal static readonly Vector4 CurveFullTint    = new(0.45f, 0.85f, 0.45f, 0.08f);
  internal static readonly Vector4 CurveMeltTint    = new(0.68f, 0.56f, 0.95f, 0.08f);
  internal static readonly Vector4 BarTrack         = new(0.18f, 0.20f, 0.24f, 0.85f);
  internal static readonly Vector4 Lavender         = new(0.68f, 0.56f, 0.95f, 1.00f);

  // Desynth skill-up tags (match the game's desynth color language)
  internal static readonly Vector4 TagRed    = new(0.95f, 0.35f, 0.35f, 1f);
  internal static readonly Vector4 TagYellow = new(0.95f, 0.85f, 0.30f, 1f);
  internal static readonly Vector4 TagGreen  = new(0.45f, 0.85f, 0.45f, 1f);
  internal static readonly Vector4 TagFlag   = new(0.85f, 0.65f, 0.30f, 1f); // protected/flagged items

  /// <summary>The count of protected items standing under a destructive press - a
  /// softer red than <see cref="Spent"/>, because it warns about a click rather than
  /// reporting gil that already left.</summary>
  internal static readonly Vector4 Protected = new(1.00f, 0.45f, 0.45f, 1f);

  /// <summary>Earned for zero-or-positive deltas, Spent for negative.</summary>
  internal static Vector4 ForDelta(long delta) => delta >= 0 ? Earned : Spent;
}
