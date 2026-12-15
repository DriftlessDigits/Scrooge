using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Rejects dated-evolution chronicles, slice/ticket/capsule tags, and narrative
/// attribution markers inside production C# comments so comments remain concise
/// present-tense truth about current behavior.
/// </summary>
public class CommentHygieneTests
{
  internal sealed record CommentLine(int Line, string Text, int EndLine = 0, bool IsJoinedBlock = false);

  internal sealed record HygieneRule(string Name, Regex Pattern);

  internal sealed record HygieneBreach(string File, int Line, string RuleName, string Text)
  {
    public override string ToString() => $"Scrooge/{File}:{Line} [{RuleName}]: {Text.Trim()}";
  }

  internal static readonly IReadOnlyList<HygieneRule> Rules =
  [
    new("iso-date", new(@"\b20(?:2[4-9]|3\d)-(?:0[1-9]|1[0-2])(?:-(?:0[1-9]|[12]\d|3[01]))?\b", RegexOptions.Compiled)),
    new("month-day-date", new(@"(?<!\d-|[Ss]lots?\s+|[Bb]etween\s+)\b0[1-9]-(?:0[1-9]|[12]\d|3[01])\b", RegexOptions.Compiled)),
    new("late-month-date", new(@"\b(?:log|live|ruled|on|to)\s+(?:10|11|12)-(?:0[1-9]|[12]\d|3[01])\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("round-capsule", new(@"\bround\s+capsules?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("slice-tag", new(@"\bSlice\s+\d", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("field-fire", new(@"\bfield-fire\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("ticket-tag", new(@"\bticket\s+\d", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("ruled-marker", new(@"\bruled\s+(?:20\d{2}|(?:0[1-9]|1[0-2])-(?:0[1-9]|[12]\d|3[01])|Q[1-4]|[A-Z]?\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("movement-tag", new(@"\bMovement\s+\d", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("sf-tag", new(@"\bSF-?P?\d", RegexOptions.Compiled)),
    new("draw-and-drive", new(@"\bDraw\s+and\s+Drive\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("code-shine", new(@"\bcode-shine\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("walk-unit", new(@"\bwalk\s+unit\s+\d", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("review-ruling", new(@"\breview\s+ruling\s+[A-Z]?\d", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("shakeout", new(@"\bshakeout\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    new("drift-attribution", new(@"(?:\b(?:by|from|per)\s+Drift\b|\bDrift(?:'s|\s*:|\s*,|\s+(?:fixed|ruled|added|moved|removed|asked|noted)\b))", RegexOptions.Compiled)),
  ];

  private readonly record struct InterpFrame(bool Verbatim, int RawQuotes, int DollarCount, int BraceDepth);

  /// <summary>
  /// Extracts comment segments line-by-line from <paramref name="source"/>, skipping
  /// regular, verbatim, raw, and interpolated string literals and char literals.
  /// </summary>
  internal static IReadOnlyList<CommentLine> ExtractComments(string source)
  {
    var results = new List<CommentLine>();
    var stack = new Stack<InterpFrame>();
    var line = 1;
    var i = 0;

    void AdvanceNewlineIfAny(ref int idx)
    {
      if (source[idx] == '\n') line++;
    }

    while (i < source.Length)
    {
      // Continue scanning an active string literal when not inside an interpolation hole.
      if (stack.Count > 0 && stack.Peek().BraceDepth == 0)
      {
        var frame = stack.Peek();
        var c = source[i];

        if (frame.DollarCount > 0 && c == '{')
        {
          var count = 0;
          while (i + count < source.Length && source[i + count] == '{') count++;
          if (frame.DollarCount == 1)
          {
            if (count >= 2 && (count % 2 == 0))
            {
              i += count;
              continue;
            }
            if (count % 2 == 1)
            {
              // Skip even escaped pairs first; single trailing brace opens interpolation hole.
              i += count;
              stack.Pop();
              stack.Push(frame with { BraceDepth = 1 });
              continue;
            }
          }
          else
          {
            if (count >= frame.DollarCount)
            {
              i += count;
              stack.Pop();
              stack.Push(frame with { BraceDepth = 1 });
              continue;
            }
            i += count;
            continue;
          }
        }

        if (frame.RawQuotes > 0)
        {
          if (c == '"')
          {
            var q = 0;
            while (i + q < source.Length && source[i + q] == '"') q++;
            i += q;
            if (q >= frame.RawQuotes)
              stack.Pop();
            continue;
          }
          AdvanceNewlineIfAny(ref i);
          i++;
          continue;
        }

        if (frame.Verbatim)
        {
          if (c == '"')
          {
            if (i + 1 < source.Length && source[i + 1] == '"')
            {
              i += 2;
              continue;
            }
            i++;
            stack.Pop();
            continue;
          }
          AdvanceNewlineIfAny(ref i);
          i++;
          continue;
        }

        // Standard string literal.
        if (c == '\\')
        {
          if (i + 1 < source.Length)
          {
            var next = source[i + 1];
            if (next == '\n') line++;
            i += 2;
          }
          else
          {
            i++;
          }
          continue;
        }
        if (c == '"')
        {
          i++;
          stack.Pop();
          continue;
        }
        AdvanceNewlineIfAny(ref i);
        i++;
        continue;
      }

      // Code mode (either top-level or inside an active interpolation expression hole).
      var ch = source[i];

      if (stack.Count > 0)
      {
        var hole = stack.Peek();
        if (ch == '{')
        {
          stack.Pop();
          stack.Push(hole with { BraceDepth = hole.BraceDepth + 1 });
          i++;
          continue;
        }
        if (ch == '}')
        {
          stack.Pop();
          var nextDepth = hole.BraceDepth - 1;
          stack.Push(hole with { BraceDepth = nextDepth });
          i++;
          continue;
        }
      }

      // Single-line comment (// or ///).
      if (ch == '/' && i + 1 < source.Length && source[i + 1] == '/')
      {
        var startLine = line;
        var sb = new StringBuilder();
        while (i < source.Length && source[i] != '\n')
        {
          if (source[i] != '\r') sb.Append(source[i]);
          i++;
        }
        results.Add(new CommentLine(startLine, sb.ToString()));
        continue;
      }

      // Block comment (/* ... */).
      if (ch == '/' && i + 1 < source.Length && source[i + 1] == '*')
      {
        i += 2;
        var blockStartLine = line;
        var curLine = line;
        var sb = new StringBuilder("/*");
        var blockLines = new List<string>();
        while (i < source.Length)
        {
          if (source[i] == '*' && i + 1 < source.Length && source[i + 1] == '/')
          {
            sb.Append("*/");
            i += 2;
            break;
          }
          if (source[i] == '\n')
          {
            var segment = sb.ToString();
            results.Add(new CommentLine(curLine, segment));
            var trimmed = segment.TrimStart();
            if (curLine == blockStartLine && trimmed.StartsWith("/*", StringComparison.Ordinal))
              trimmed = trimmed[2..];
            blockLines.Add(trimmed.TrimStart('*').Trim());
            sb.Clear();
            line++;
            curLine = line;
            i++;
            continue;
          }
          if (source[i] != '\r') sb.Append(source[i]);
          i++;
        }
        if (sb.Length > 0)
        {
          var segment = sb.ToString();
          results.Add(new CommentLine(curLine, segment));
          var trimmed = segment.Trim();
          if (trimmed.EndsWith("*/", StringComparison.Ordinal))
            trimmed = trimmed[..^2];
          blockLines.Add(trimmed.TrimStart('*').Trim());
        }
        if (line > blockStartLine && blockLines.Count > 1)
        {
          var joined = string.Join(" ", blockLines.Where(s => s.Length > 0));
          if (joined.Length > 0)
            results.Add(new CommentLine(blockStartLine, joined, EndLine: line, IsJoinedBlock: true));
        }
        continue;
      }

      // Char literal ('x' or '\'').
      if (ch == '\'')
      {
        i++;
        while (i < source.Length)
        {
          if (source[i] == '\\' && i + 1 < source.Length)
          {
            if (source[i + 1] == '\n') line++;
            i += 2;
            continue;
          }
          if (source[i] == '\'')
          {
            i++;
            break;
          }
          if (source[i] == '\n')
          {
            line++;
            i++;
            break;
          }
          i++;
        }
        continue;
      }

      // String literal prefixes ($, @, or raw quotes """).
      if (ch is '$' or '@' or '"')
      {
        var scan = i;
        var dollars = 0;
        var verbatim = false;
        while (scan < source.Length && (source[scan] == '$' || source[scan] == '@'))
        {
          if (source[scan] == '$') dollars++;
          else verbatim = true;
          scan++;
        }

        if (scan < source.Length && source[scan] == '"')
        {
          var quotes = 0;
          while (scan + quotes < source.Length && source[scan + quotes] == '"') quotes++;
          if (quotes >= 3 && !verbatim)
          {
            stack.Push(new InterpFrame(Verbatim: false, RawQuotes: quotes, DollarCount: dollars, BraceDepth: 0));
            i = scan + quotes;
            continue;
          }
          if (quotes == 2 && !verbatim)
          {
            // Empty standard/interpolated string "".
            i = scan + 2;
            continue;
          }
          stack.Push(new InterpFrame(Verbatim: verbatim, RawQuotes: 0, DollarCount: dollars > 0 ? 1 : 0, BraceDepth: 0));
          i = scan + 1;
          continue;
        }
      }

      if (ch == '\n') line++;
      i++;
    }

    return results;
  }

  internal static IReadOnlyList<HygieneBreach> Scan(string file, string source)
  {
    var breaches = new List<HygieneBreach>();
    var comments = ExtractComments(source);
    var lineMatches = new HashSet<(int Line, string RuleName)>();
    foreach (var comment in comments)
    {
      if (comment.IsJoinedBlock) continue;
      foreach (var rule in Rules)
      {
        if (rule.Pattern.IsMatch(comment.Text))
        {
          breaches.Add(new HygieneBreach(file, comment.Line, rule.Name, comment.Text));
          lineMatches.Add((comment.Line, rule.Name));
        }
      }
    }
    foreach (var comment in comments)
    {
      if (!comment.IsJoinedBlock) continue;
      foreach (var rule in Rules)
      {
        var alreadyCaught = false;
        for (var l = comment.Line; l <= comment.EndLine; l++)
        {
          if (lineMatches.Contains((l, rule.Name)))
          {
            alreadyCaught = true;
            break;
          }
        }
        if (!alreadyCaught && rule.Pattern.IsMatch(comment.Text))
          breaches.Add(new HygieneBreach(file, comment.Line, rule.Name, comment.Text));
      }
    }
    return breaches;
  }

  [Fact]
  public void NoDatedEvolutionMarkersInProductionComments()
  {
    var sourceDir = OrderRuleTests.PluginSourceDir();
    var files = OrderRuleTests.PluginSourceFiles(sourceDir);
    Assert.True(files.Count >= 200, $"Expected at least 200 plugin source files under {sourceDir}, found {files.Count}.");

    var breaches = new List<HygieneBreach>();
    foreach (var file in files)
    {
      var text = File.ReadAllText(Path.Combine(sourceDir, file));
      breaches.AddRange(Scan(file, text));
    }

    Assert.True(breaches.Count == 0,
      $"Found {breaches.Count} dated-evolution/chronicle comment marker(s) across production C# files:\n  "
      + string.Join("\n  ", breaches.Select(b => b.ToString())));
  }

  [Fact]
  public void Scanner_CatchesChronicleMarkersAcrossCommentForms()
  {
    const string sample = """
      namespace Scrooge;
      // Fixed 2026-08-15 edge case
      /// <summary>Introduced in round capsule 7 for Slice 3.</summary>
      var x = 1; // field-fire workaround (ticket 4, ruled 08-15)
      /* Multiline block:
         Movement 2 shakeout note */
      /* Split across lines: round
       * capsule 9 noted by Drift */
      var y = 2; // log 10-18 check and Drift's ruling B1, code-shine, SF-P2, Draw and Drive
      var z = 3; // Fixed 2024-05-01 edge
      """;

    var breaches = Scan("Sample.cs", sample);
    var rulesHit = breaches.Select(b => b.RuleName).ToHashSet(StringComparer.Ordinal);

    Assert.Contains("iso-date", rulesHit);
    Assert.Contains("round-capsule", rulesHit);
    Assert.Contains("slice-tag", rulesHit);
    Assert.Contains("field-fire", rulesHit);
    Assert.Contains("ticket-tag", rulesHit);
    Assert.Contains("ruled-marker", rulesHit);
    Assert.Contains("month-day-date", rulesHit);
    Assert.Contains("movement-tag", rulesHit);
    Assert.Contains("shakeout", rulesHit);
    Assert.Contains("late-month-date", rulesHit);
    Assert.Contains("drift-attribution", rulesHit);
    Assert.Contains("code-shine", rulesHit);
    Assert.Contains("sf-tag", rulesHit);
    Assert.Contains("draw-and-drive", rulesHit);
    Assert.Contains(breaches, b => b.RuleName == "round-capsule" && b.Line == 7);
    Assert.Contains(breaches, b => b.RuleName == "drift-attribution" && b.Line == 8);
    Assert.Contains(breaches, b => b.RuleName == "iso-date" && b.Text.Contains("2024-05-01"));
  }

  [Fact]
  public void Scanner_IgnoresStringLiteralsAndValidPresentTenseComments()
  {
    const string clean = """"
      namespace Scrooge;
      // Patch 7.58 changed World rows; lookups use the active catalog.
      // Retries 10-15 times before backing off.
      // Slots 01-08 ruled by market depth.
      // Drift in venture token stock is reported per day.
      const string url = "https://universalis.app/api/v2/items/2026-08-15";
      const string escaped = "quote \"// 2026-08-15 round capsule 7\" end";
      const string verbatim = @"multiline ""2026-08-15""
      // ticket 4 in verbatim string literal";
      var interp = $"https://host/{(char)'/'}/{(true ? "2026-08-15" : "round capsule 1")}";
      const string logMsg = "V50 migration: 2026-09-05 receipt check // not a comment";
      var raw = """
        // 2026-08-15 round capsule 7 inside raw string
        """;
      """";

    Assert.Empty(Scan("Clean.cs", clean));
  }
}
