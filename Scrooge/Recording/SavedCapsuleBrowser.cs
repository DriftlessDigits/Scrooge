using System;
using System.Collections.Generic;
using System.Linq;
using ECommons.DalamudServices;

namespace Scrooge.Recording;

/// <summary>Snapshot of the automatic and saved capsules rendered by the Settings Advanced section.</summary>
internal sealed record SavedCapsuleView(
  IReadOnlyList<SavedCapsule> Saved,
  bool CanSave,
  string LastStatus,
  string? StatusMessage);

/// <summary>
/// Polls saved capsules on disk (throttled to every 2 seconds while visible), measures
/// installed game data size once per session, and runs Save/Delete actions with status
/// reporting and error logging so UI drawing stays paint-only.
/// </summary>
internal sealed class SavedCapsuleBrowser
{
  private const long PollIntervalMs = 2_000;

  private long? _gameDataBytes;
  private bool _gameDataMeasured;

  private IReadOnlyList<SavedCapsule> _saved = [];
  private LastCapsule? _last;
  private long? _savedReadMs;
  private string? _saveSaid;

  /// <summary>
  /// Returns the current saved-capsule view, refreshing from disk when at least two
  /// seconds have elapsed since the last read, and measuring game data bytes once.
  /// </summary>
  internal SavedCapsuleView Poll(TimeZoneInfo zone)
  {
    var home = RoundRecorder.Home;
    var now = Plugin.Clock.NowMs;
    if (_savedReadMs is not { } read || now - read > PollIntervalMs)
      ReadSaved(home, now);

    if (!_gameDataMeasured)
    {
      _gameDataBytes = GameDataFiles.Bytes();
      _gameDataMeasured = true;
    }

    var holding = Plugin.Recorder.Holding;
    var alreadySaved = _last is { Label: { } last }
      && _saved.Any(s => s.Name == SavedCapsules.NameFor(last.RunId));
    var canSave = _last is { Label: not null } && !holding && !alreadySaved;

    var lastStatus = _last is not { } standing ? SavedCapsules.NothingRecordedWords
      : standing.Label is not { } label ? SavedCapsules.UnreadableLastWords(standing.Unreadable!)
      : holding ? SavedCapsules.RecordingWords(label.RunId)
      : alreadySaved ? SavedCapsules.SavedAlreadyWords(label.RunId)
      : SavedCapsules.LastWords(label, standing.Bytes, _gameDataBytes, GameDataFiles.InstalledVersion(), zone);

    return new SavedCapsuleView(_saved, canSave, lastStatus, _saveSaid);
  }

  /// <summary>Saves the last automatic capsule, records the outcome message, and refreshes the list.</summary>
  internal void SaveLast()
  {
    _saveSaid = SavedCapsules.OutcomeWords(Plugin.Recorder.SaveLast());
    ReadSaved(RoundRecorder.Home, Plugin.Clock.NowMs);
  }

  /// <summary>Deletes one saved capsule by folder name, logging and surfacing any failure, then refreshes.</summary>
  internal void Delete(string name)
  {
    var home = RoundRecorder.Home;
    try
    {
      SavedCapsules.Delete(home, name);
      _saveSaid = null;
    }
    catch (Exception ex)
    {
      Svc.Log.Error(ex, $"[Capsule] Deleting the saved capsule {name} failed");
      _saveSaid = $"{name} could not be deleted: {ex.Message}";
    }
    ReadSaved(home, Plugin.Clock.NowMs);
  }

  private void ReadSaved(string home, long now)
  {
    try
    {
      _saved = SavedCapsules.List(home);
      _last = SavedCapsules.Last(home);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "[Capsule] Reading saved capsules failed");
      _saveSaid ??= $"Saved capsules could not be read: {ex.Message}";
    }
    _savedReadMs = now;
  }
}
