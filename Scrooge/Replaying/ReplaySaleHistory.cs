#if DEBUG
using System.Collections.Generic;
using System.Linq;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// A REPLAY'S SALE HISTORY: a recorded hand-off read back (<see cref="SaleHistoryRecorder"/>),
/// its decision-log line, and the summary line a replay logs for the capsule's hand-offs as a
/// whole (surfaced in replay findings). The replay hands each hand-off to the same processing
/// at its place, so last-sale prices move when they moved live. Debug-only, Dalamud-free and
/// linked into the tests.
/// </summary>
internal static class ReplaySaleHistory
{
  /// <summary>A recorded hand-off, read back as it was written.</summary>
  internal static SaleHistoryRecorder.HandOff Read(CapsuleRecord record)
    => ReplaySession.Payload<SaleHistoryRecorder.HandOff>(record)
      ?? throw new System.InvalidOperationException($"record {record.Seq}: a sale history that reads back as nothing");

  /// <summary>The decision log's line for one hand-off.</summary>
  internal static string Said(SaleHistoryRecorder.HandOff handOff)
  {
    var who = handOff.Retainer is { Length: > 0 } retainer ? retainer : "no retainer named";
    var count = handOff.Sales.Count;
    return $"sale history: {who}, {count} {(count == 1 ? "sale" : "sales")} handed over";
  }

  /// <summary>
  /// What a replay says once about the capsule's hand-offs: with none, that last-sale prices stay
  /// as the Round's book began (the record is missing, or the Round opened no Sale History: the
  /// capsule cannot tell which, so the line says only the fact); with some, how many, and the sit
  /// time they cannot carry.
  /// </summary>
  internal static string Line(IEnumerable<CapsuleRecord> records)
  {
    var count = records.Count(r => r.Door == SaleHistoryRecorder.Door && r.Kind == SaleHistoryRecorder.SaleHistoryKind);
    if (count == 0)
      return $"[Replay] this capsule holds no {SaleHistoryRecorder.Label} record (recorded before that record existed, or the Round opened no retainer's sale history): last-sale prices stay as the Round's book began";
    return $"[Replay] this capsule holds {count} {SaleHistoryRecorder.Label} {(count == 1 ? "record" : "records")}, handed to the sale history's processing at their places; a sale they book keeps the item's earlier sit time (the replay runs no listing snapshot)";
  }
}
#endif
