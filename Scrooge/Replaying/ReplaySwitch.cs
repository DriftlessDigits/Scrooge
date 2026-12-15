#if DEBUG
using System;

namespace Scrooge.Replaying;

/// <summary>
/// THE REPLAY SWITCH: how a host installs the replay doors. A process-wide
/// value (AppContext data under <see cref="Key"/>) names a capsule folder; the plugin's type
/// initializer reads it once while building its get-only doors, so the doors are either the
/// replay ones or the live ones for the whole session and nothing swaps mid-session. The Bench
/// sets it during startup before any plugin type is initialized. Unset, the plugin's doors are
/// the live ones with their recorders. Debug-only: Release builds have no switch to read.
/// </summary>
internal static class ReplaySwitch
{
  /// <summary>The AppContext data name; its value is the capsule folder's full path.</summary>
  internal const string Key = "Scrooge.Replay.Capsule";

  /// <summary>
  /// Optional AppContext data: where the replay stands when it opens - a record's number, or
  /// <c>end</c> for the stream's last record. Unset, it stands on the Round's first record.
  /// </summary>
  internal const string AtKey = "Scrooge.Replay.At";

  /// <summary>The replay the switch names, read whole and stood where <see cref="AtKey"/> says; null when the switch is unset.</summary>
  internal static ReplaySession? Open()
  {
    if (AppContext.GetData(Key) is not string { Length: > 0 } folder) return null;
    var session = ReplaySession.Open(folder);
    switch (AppContext.GetData(AtKey))
    {
      case null or "":
        break;
      case "end":
        session.MoveTo(long.MaxValue);
        break;
      case string at when long.TryParse(at, out var seq):
        session.MoveTo(seq);
        break;
      case var at:
        throw new ArgumentException($"{AtKey} reads '{at}': a record's number or 'end'");
    }
    return session;
  }
}
#endif
