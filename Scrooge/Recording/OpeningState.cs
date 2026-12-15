using System;

namespace Scrooge.Recording;

/// <summary>
/// THE OPENING STATE: what the game holds as a recorded Round begins. When a recorded Round
/// begins (fresh, or continued after a reload), every Viewer domain and the Actor's busy flag
/// are read once through the recording doors immediately after <c>round-start</c> (or
/// <c>reloaded</c> plus any <c>settings</c> delta) so replay at the Round's initial moment can
/// answer every domain before the Round performs its first live read.
///
/// <para><b>Through the doors, not beside them</b>: each read goes through the recording Viewer
/// and Actor (live, <c>Plugin.Game</c> and <c>Plugin.Actor</c>), so each domain is written
/// exactly as a first read writes it, in the same shape, and its watch then records only
/// changes, as before. Run by <see cref="CapsuleSlot.Begin"/> after the hold, only with a
/// capsule open: recording off reads nothing.</para>
///
/// <para><b>A read that fails is skipped</b>: said at Warning naming the domain, every other
/// domain is still read, and the Round begins regardless - recording never blocks a press. The
/// skipped domain is then recorded from the Round's first read of it. It acts on
/// nothing: it reads. Dalamud-free and linked into the tests.</para>
/// </summary>
internal static class OpeningState
{
  /// <summary>Every Viewer domain, by its record kind, in the order <see cref="IGame"/> declares them.</summary>
  private static readonly (string Kind, Action<IGame> Read)[] Domains =
  [
    (RecordingGame.GilKind, game => _ = game.Gil),
    (RecordingGame.VentureTokensKind, game => _ = game.VentureTokens),
    (RecordingGame.SealsKind, game => _ = game.Seals),
    (RecordingGame.BagKind, game => _ = game.Bag),
    (RecordingGame.GearsetItemIdsKind, game => _ = game.GearsetItemIds),
    (RecordingGame.RetainersKind, game => _ = game.Retainers),
    (RecordingGame.SalvageKind, game => _ = game.Salvage),
    (RecordingGame.BoardListKind, game => _ = game.BoardList),
    (RecordingGame.GcSupplyTabKind, game => _ = game.GcSupplyTab),
    (RecordingGame.TerritoryKind, game => _ = game.Territory),
    (RecordingGame.ConditionsKind, game => _ = game.Conditions),
    (RecordingGame.WindowsKind, game => _ = game.Windows),
    (RecordingGame.TeleportStatusKind, game => _ = game.TeleportStatus),
    (RecordingGame.TeleportListKind, game => _ = game.TeleportList),
    (RecordingGame.EventObjectsKind, game => _ = game.EventObjects),
    (RecordingGame.PlayerAvailableKind, game => _ = game.PlayerAvailable),
    (RecordingGame.PlayerKind, game => _ = game.Player),
    (RecordingGame.CharacterKind, game => _ = game.Character),
  ];

  /// <summary>
  /// Reads every domain of <paramref name="game"/> once, then <paramref name="actor"/>'s busy
  /// flag - each through its recording door, so each records. Never throws: a read that throws
  /// is said on <paramref name="log"/> at Warning (<see cref="SkippedWarning"/>) and the next is read.
  /// </summary>
  internal static void Record(IGame game, IActor actor, CapsuleLog? log)
  {
    foreach (var (kind, read) in Domains)
      Read(kind, () => read(game), log);
    Read(RecordingActor.BusyKind, () => _ = actor.Busy, log);
  }

  /// <summary>What the Warning says when the begin could not read <paramref name="kind"/>.</summary>
  internal static string SkippedWarning(string kind, Exception error)
    => $"[Capsule] The begin could not read '{kind}' ({error.GetType().Name}: {error.Message}) - the capsule holds it from the Round's first read of it";

  private static void Read(string kind, Action read, CapsuleLog? log)
  {
    try
    {
      read();
    }
    catch (Exception ex)
    {
      log?.Warning(SkippedWarning(kind, ex));
    }
  }
}
