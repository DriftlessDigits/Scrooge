#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Windows;

/// <summary>
/// Replay seam for the Rounds window (Debug-only): applies recorded choices through
/// <see cref="Choices"/> and preserves Bench peek reflection signatures
/// (<see cref="PeekOpen"/>, <see cref="PeekClose"/>, <see cref="PeekRows"/>,
/// <see cref="ReplayTurnToCase"/>).
/// </summary>
internal sealed partial class AccountantWindow : Replaying.IChoiceRows
{
  private void ReplayApply(PlayerChoice choice)
  {
    if (_peekKept is not null)
    {
      _peekRefused ??= choice;
      return;
    }
    try
    {
      ApplyChoice(choice);
    }
    catch (Replaying.ReplayGapException)
    {
      // ReplaySession records the gap; the stepper reports it on the next step.
    }
  }

  /// <summary>Makes <paramref name="choice"/> through the window's choice point during replay.</summary>
  internal void ReplayChoose(PlayerChoice choice) => _choices.Make(choice);

  private PeekKept? _peekKept;

  private sealed record PeekKept(string? Selected, string Filter, DesynthPreviewWindow.PeekChecks Melt);

  private PlayerChoice? _peekRefused;

  /// <summary>Opens a Bench peek, selecting <paramref name="rowKey"/> if provided (invoked via reflection by Bench; keep signature stable).</summary>
  internal void PeekOpen(string? rowKey)
  {
    if (_peekKept is not null)
      throw new InvalidOperationException("a peek is open already; close it before the next");
    if (rowKey is not null && !_reviewByKey.ContainsKey(rowKey))
      throw new InvalidOperationException(
        Replaying.ChoiceWords.NoRow(rowKey, _reviewByKey.Select(r => (r.Key, DrawnName(r.Value)))));
    _peekKept = new PeekKept(_selectedKey, _reviewFilter, Plugin.DesynthPreview.PeekKeep());
    _peekRefused = null;
    if (rowKey is null) return;
    _reviewFilter = "";
    _selectedKey = rowKey;
  }

  /// <summary>Closes the active Bench peek and restores selection, filter, and Desynth checks (invoked via reflection by Bench; keep signature stable).</summary>
  internal string? PeekClose()
  {
    if (_peekKept is not { } kept)
      throw new InvalidOperationException("no peek is open to close");
    _peekKept = null;
    var refused = _peekRefused;
    _peekRefused = null;
    _selectedKey = kept.Selected;
    _reviewFilter = kept.Filter;
    Plugin.DesynthPreview.PeekPutBack(kept.Melt);
    return refused is null ? null : Replaying.RoundReplay.Shape(refused);
  }

  /// <summary>Diagnostic dump of all Review and silent bag rows for Bench peek inspection (invoked via reflection by Bench; keep signature stable).</summary>
  internal string[] PeekRows()
  {
    if (_reviewBoard is not { } board)
      throw new InvalidOperationException("the Review screen has not drawn at this record, so there are no Review rows to say");

    var rows = new List<Replaying.TriageWhy.Row>(board.AllRows.Count);
    foreach (var r in board.AllRows)
    {
      var scores = r.Cells.Select(c => c.Score).ToArray();
      var meltGrade = r.Cells[ReviewExits.IndexOf(RoutingExit.Desynth)].MeltGrade;
      var verdict = _liveByKey.TryGetValue(r.Key, out var live) ? live.Routed?.Verdict : null;
      rows.Add(new Replaying.TriageWhy.Row(
        r.Key, DrawnName(r), r.IsStanding, r.Section, r.NeedsEyeKind, r.CurrentExit,
        verdict, scores, meltGrade, r.IsPlayerOverride, r.PastRulingNote));
    }

    foreach (var item in _cache.Items.Where(i => i.Verdict.IsExcluded || i.Verdict.Exit is RoutingExit.Ban or RoutingExit.Hold))
    {
      var key = BoardKeys.Bag(item);
      var scores = new long?[ReviewExits.Columns.Length];
      for (var i = 0; i < scores.Length; i++)
        scores[i] = ReviewExits.ScoreOf(item.Verdict.Scores, ReviewExits.Columns[i]);
      rows.Add(new Replaying.TriageWhy.Row(
        key,
        item.Ilvl > 0 ? $"{Format.Hq(item.Name, item.IsHq)} ilvl {item.Ilvl}" : Format.Hq(item.Name, item.IsHq),
        IsStanding: false,
        Section: null,
        NeedsEyeKind.None,
        item.Pile,
        item.Verdict,
        scores,
        item.MeltGrade,
        item.PlayerOverrode));
    }

    return [.. Replaying.TriageWhy.Say(rows)];
  }

  /// <summary>Single-screen Review has zero page turns, so replay never needs to turn to a case (invoked via reflection by Bench; keep signature stable).</summary>
  internal Replaying.CaseTurn? ReplayTurnToCase(string rowKey) => null;

  /// <inheritdoc/>
  PricingItem Replaying.IChoiceRows.StandingItem(string rowKey)
    => LiveTargetAt(rowKey).Standing?.Item
      ?? throw new InvalidOperationException($"Review row {rowKey} holds no standing item for a verb to name");

  /// <inheritdoc/>
  string? Replaying.IChoiceRows.RowName(string rowKey)
    => _reviewByKey.TryGetValue(rowKey, out var row) ? DrawnName(row) : null;

  private static string DrawnName(ReviewRow row)
    => row.Qualifier.Length > 0 ? $"{row.Name} {row.Qualifier}" : row.Name;
}
#endif
