#if DEBUG
using System;
using System.Collections.Generic;

namespace Scrooge.Replaying;

/// <summary>
/// Two texts compared line by line: the Round's transcript against the
/// replay's, or the Round's receipts against the replay's. The longest common run of lines is the
/// agreement; every other line is a difference, named by which side holds it and its line number
/// there - <c>- 12: ...</c> only the Round has, <c>+ 12: ...</c> only the replay has, in reading
/// order. Equal texts have none. Debug-only; Dalamud-free and linked into the tests.
/// </summary>
internal static class LineDiff
{
  /// <summary>The lines only one side holds, in reading order; none when the two agree line for line.</summary>
  internal static IReadOnlyList<string> Differences(IReadOnlyList<string> recorded, IReadOnlyList<string> replayed)
  {
    var n = recorded.Count;
    var m = replayed.Count;
    // agree[i, j]: the longest common run of recorded[i..] and replayed[j..].
    var agree = new int[n + 1, m + 1];
    for (var i = n - 1; i >= 0; i--)
      for (var j = m - 1; j >= 0; j--)
        agree[i, j] = string.Equals(recorded[i], replayed[j], StringComparison.Ordinal)
          ? agree[i + 1, j + 1] + 1
          : Math.Max(agree[i + 1, j], agree[i, j + 1]);

    var differences = new List<string>();
    int a = 0, b = 0;
    while (a < n || b < m)
    {
      if (a < n && b < m && string.Equals(recorded[a], replayed[b], StringComparison.Ordinal))
      {
        a++;
        b++;
      }
      else if (b == m || (a < n && agree[a + 1, b] >= agree[a, b + 1]))
        differences.Add($"- {++a}: {recorded[a - 1]}");
      else
        differences.Add($"+ {++b}: {replayed[b - 1]}");
    }
    return differences;
  }

  /// <summary>A text's lines, its line ends either kind, a final empty line dropped.</summary>
  internal static IReadOnlyList<string> Lines(string text)
  {
    var lines = text.Replace("\r\n", "\n").Split('\n');
    return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
  }
}
#endif
