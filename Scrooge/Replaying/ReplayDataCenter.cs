#if DEBUG
using System;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// A REPLAY'S DATA CENTER: resolves which data center community history queries during replay
/// and formats the diagnostic line for replay findings. Prefers the <see cref="DataCenterRecord"/>
/// recorded at the Round's start (name or refusal) over installed game files, whose sheet
/// layouts or mappings can change across patches. A capsule with no recorded answer falls back
/// to the installed game's files and names the missing record in its diagnostic line.
/// Debug-only, Dalamud-free, and linked into tests; <c>UniversalisHistory.DataCenterName</c>
/// calls this on replay and logs the line once.
/// </summary>
internal static class ReplayDataCenter
{
  /// <summary>
  /// The answer a replay goes on, and its line: <paramref name="recorded"/> when it holds a name
  /// or a refusal; otherwise <paramref name="today"/>'s, asked only then.
  /// </summary>
  internal static (DataCenterRecord.Answer Answer, string Line) Choose(DataCenterRecord.Answer? recorded, Func<DataCenterRecord.Answer> today)
  {
    if (recorded is { Name: { } name })
      return (recorded, $"[Replay] community history asks the data center the Round's begin recorded, {name} (its {DataCenterRecord.Label} record), not today's game files");
    if (recorded is { Refusal: { } refusal })
      return (recorded, $"[Replay] community history is off, as the Round's begin recorded it (its {DataCenterRecord.Label} record): {refusal}");

    var now = today();
    var why = recorded is null ? "recorded before that record existed" : "its begin resolved none";
    var found = now.Name ?? $"none ({now.Refusal ?? "no player loaded yet"})";
    return (now, $"[Replay] this capsule holds no {DataCenterRecord.Label} record ({why}): community history's data center comes from today's game files, {found}");
  }
}
#endif
