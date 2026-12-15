using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// WHAT SHAPE OF LINE this is, so a banked transcript can be rendered back as the
/// thing it was rather than as a wall of prose.
///
/// <para>The run log draws four different rows - an item's outcome, a run-level
/// marker, a retainer section header, a desynth yield sub-row - and each one reads
/// differently on screen (colour, indent, glyph). <c>outcome</c> cannot carry that
/// distinction because it means a different enum in each case (an
/// <c>ItemOutcome</c> here, a <c>RunEvent</c> there, nothing at all for the other
/// two). So the kind is its own column: without it, a rehydrated transcript could
/// only be rendered as one flat type, and the reload would silently cost the
/// reader every visual cue the live log has.</para>
/// </summary>
internal enum RoundLogKind
{
  /// <summary>One item's outcome line - the commonest row by far.</summary>
  Entry,
  /// <summary>A run-level marker or summary line (start, complete, tallies).</summary>
  Run,
  /// <summary>A retainer section header.</summary>
  RetainerHeader,
  /// <summary>A desynth yield sub-row, rendered indented under its item.</summary>
  Yield,
}

/// <summary>
/// ONE BANKED TRANSCRIPT LINE. The storage-side shape of whatever the run log drew,
/// flattened to columns and stamped with the stage it belongs to.
///
/// <para><see cref="Seq"/> is the ordering and it is the STORE's, not the caller's:
/// a transcript is read back in the order it was written and nothing else about it
/// is ordered (two lines can share a second). <see cref="Stage"/> is the round stage
/// the line came from, which is what makes per-stage durations DERIVABLE - first and
/// last timestamp of a stage's lines - rather than a second set of columns that
/// could disagree with the transcript they summarise.</para>
/// </summary>
internal readonly record struct RoundLogLine(
  long Seq,
  long Ts,
  string Stage,
  RoundLogKind Kind,
  string Outcome,
  string ItemName,
  string Detail);

/// <summary>
/// A BANKED ROUND'S HEADER: when it started, when its Look half finished, and when
/// it ended.
///
/// <para>The durations are the point ("how long did the entire run take"), and they
/// are why this table exists beside the transcript rather than being read off it:
/// the transcript is CAPPED, so on a long round the oldest lines - including the
/// start marker - are dropped, and a start time derived from surviving lines would
/// quietly get later the longer the round ran. The header outlives the cap.</para>
///
/// <para><see cref="LookDoneAt"/> and <see cref="EndedAt"/> are nullable because
/// both are genuinely unknown until they happen: a round holding at the hinge has
/// no end, and a round still pinching has no Look time. Zero would be a time.</para>
/// </summary>
internal readonly record struct RoundRunRow(long Id, long StartedAt, long? LookDoneAt, long? EndedAt);

