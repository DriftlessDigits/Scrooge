using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Scrooge.Capture.Adapters;

namespace Scrooge;

/// <summary>
/// Parser for Challenge Log completion lines (<c>Challenge log entry "X" complete!</c>).
/// The chat line drives capture rather than the game's per-entry weekly flags because
/// those flags do not load until the player opens the Challenge Log window.
///
/// <para>Progress lines (<c>is almost complete!</c>) and lines with a non-empty sender
/// (player chat) are ignored. Pure and test-pinned; the watch listens across all chat
/// kinds and logs the kind observed.</para>
/// </summary>
internal static class ChallengeLogLine
{
  /// <summary>The name is everything between the outer quotes, straight or curly; a name may carry quotes or apostrophes of its own.</summary>
  private static readonly Regex Complete =
    new("^Challenge log entry [\"“](.+)[\"”] complete!$", RegexOptions.Compiled);

  /// <summary>The entry the completion line names; false for any other line, the progress line included, and for any line with a sender.</summary>
  internal static bool TryParse(string sender, string text, out string name)
  {
    var m = string.IsNullOrWhiteSpace(sender) ? Complete.Match(text.Trim()) : Match.Empty;
    name = m.Success ? m.Groups[1].Value : "";
    return m.Success;
  }
}

/// <summary>
/// THE CHALLENGE LOG'S ENTRIES BY NAME: the sheet's rows keyed on the name the completion line
/// carries. A name two or more rows share cannot say which entry completed, so it is offered
/// none (<see cref="Shared"/>, named once at load). The key folds curly apostrophes and quotes
/// to straight ones, so the sheet's spelling and the chat line's need not agree on them.
/// </summary>
internal sealed class ChallengeLogIndex
{
  private readonly Dictionary<string, ChallengeLogEntry> _byName;
  private readonly HashSet<string> _shared;

  /// <summary>Keys every entry by its folded name; names more than one entry carries go to <see cref="Shared"/> and are found by none.</summary>
  internal ChallengeLogIndex(IEnumerable<ChallengeLogEntry> entries)
  {
    var groups = entries.GroupBy(e => Key(e.Name)).ToList();
    var shared = groups.Where(g => g.Skip(1).Any()).ToList();
    _byName = groups.Except(shared).ToDictionary(g => g.Key, g => g.Single());
    _shared = shared.Select(g => g.Key).ToHashSet();
    Shared = shared.Select(g => g.First().Name).Order().ToList();
  }

  /// <summary>How many entries a line can name: every entry whose name is its own.</summary>
  internal int Count => _byName.Count;

  /// <summary>The names two or more sheet rows share, as the sheet spells them, in order; a line naming one is offered none.</summary>
  internal IReadOnlyList<string> Shared { get; }

  /// <summary>True when <paramref name="name"/> is one of the <see cref="Shared"/> names.</summary>
  internal bool IsShared(string name) => _shared.Contains(Key(name));

  /// <summary>The one entry by this name; null when no entry carries it, or more than one does.</summary>
  internal ChallengeLogEntry? Find(string name) => _byName.TryGetValue(Key(name), out var e) ? e : null;

  /// <summary>The name as both sides compare it: trimmed, curly apostrophes and quotes folded to straight ones.</summary>
  private static string Key(string name) => name.Trim()
    .Replace('’', '\'').Replace('‘', '\'')
    .Replace('“', '"').Replace('”', '"');
}
