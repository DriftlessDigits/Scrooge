using System;

namespace Scrooge.Rounds;

/// <summary>
/// Host side-effect and client-sheet seam called by <see cref="RoundFlow"/> for persistence,
/// cache refreshes, run logging, taskbar flashing, chat/log output, and Round termination.
///
/// <para>Live, <see cref="RoundConductor"/> implements this explicitly; tests supply a recording
/// fake and debug replays supply an out-of-game replay host.</para>
///
/// <para>Player position queries go directly through <see cref="RoundLocation"/> on the injected
/// viewer, while client-language sheet reads (<see cref="BellName"/>, <see cref="SealValue"/>)
/// ride here.</para>
/// </summary>
internal interface IRoundHost
{
  // ==========================================================================
  // The outside work
  // ==========================================================================

  /// <summary>Writes the Round's held place to the durable config after a transition.</summary>
  void PersistRound();

  /// <summary>The ledger's whole re-read after a run completion: the bags, the held flags, the listings.</summary>
  void RefreshAll();

  /// <summary>The bag re-read alone (the bags changed under the router).</summary>
  void RefreshBags();

  /// <summary>The listings snapshot re-read.</summary>
  void RefreshListings();

  /// <summary>Stamps the Look checkpoint, if the Look half is behind the Round and it is not yet stamped.</summary>
  void StampLookDone();

  /// <summary>Writes a note once into the Round's transcript, banked under its stage.</summary>
  void AddRoundNote(RoundStage stage, string note);

  /// <summary>Adds a summary line to the run in flight, if there is one.</summary>
  void NoteInRun(string line);

  /// <summary>Flashes the taskbar: the errand stopped needing nothing.</summary>
  void Flash();

  /// <summary>Opens the Rounds window onto the active stop (used when Reprice Listings reaches Review).</summary>
  void OpenRounds();

  /// <summary>The errand ran dry on its own - the conductor's teardown and banner.</summary>
  void EndRound();

  /// <summary>Clears the halt and re-offers the halted stage - the conductor's one resume door.</summary>
  void ResumeRound();

  /// <summary>A chat line, said as written.</summary>
  void Say(string line);

  /// <summary>A chat error line, said as written.</summary>
  void SayError(string line);

  /// <summary>A debug line in the plugin log.</summary>
  void LogDebug(string message);

  /// <summary>An error line in the plugin log, with the exception that caused it.</summary>
  void LogError(Exception ex, string message);

  // ==========================================================================
  // Sheets
  // ==========================================================================

  /// <summary>The summoning bell's name in the client's language (the EObjName sheet), the name the nearest-bell lookup matches.</summary>
  string BellName { get; }

  /// <summary>An item's Grand Company seal value, or null when it has none.</summary>
  int? SealValue(uint itemId);
}
