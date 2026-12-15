using System;

namespace Scrooge.Recording;

/// <summary>
/// THE RESOLVED DATA CENTER: the data center name community history asks Universalis about, as
/// the game resolved it when a recorded Round began. Written once at a begin (fresh or
/// continued) right after the opening state, so replay asks the Round's recorded data center
/// rather than inferring it from current World sheet layouts that may change across patches.
///
/// <para><b>Only the name, not the cache's rows.</b> Every fetch that lands in the community
/// cache is written through to the book (<c>UniversalisHistory.Land</c>), and the capsule's
/// <c>book.db</c> is the book as the Round began, so the rows are already in the capsule; the
/// one fact a book copy cannot carry is which data center the game named then. Recording the
/// rows again would keep two copies of one fact.</para>
///
/// <para><b>An answer, not a moment</b>: written after the begin asked, like the opening state's
/// reads, so to a replay it belongs to <c>round-start</c> (or <c>reloaded</c>). The payload is
/// <see cref="Answer"/>: the name, or null with the refusal <c>HomeDataCenter.Resolve</c> gave,
/// or both null when nothing could be resolved yet (no player loaded). A resolve that throws is
/// skipped and said at Warning, as an opening read is: the Round begins recorded regardless and
/// a replay of it falls back to today's game files, saying so. Dalamud-free and linked into the
/// tests; live, <c>RoundRecorder</c> hands it <c>UniversalisHistory.ResolveFromGame</c>.</para>
/// </summary>
internal static class DataCenterRecord
{
  /// <summary>The record's door: community history's own.</summary>
  internal const string Door = "community";

  /// <summary>The record's kind.</summary>
  internal const string Kind = "data-center";

  /// <summary>The record as the replay's lines and the docs name it: door/kind.</summary>
  internal const string Label = Door + "/" + Kind;

  /// <summary>Whether <paramref name="record"/> is this record (door and kind, as the Actor's busy is matched).</summary>
  internal static bool Is(CapsuleRecord record) => record.Door == Door && record.Kind == Kind;

  /// <summary>What the begin resolved: the data center's name, or why there is none.</summary>
  internal sealed record Answer(string? Name, string? Refusal);

  /// <summary>
  /// Asks <paramref name="resolve"/> once and records its answer when <paramref name="sink"/> has a
  /// capsule open; with none open it asks nothing. Never throws: a resolve that throws is said on
  /// <paramref name="log"/> at Warning (<see cref="SkippedWarning"/>) and nothing is written; a
  /// write that fails goes to the sink's fault path (<see cref="CapsuleWrites.Write(ICapsuleSink, string, string, object?)"/>).
  /// </summary>
  internal static void Record(ICapsuleSink sink, Func<Answer> resolve, CapsuleLog? log)
  {
    if (!CapsuleWrites.IsOpen(sink)) return;
    Answer answer;
    try
    {
      answer = resolve();
    }
    catch (Exception ex)
    {
      log?.Warning(SkippedWarning(ex));
      return;
    }
    CapsuleWrites.Write(sink, Door, Kind, answer);
  }

  /// <summary>What the Warning says when the begin could not resolve the data center.</summary>
  internal static string SkippedWarning(Exception error)
    => $"[Capsule] The begin could not resolve community history's data center ({error.GetType().Name}: {error.Message}) - a replay of this Round resolves it from the game files it runs on";
}
