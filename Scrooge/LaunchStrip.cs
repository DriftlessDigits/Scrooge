using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>Why the launch control cannot fire. <see cref="None"/> = it can.</summary>
internal enum LaunchBlock
{
  /// <summary>Nothing is in the way - press it.</summary>
  None,
  /// <summary>No stage of the round has anything to do.</summary>
  NothingStaged,
  /// <summary>The turn-in is the only work there is, and the wallet holds none of it.</summary>
  SealWalletFull,
}

/// <summary>The launch control's whole state: can it fire, and what does it say beside itself.</summary>
internal readonly record struct LaunchState(LaunchBlock Block, string Companion)
{
  internal bool CanFire => Block == LaunchBlock.None;
}

/// <summary>
/// THE ONE LAUNCH CONTROL: starts the Round when work is staged and not solely
/// blocked by a completely full seal wallet.
/// Pure and Dalamud-free (linked into the test project).
/// </summary>
internal static class LaunchControl
{
  /// <summary>
  /// Computes the launch control's block state from active stage counts and wallet room.
  /// </summary>
  internal static LaunchState Assess(int armedStages, bool turnInIsTheOnlyWork,
    bool sealWalletFull)
  {
    if (armedStages <= 0)
      return new LaunchState(LaunchBlock.NothingStaged, "nothing staged");
    if (turnInIsTheOnlyWork && sealWalletFull)
      return new LaunchState(LaunchBlock.SealWalletFull, "seal wallet full");
    return new LaunchState(LaunchBlock.None, "");
  }
}

/// <summary>
/// Everything still waiting on the player when a round runs out of stages.
/// </summary>
internal readonly record struct WaitingTally(int Unruled, int Staged)
{
  internal static readonly WaitingTally Clean = new(0, 0);

  internal int Total => Unruled + Staged;

  /// <summary>The book is clean - and only then may the banner say so.</summary>
  internal bool BookIsClean => Total == 0;
}

/// <summary>
/// Completion summary lead, count, and breakdown lines.
/// Pure and Dalamud-free (linked into the test project).
/// </summary>
internal static class RoundBanner
{
  /// <summary>The banner's own sentence, minus the count that carries the numbers.</summary>
  internal static string Lead(in WaitingTally t)
    => t.BookIsClean ? "Round complete - the board is worked." : "Round complete -";

  /// <summary>
  /// The count itself: "7 rows still waiting on you". Empty on a clean book -
  /// there is nothing waiting and nothing to say.
  /// </summary>
  internal static string Count(in WaitingTally t)
    => t.BookIsClean ? "" : $"{t.Total} row{(t.Total == 1 ? "" : "s")} still waiting on you";

  /// <summary>
  /// What the number is made of: "(3 standing flagged, 2 staged)".
  /// </summary>
  internal static string Breakdown(in WaitingTally t)
  {
    if (t.BookIsClean) return "";
    var parts = new List<string>();
    if (t.Unruled > 0) parts.Add($"{t.Unruled} standing flagged");
    if (t.Staged > 0) parts.Add($"{t.Staged} staged");
    return parts.Count > 0 ? $"({string.Join(", ", parts)})" : "";
  }
}
