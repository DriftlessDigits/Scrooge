using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// THE TRANSCRIPT'S CEILING, in one place because it now has two copies to bound.
///
/// <para>The in-memory carry and the banked <c>round_log</c> hold the same lines and
/// must drop the same ones - a live window showing 4,000 lines over a table holding
/// 8,000 would make "the transcript survived the reload" false in the only way that
/// matters, quietly. One const, two readers.</para>
/// </summary>
internal static class RunLogCap
{
  internal const int MaxEntries = 4000;
}

/// <summary>
/// Unified transcript across all stages of a round. Individual runs still construct
/// their own <see cref="RunData"/> (keeping per-run counters and summaries isolated);
/// while <see cref="Holding"/> is true, each finished stage's entries are appended here
/// so the Run Log renders the entire round as one continuous transcript.
///
/// <para>Generic in the entry type so this class stays pure and test-linked while ImGui
/// log types remain in the window layer.</para>
/// </summary>
internal sealed class RunLogCarry<T>
{
  /// <summary>
  /// The transcript's hard ceiling, oldest lines dropped first.
  ///
  /// <para>A round's real transcript is hundreds of lines and this is far above that.
  /// It exists for the case the round model actually permits: a round is held across
  /// halts and resumes with no bound on how many, and a persisted round survives
  /// reloads for up to the staleness ceiling (hours). Without a cap, "leave the round
  /// active and keep resuming" is an unbounded list. With it, the window's worst case
  /// is a fixed and unremarkable amount of memory, and the only thing lost is the top
  /// of a transcript nobody scrolls to.</para>
  /// </summary>
  internal const int MaxEntries = RunLogCap.MaxEntries;

  private readonly List<T> _carried = new();

  /// <summary>The log is accumulating across runs - a round is underway.</summary>
  internal bool Holding { get; private set; }

  /// <summary>Everything carried from finished runs, oldest first.</summary>
  internal IReadOnlyList<T> Entries => _carried;

  /// <summary>
  /// Write-through persistence sink invoked whenever <see cref="Adopt"/> appends a
  /// completed stage's entries, keeping banked <c>round_log</c> rows synchronized
  /// at stage completion boundaries. Null for standalone runs or when storage is down.
  /// </summary>
  internal Action<IReadOnlyList<T>>? WriteThrough { get; set; }

  /// <summary>A round started (or was restored): begin one transcript.</summary>
  internal void Hold()
  {
    _carried.Clear();
    Holding = true;
  }

  /// <summary>
  /// A restored Round's transcript, read back from the bank. Replaces whatever is
  /// carried (a rehydrate happens on a fresh session, so that is nothing) and puts
  /// the carry into Holding without a Hold - which would have cleared the very lines
  /// being restored.
  ///
  /// <para>NOT written through. These lines came FROM the bank; handing them back to
  /// it would append the whole transcript to itself on every reload, and a Round
  /// held across three restarts would read its own first stage four times.</para>
  ///
  /// <para>The cap applies here too, and from the same end: a banked transcript
  /// should never be over-full, but reading one back is the cheapest possible place
  /// to be sure of it.</para>
  /// </summary>
  internal void Rehydrate(IReadOnlyList<T> banked)
  {
    _carried.Clear();
    _carried.AddRange(banked);
    Trim();
    Holding = true;
  }

  /// <summary>
  /// Ends carrying when the round finishes or cancels while preserving carried
  /// entries for review until the next round calls <see cref="Hold"/> or a standalone
  /// run starts. Sets <see cref="Holding"/> false so later runs are not folded in.
  /// </summary>
  internal void Release() => Holding = false;

  /// <summary>The Clear button - always wipes, round or no round.</summary>
  internal void Clear() => _carried.Clear();

  /// <summary>
  /// Fold a finished run's entries into the transcript. A no-op when not holding, so
  /// the standalone path costs nothing and cannot accumulate by accident.
  /// </summary>
  internal void Adopt(IReadOnlyList<T> entries)
  {
    if (!Holding || entries.Count == 0) return;

    _carried.AddRange(entries);
    Trim();
    // Banked AFTER the in-memory fold, deliberately: the transcript the player is
    // looking at is the product, and a sink that throws must not be able to cost him
    // a chapter of it. The sink's own guard decides what a failed bank costs.
    WriteThrough?.Invoke(entries);
  }

  private void Trim()
  {
    var overflow = _carried.Count - MaxEntries;
    if (overflow > 0)
      _carried.RemoveRange(0, overflow);
  }
}
