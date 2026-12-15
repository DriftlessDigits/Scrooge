#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Windows;

/// <summary>
/// Debug-only stepped replay driver for the Desynth preview: when a Round's melt is staged,
/// scans recorded <see cref="SalvageState"/> rows from the replay viewer without requiring the
/// game's desynthesis window to be open.
/// </summary>
internal sealed partial class DesynthPreviewWindow
{
  /// <summary>The Round's melt was staged at the last replay tick (<see cref="ReplayTick"/>).</summary>
  private bool _replayStaged;

  /// <summary>
  /// The recorded desynthesis list as it stood when the melt was staged: a list read before the
  /// stage (an earlier melt's, say) is not this melt's, so the scan waits for a list that differs.
  /// </summary>
  private SalvageState? _replayListAtStaging;

  /// <summary>
  /// The rows were scanned from the recorded list for the melt the Round has staged now. Cleared
  /// when the melt is no longer staged (its run completed, or the Round halted it), so a later melt
  /// scans its own list.
  /// </summary>
  private bool _replayScanned;

  /// <summary>Scrooge's pre-selection as the scan left it, one check per row: what a Run's rows are held against.</summary>
  private bool[] _replayPreselection = [];

  /// <summary>
  /// Scans recorded salvage rows and pre-selects the Desynth pile once a new non-empty
  /// <see cref="SalvageState"/> arrives after the melt is staged, combining refresh and scan into
  /// a single replay step.
  /// </summary>
  internal void ReplayTick()
  {
    if (!Plugin.Accountant.Conductor.MeltStaged)
    {
      _replayStaged = _replayScanned = false;
      _replayListAtStaging = null;
      return;
    }
    var list = Plugin.Game.Salvage;
    if (!_replayStaged)
    {
      _replayStaged = true;
      _replayListAtStaging = list;
    }
    if (_replayScanned || list is not { Rows.Count: > 0 } || SameList(list, _replayListAtStaging)) return;
    Plugin.Accountant.Refresh();
    ScanAfterRefresh();
    SelectMeltPile();
    _replayPreselection = [.. _items.Select(i => i.Selected)];
    _replayScanned = true;
  }

  /// <summary>Two desynthesis lists hold the same filter and the same rows, in order.</summary>
  private static bool SameList(SalvageState a, SalvageState? b)
    => b is not null && a.Category == b.Category && a.Rows.SequenceEqual(b.Rows);

  /// <summary>The hosted body on a replay: drawn once the rows are scanned from the recording, nothing before.</summary>
  private void DrawReplayHosted()
  {
    if (_replayScanned) DrawBody();
  }

  /// <summary>
  /// A melt's Run, made by the replay or heard as the player's press: its rows are what was checked
  /// when it was pressed (the Run melts exactly the checked rows), so the preview's checks are set
  /// to them (already so for a press in this window) and the lines say which rows were changed by
  /// hand against the scan's pre-selection (<see cref="Replaying.MeltChecks"/>). With no rows
  /// scanned it sets nothing and says so.
  /// </summary>
  internal IReadOnlyList<string> ReplayReadying(PlayerChoice.RunMelt melt)
    => _replayScanned
      ? Replaying.MeltChecks.SetToRun(_items, _replayPreselection, melt.Items)
      : Replaying.MeltChecks.SetToRun([], [], melt.Items);

  /// <summary>The preview's own bookkeeping as a peek found it: each row's check, and the protected-run confirmation.</summary>
  internal sealed record PeekChecks(bool[] Checks, bool ConfirmOpen, List<DesynthItem> PendingProtected);

  /// <summary>What a peek puts back when it closes (<see cref="PeekPutBack"/>).</summary>
  internal PeekChecks PeekKeep() => new([.. _items.Select(i => i.Selected)], _confirmModalOpen, [.. _pendingProtected]);

  /// <summary>
  /// Puts the preview's checks and its confirmation flag back as <paramref name="kept"/> holds them,
  /// all or nothing. ImGui's own popup state is not put back (a peek's click on Run with a protected
  /// row checked opens the confirmation popup in ImGui; only the flag returns).
  /// </summary>
  /// <exception cref="InvalidOperationException">The rows were scanned again during the peek, so the checks no longer fit them; nothing is put back.</exception>
  internal void PeekPutBack(PeekChecks kept)
  {
    if (kept.Checks.Length != _items.Count)
      throw new InvalidOperationException(
        $"the melt preview's rows changed during the peek ({kept.Checks.Length} before, {_items.Count} now), so its checks cannot be put back");
    for (var i = 0; i < _items.Count; i++) _items[i].Selected = kept.Checks[i];
    _confirmModalOpen = kept.ConfirmOpen;
    _pendingProtected = [.. kept.PendingProtected];
  }
}
#endif
