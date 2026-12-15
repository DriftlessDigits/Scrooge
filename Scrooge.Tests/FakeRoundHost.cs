using Scrooge.Rounds;

namespace Scrooge.Tests;

/// <summary>
/// The Round flow's host as a test holds it: every outside call is written down in order
/// in <see cref="Called"/> ("persist", "refresh all", "flash", "note Recon: ..."), and the
/// sheet answers are settable. Where the player stands is not the host's: the flow asks its
/// <see cref="FakeGame"/>. One per test, nothing static - the tests' own, beside
/// <see cref="FakeActor"/>.
/// </summary>
internal sealed class FakeRoundHost : IRoundHost
{
  /// <summary>Every call the flow made on its host, in order, in plain words.</summary>
  internal List<string> Called { get; } = [];

  /// <summary>The bell's name in the client's language, as the sheet would answer it.</summary>
  public string BellName { get; set; } = "Summoning Bell";

  /// <summary>Seal values by item id; an item not listed has none.</summary>
  internal Dictionary<uint, int> Seals { get; } = [];

  /// <summary>How many times the flow asked to open the Rounds window.</summary>
  internal int RoundsOpened { get; private set; }

  /// <summary>How many times the flow made exactly this call.</summary>
  internal int Count(string call) => Called.Count(c => c == call);

  public void PersistRound() => Called.Add("persist");
  public void RefreshAll() => Called.Add("refresh all");
  public void RefreshBags() => Called.Add("refresh bags");
  public void RefreshListings() => Called.Add("refresh listings");
  public void StampLookDone() => Called.Add("stamp look");
  public void AddRoundNote(RoundStage stage, string note) => Called.Add($"note {stage}: {note}");
  public void NoteInRun(string line) => Called.Add($"run note: {line}");
  public void Flash() => Called.Add("flash");
  public void OpenRounds()
  {
    RoundsOpened++;
    Called.Add("open rounds");
  }
  public void EndRound() => Called.Add("end round");
  public void ResumeRound() => Called.Add("resume");
  public void Say(string line) => Called.Add($"say: {line}");
  public void SayError(string line) => Called.Add($"say error: {line}");
  public void LogDebug(string message) { }
  public void LogError(Exception ex, string message) => Called.Add($"log error: {message}");
  public int? SealValue(uint itemId) => Seals.TryGetValue(itemId, out var s) ? s : null;
}