/// <summary>
/// Schema V40: round headers (<c>round_runs</c>), banked round transcripts
/// (<c>round_log</c>), and the compatibility column <c>decision_cache.lane_median</c>.
///
/// <para><b>round_runs</b> issues the DB rowid that persisted state, transcript lines,
/// and decision-cache rows join to. Follows <c>desynth_runs</c> with <c>started_at</c>,
/// <c>look_done_at</c>, and <c>ended_at</c>.</para>
///
/// <para><b>round_log</b> stores the Round's unified transcript across stages (see
/// <see cref="RunLogCarry{T}"/>) with a 4,000-line delete-oldest cap at write time so
/// multi-resume rounds stay bounded.</para>
///
/// <para><b>decision_cache.lane_median</b> stays on the schema for migration
/// compatibility across existing databases; new writes leave it at default 0.</para>
///
/// <para>Idempotent and Dalamud-free, linked into Scrooge.Tests.</para>
/// </summary>
internal static class RoundLogSchema
{
  internal static void ApplyV40(SqliteConnection connection)
  {
    using (var runs = new SqliteCommand(@"
      CREATE TABLE IF NOT EXISTS round_runs (
        id           INTEGER PRIMARY KEY AUTOINCREMENT,
        started_at   INTEGER NOT NULL,
        look_done_at INTEGER,               -- the checkpoint: reads done, nothing spent
        ended_at     INTEGER                -- completed, abandoned, or superseded
      );", connection))
      runs.ExecuteNonQuery();

    using (var log = new SqliteCommand(@"
      CREATE TABLE IF NOT EXISTS round_log (
        run_id    INTEGER NOT NULL,
        seq       INTEGER NOT NULL,
        ts        INTEGER NOT NULL,
        stage     TEXT    NOT NULL,         -- RoundStage name: per-stage durations DERIVE from these
        kind      TEXT    NOT NULL,         -- RoundLogKind name - which row shape to draw back
        outcome   TEXT    NOT NULL DEFAULT '',
        item_name TEXT    NOT NULL DEFAULT '',
        detail    TEXT    NOT NULL DEFAULT '',
        PRIMARY KEY (run_id, seq),
        FOREIGN KEY (run_id) REFERENCES round_runs(id)
      );", connection))
      log.ExecuteNonQuery();

    // The only read path is "this run's whole transcript, in order", and the only
    // write path appends to the end of it. The primary key already serves both.

    // Schema compatibility column; left at default 0 on new rows.
    SchemaGuards.EnsureColumns(connection, "decision_cache", "lane_median REAL NOT NULL DEFAULT 0");
  }

  /// <summary>
  /// Retention pruning for <c>round_runs</c> and <c>round_log</c>.
  ///
  /// <para>While <see cref="RoundLogStore.RetireAllExcept"/> deletes superseded
  /// transcripts, it stamps headers ended rather than deleting them so round timing
  /// averages keep historical sample size; startup retention prunes headers and any
  /// remaining child rows once older than <paramref name="cutoff"/> to preserve
  /// foreign-key integrity.</para>
  /// </summary>
  internal static int PruneOldRuns(SqliteConnection connection, long cutoff)
  {
    using (var orphans = new SqliteCommand(
      @"DELETE FROM round_log WHERE run_id IN
          (SELECT id FROM round_runs WHERE started_at < @cutoff)", connection))
    {
      orphans.Parameters.AddWithValue("@cutoff", cutoff);
      orphans.ExecuteNonQuery();
    }

    using var runs = new SqliteCommand(
      "DELETE FROM round_runs WHERE started_at < @cutoff", connection);
    runs.Parameters.AddWithValue("@cutoff", cutoff);
    return runs.ExecuteNonQuery();
  }
}

/// <summary>
/// CRUD for round_runs and round_log. Borrowed connection, never disposed - the
/// <see cref="DesynthYieldStore"/> mold, and Dalamud-free for the same reason: the
/// supersede rule and the cap are the two things in this unit most worth proving
/// against real SQL rather than a mock.
/// </summary>
internal sealed class RoundLogStore
{
  private readonly SqliteConnection _connection;

  internal RoundLogStore(SqliteConnection connection) => _connection = connection;

  /// <summary>A Round begins: the row is the identity everything else joins to.</summary>
  internal long StartRun(long startedAt)
  {
    using var cmd = new SqliteCommand(
      @"INSERT INTO round_runs (started_at) VALUES (@started);
        SELECT last_insert_rowid();", _connection);
    cmd.Parameters.AddWithValue("@started", startedAt);
    return (long)(cmd.ExecuteScalar() ?? 0L);
  }

  /// <summary>
  /// The Look half finished - the checkpoint the whole unit is built around. Stamped
  /// ONCE: a resumed round that re-runs a stage must not move the time its reads were
  /// taken, because that time is exactly what the resume line's honesty rests on.
  /// </summary>
  internal void StampLookDone(long runId, long at)
  {
    using var cmd = new SqliteCommand(
      "UPDATE round_runs SET look_done_at = @at WHERE id = @id AND look_done_at IS NULL",
      _connection);
    cmd.Parameters.AddWithValue("@at", at);
    cmd.Parameters.AddWithValue("@id", runId);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// Clears <c>look_done_at</c> when the player triggers Re-Look so the checkpoint
  /// does not quote pre-Re-Look timing and re-arms <see cref="StampLookDone"/>'s
  /// <c>IS NULL</c> guard for the fresh Look completion.
  /// </summary>
  internal void ClearLookDone(long runId)
  {
    using var cmd = new SqliteCommand(
      "UPDATE round_runs SET look_done_at = NULL WHERE id = @id", _connection);
    cmd.Parameters.AddWithValue("@id", runId);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// The Round is over - completed, abandoned, or superseded; the table does not
  /// distinguish, because the duration question does not. Stamped once for the same
  /// reason the Look time is.
  /// </summary>
  internal void EndRun(long runId, long endedAt)
  {
    using var cmd = new SqliteCommand(
      "UPDATE round_runs SET ended_at = @at WHERE id = @id AND ended_at IS NULL",
      _connection);
    cmd.Parameters.AddWithValue("@at", endedAt);
    cmd.Parameters.AddWithValue("@id", runId);
    cmd.ExecuteNonQuery();
  }

  internal RoundRunRow? GetRun(long runId)
  {
    using var cmd = new SqliteCommand(
      "SELECT id, started_at, look_done_at, ended_at FROM round_runs WHERE id = @id", _connection);
    cmd.Parameters.AddWithValue("@id", runId);
    using var reader = cmd.ExecuteReader();
    if (!reader.Read()) return null;
    return new RoundRunRow(reader.GetInt64(0), reader.GetInt64(1),
      reader.IsDBNull(2) ? null : reader.GetInt64(2),
      reader.IsDBNull(3) ? null : reader.GetInt64(3));
  }

  /// <summary>
  /// Retires every banked run except <paramref name="keepRunId"/> when a new Round
  /// starts: deletes prior transcripts and stamps open headers ended.
  ///
  /// <para>Excludes only <paramref name="keepRunId"/> rather than tracking an ID in
  /// config so crashed or orphaned rounds still clean up reliably. Leaves
  /// <c>decision_cache</c> untouched (keyed per item and pruned by
  /// <see cref="DecisionCacheSchema.PruneStale"/>) and keeps <c>round_runs</c> headers
  /// for duration history until <see cref="RoundLogSchema.PruneOldRuns"/>.</para>
  /// </summary>
  internal int RetireAllExcept(long keepRunId, long endedAt)
  {
    using (var wipe = new SqliteCommand("DELETE FROM round_log WHERE run_id <> @keep", _connection))
    {
      wipe.Parameters.AddWithValue("@keep", keepRunId);
      wipe.ExecuteNonQuery();
    }

    using var stamp = new SqliteCommand(
      "UPDATE round_runs SET ended_at = @at WHERE ended_at IS NULL AND id <> @keep", _connection);
    stamp.Parameters.AddWithValue("@at", endedAt);
    stamp.Parameters.AddWithValue("@keep", keepRunId);
    return stamp.ExecuteNonQuery();
  }

  /// <summary>
  /// Appends a finished stage's lines to the transcript, then enforces the cap by
  /// dropping the OLDEST rows - the same rule and the same direction the in-memory
  /// carry uses, so the banked copy and the live one can never be capped differently.
  ///
  /// <para>One transaction: a half-written chapter is worse than an unwritten one,
  /// because the reader cannot tell which it is looking at.</para>
  /// </summary>
  internal void Append(long runId, IReadOnlyList<RoundLogLine> lines)
  {
    if (runId <= 0 || lines.Count == 0) return;

    using var tx = _connection.BeginTransaction();

    long seq;
    using (var next = new SqliteCommand(
      "SELECT COALESCE(MAX(seq), 0) FROM round_log WHERE run_id = @run", _connection, tx))
    {
      next.Parameters.AddWithValue("@run", runId);
      seq = Convert.ToInt64(next.ExecuteScalar());
    }

    foreach (var line in lines)
    {
      using var insert = new SqliteCommand(
        @"INSERT INTO round_log (run_id, seq, ts, stage, kind, outcome, item_name, detail)
          VALUES (@run, @seq, @ts, @stage, @kind, @outcome, @name, @detail)",
        _connection, tx);
      insert.Parameters.AddWithValue("@run", runId);
      insert.Parameters.AddWithValue("@seq", ++seq);
      insert.Parameters.AddWithValue("@ts", line.Ts);
      insert.Parameters.AddWithValue("@stage", line.Stage);
      insert.Parameters.AddWithValue("@kind", line.Kind.ToString());
      insert.Parameters.AddWithValue("@outcome", line.Outcome);
      insert.Parameters.AddWithValue("@name", line.ItemName);
      insert.Parameters.AddWithValue("@detail", line.Detail);
      insert.ExecuteNonQuery();
    }

    using (var trim = new SqliteCommand(
      @"DELETE FROM round_log
        WHERE run_id = @run AND seq <= @cutoff", _connection, tx))
    {
      trim.Parameters.AddWithValue("@run", runId);
      trim.Parameters.AddWithValue("@cutoff", seq - RunLogCap.MaxEntries);
      trim.ExecuteNonQuery();
    }

    tx.Commit();
  }

  /// <summary>
  /// Returns the newest run ID with banked transcript rows, or 0. Because
  /// <see cref="RetireAllExcept"/> wipes prior transcripts when a new round starts,
  /// this returns either the active round or the most recently ended round for restore.
  /// </summary>
  internal long LatestBankedRunId()
  {
    using var cmd = new SqliteCommand(
      "SELECT COALESCE(MAX(run_id), 0) FROM round_log", _connection);
    return Convert.ToInt64(cmd.ExecuteScalar());
  }

  /// <summary>The banked transcript, oldest first - what a reload reads back.</summary>
  internal List<RoundLogLine> Read(long runId)
  {
    var lines = new List<RoundLogLine>();
    if (runId <= 0) return lines;

    using var cmd = new SqliteCommand(
      @"SELECT seq, ts, stage, kind, outcome, item_name, detail
        FROM round_log WHERE run_id = @run ORDER BY seq", _connection);
    cmd.Parameters.AddWithValue("@run", runId);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
      // An unknown kind is a row written by a version that knew a shape this one
      // does not. Reading it as a plain run-level line keeps the sentence and loses
      // only the styling - the transcript is for reading, and refusing to render a
      // line nobody can draw would lose the words too.
      var kind = Enum.TryParse<RoundLogKind>(reader.GetString(3), out var k) ? k : RoundLogKind.Run;
      lines.Add(new RoundLogLine(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
        kind, reader.GetString(4), reader.GetString(5), reader.GetString(6)));
    }
    return lines;
  }
}

/// <summary>
/// THE LOOK HALF'S CHECKPOINT, and the sentence a held Round says when the player
/// comes back to it.
///
/// <para>Pure and Dalamud-free: the caller supplies the marks, the work answers and
/// the clock. Both halves are here because they are one idea - the checkpoint is
/// what makes the sentence sayable.</para>
/// </summary>
internal static class RoundResume
{
  /// <summary>
  /// The reads. Pinch and Recon are the same errand at the same stop (see
  /// <see cref="RoundPlan.Order"/>), and they are the only two stages that spend
  /// nothing - which is the whole definition of the Look half.
  /// </summary>
  internal static readonly RoundStage[] LookStages = { RoundStage.Pinch, RoundStage.Recon };

  /// <summary>
  /// True for Look-half stages (<see cref="RoundStage.Pinch"/> and <see cref="RoundStage.Recon"/>).
  /// Used by the completion handler so only Look completions stamp the Look checkpoint and
  /// later Act completions never advance the Look timestamp.
  /// </summary>
  internal static bool IsLookStage(RoundStage stage)
    => Array.IndexOf(LookStages, stage) >= 0;

  /// <summary>
  /// Is the Look half behind us? A stage counts as behind either because it was
  /// DONE or because it had nothing to do - which is not a leniency, it is the
  /// cursor's own rule (an empty stage is skipped silently and never marked). A
  /// checkpoint that waited for marks would never fire on the commonest good night
  /// of all: a fresh board and a fresh cache, both halves of the Look empty.
  /// </summary>
  internal static bool LookComplete(Func<RoundStage, bool> isDone, Func<RoundStage, bool> hasWork)
  {
    foreach (var stage in LookStages)
      if (!isDone(stage) && hasWork(stage)) return false;
    return true;
  }

  /// <summary>
  /// Formats elapsed seconds using <see cref="RunLogVoice.Age"/>'s rungs with "old"
  /// swapped to "ago" so post staleness and Look timestamps use the same ladder.
  /// </summary>
  internal static string Ago(long seconds)
  {
    var age = RunLogVoice.Age(seconds);
    return age.EndsWith(" old", StringComparison.Ordinal) ? age[..^4] + " ago" : age;
  }

  /// <summary>
  /// Formats the resume status line from the Look age and scoped counts without
  /// threshold gating; Re-Look remains available regardless of age.
  ///
  /// <para><paramref name="cachedDecisions"/> counts fresh decisions banked by this
  /// round and <paramref name="rulingsOwed"/> counts items owed in the active act
  /// queue. <paramref name="lookDone"/> must arrive in the caller's local offset.</para>
  /// </summary>
  internal static string Line(
    DateTimeOffset lookDone, DateTimeOffset now, int cachedDecisions, int rulingsOwed)
  {
    var ago = Ago((long)Math.Max(0, (now - lookDone).TotalSeconds));
    var decisions = $"{cachedDecisions} decision{(cachedDecisions == 1 ? "" : "s")} cached";
    var rulings = $"{rulingsOwed} ruling{(rulingsOwed == 1 ? "" : "s")} owed";
    return $"Board read done {lookDone:H:mm} ({ago}) - {decisions}, {rulings}.";
  }
}
