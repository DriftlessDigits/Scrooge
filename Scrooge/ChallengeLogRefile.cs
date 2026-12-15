using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// V61: re-files historical Challenge Log payouts as <c>challenge_log</c> based on their
/// observable transaction signatures:
/// <list type="bullet">
/// <item>"Venture Capital" (entry 33, 1,000 gil): paid at the summoning bell on the tenth
/// venture return, previously matched as <c>retainer_transfer</c> with a kind-62
/// <c>You obtain</c> line at <c>OccupiedSummoningBell</c>.</item>
/// <item>"My Big Break" (entry 72, 2,000 gil): paid on the fifth desynthesis, previously
/// booked to <c>catchall</c> with a kind-57 <c>You obtain</c> crystal/cluster line.</item>
/// </list>
/// Each entry pays at most once per reset week (Tuesday 08:00 UTC), so only the first
/// matching row per entry per reset week is re-filed; the original witness context is
/// preserved behind a V61 prefix.
///
/// <para>Dalamud-free, linked into <c>Scrooge.Tests</c>. <see cref="GilStorageBootstrap"/>
/// owns the version gate and logging; re-running is a no-op once rows are re-filed.</para>
/// </summary>
internal static class ChallengeLogRefile
{
  /// <summary>The first weekly reset after the unix epoch: Tuesday 1970-01-06 08:00 UTC.</summary>
  internal const long ResetAnchor = 460_800;

  internal const long Week = 604_800;

  /// <summary>Entry 33, 1,000 when a retainer's tenth venture of the week returns.</summary>
  internal const string VentureCapital = "Venture Capital";

  /// <summary>Entry 72, 2,000 on the fifth desynthesis of the week.</summary>
  internal const string MyBigBreak = "My Big Break";

  /// <summary>One re-filed row: its id, the source it left, the names it carried, the entry it now names.</summary>
  internal readonly record struct Refiled(long Id, string From, string Counterparty, string RetainerName, string Entry, long Amount);

  private const string Candidates = @"
    WITH cand AS (
      SELECT id, source, amount, context, counterparty, retainer_name,
        CASE
          WHEN source = 'retainer_transfer' AND amount = 1000
            AND context LIKE 'chat [62] You obtain %' AND context LIKE '%OccupiedSummoningBell%' THEN @ventureCapital
          WHEN source = 'catchall' AND amount = 2000
            AND context LIKE 'chat [57] You obtain %'
            AND (context LIKE '%crystal%; territory%' OR context LIKE '%cluster%; territory%') THEN @myBigBreak
        END AS entry,
        (timestamp - @anchor) / @week AS reset_week
      FROM transactions
      WHERE direction = 'earned'
    ),
    firsts AS (
      SELECT MIN(id) AS id FROM cand WHERE entry IS NOT NULL GROUP BY entry, reset_week
    )
    SELECT cand.id, cand.source, cand.counterparty, cand.retainer_name, cand.entry, cand.amount FROM cand JOIN firsts ON firsts.id = cand.id ORDER BY cand.id;";

  /// <summary>
  /// Re-files every first-of-the-week payout of the two entries; returns each row it moved, with
  /// what it carried before. The counterparty becomes the entry and the retainer name is
  /// cleared - a bell-rule row named the retainer at the bell, which paid nothing.
  /// </summary>
  internal static List<Refiled> ApplyV61(SqliteConnection connection)
  {
    var rows = new List<Refiled>();
    using (var find = new SqliteCommand(Candidates, connection))
    {
      find.Parameters.AddWithValue("@anchor", ResetAnchor);
      find.Parameters.AddWithValue("@week", Week);
      find.Parameters.AddWithValue("@ventureCapital", VentureCapital);
      find.Parameters.AddWithValue("@myBigBreak", MyBigBreak);
      using var r = find.ExecuteReader();
      while (r.Read())
        rows.Add(new Refiled(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5)));
    }

    foreach (var row in rows)
    {
      using var update = new SqliteCommand(
        @"UPDATE transactions
          SET source = 'challenge_log', counterparty = @entry, retainer_name = '',
              context = 'V61 re-file (' || @entry || '): ' || context
          WHERE id = @id;",
        connection);
      update.Parameters.AddWithValue("@entry", row.Entry);
      update.Parameters.AddWithValue("@id", row.Id);
      update.ExecuteNonQuery();
    }
    return rows;
  }
}
