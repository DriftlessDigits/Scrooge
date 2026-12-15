using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// Per-source row counts and latest timestamps across <see cref="GilSources.Known"/>
/// for the sitrep coverage summary, surfacing capture classes with zero recorded rows.
/// Pure SQL over <see cref="GilSources.Known"/>.
/// </summary>
internal readonly record struct CaptureCoverage(IReadOnlyList<(string Source, long Rows, long? LastTs)> Classes)
{
  internal static CaptureCoverage Read(SqliteConnection connection)
  {
    var seen = new Dictionary<string, (long Rows, long LastTs)>();
    using (var cmd = new SqliteCommand(
      "SELECT source, COUNT(*), MAX(timestamp) FROM transactions GROUP BY source", connection))
    using (var reader = cmd.ExecuteReader())
      while (reader.Read())
        seen[reader.GetString(0)] = (reader.GetInt64(1), reader.GetInt64(2));

    var classes = new List<(string, long, long?)>();
    foreach (var source in GilSources.Known)
      classes.Add(seen.TryGetValue(source, out var s) ? (source, s.Rows, s.LastTs) : (source, 0L, null));
    // A source the registry does not know is a bug worth a line, not a silent drop.
    foreach (var (source, s) in seen.Where(kv => !GilSources.Known.Contains(kv.Key)))
      classes.Add(($"{source}?", s.Rows, s.LastTs));

    return new CaptureCoverage(classes);
  }

  /// <summary>"seen: retainer_sale 2,913 (2h ago), ... | never: teleport, repair, ..."</summary>
  internal string Line(long nowUnix)
  {
    // Catchall is reported as the open chase queue below; CatchallLegacy and
    // PhantomRead are closed/static sets omitted from the live class summary.
    bool isClass((string Source, long Rows, long? LastTs) c) =>
      c.Source != GilSources.Catchall && c.Source != GilSources.CatchallLegacy && c.Source != GilSources.PhantomRead;
    var seen = Classes.Where(c => c.Rows > 0 && isClass(c))
      .Select(c => $"{c.Source} {c.Rows:N0} ({Durations.Ago(nowUnix - c.LastTs!.Value)})");
    var never = Classes.Where(c => c.Rows == 0 && isClass(c)).Select(c => c.Source);
    var neverPart = never.Any() ? $" | never: {string.Join(", ", never)}" : " | every class has fired";
    // The catchall is an open queue: its row count is the chase owed.
    var catchall = Classes.FirstOrDefault(c => c.Source == GilSources.Catchall);
    var chase = catchall.Rows > 0 ? $" | chase: {catchall.Rows:N0} catchall rows to name" : " | catchall is zero";
    return $"seen: {string.Join(", ", seen)}{neverPart}{chase}";
  }
}
