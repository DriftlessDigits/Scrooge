using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Scrooge;

/// <summary>
/// Where an item is sent and why: <c>routing_overrides</c>, <c>routing_receipts</c>
/// and <c>pull_intents</c>.
///
/// <para>A receipt is written when the router rules; an override is written when the
/// player disagrees with it. Keeping both means the router can be graded against the
/// person using it instead of against itself. Pull intents are the queued half - a
/// destination remembered until the item is actually pulled.</para>
/// </summary>
internal static partial class GilStorage
{
  /// <summary>
  /// THE WINDOW A ROUTING RECEIPT SPEAKS FOR. The insert dedupes on it (the same
  /// item/exit inside it is one standing decision re-observed, not a new one) and
  /// the override link below is bounded by it for exactly the same reason - a
  /// ruling can only point at a receipt that was still standing when it was made.
  /// One constant so the two can never drift into disagreeing about what "the
  /// current decision" is.
  /// </summary>
  private const long ReceiptStandingWindowSeconds = 86400;

  /// <summary>
  /// Records a routing override: the router said one thing, the player did
  /// another. Written by the Hawk window when a gated item is checked anyway,
  /// and by the Ledger's bag and standing rows. Confirmations write here too -
  /// the read side is what separates agreement from disagreement.
  ///
  /// <para>Links <see cref="StandingReceiptId"/> so overrides join directly to the
  /// standing routing receipt and scores without heuristic timestamp matching.</para>
  /// </summary>
  internal static void InsertRoutingOverride(uint itemId, bool isHq, int ilvl,
      string routerVerdict, string routerReason, string playerVerdict)
  {
    var now = Plugin.Clock.UnixSeconds();
    using var cmd = new SqliteCommand(
      @"INSERT INTO routing_overrides
          (created_at, item_id, is_hq, ilvl, router_verdict, router_reason, player_verdict, receipt_id)
        VALUES (@now, @iid, @hq, @ilvl, @rv, @reason, @pv, @rid)",
      _connection);
    cmd.Parameters.AddWithValue("@now", now);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
    cmd.Parameters.AddWithValue("@ilvl", ilvl);
    cmd.Parameters.AddWithValue("@rv", routerVerdict);
    cmd.Parameters.AddWithValue("@reason", routerReason);
    cmd.Parameters.AddWithValue("@pv", playerVerdict);
    cmd.Parameters.AddWithValue("@rid", (object?)StandingReceiptId(itemId, isHq, now) ?? DBNull.Value);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// The receipt this ruling is about: the newest one for the variant, inside
  /// <see cref="ReceiptStandingWindowSeconds"/>. Same pick
  /// <see cref="MarkRoutingReceiptOverridden"/> makes when it sets the flag, so
  /// the id and the flag can never name two different rows.
  ///
  /// <para>NULL IS A REAL ANSWER, and the window is what makes it one. Routing
  /// receipts are written by the bag scan only, so a ruling on a standing (listed)
  /// lane the router never evaluated has no receipt behind it - and the newest
  /// receipt for that variant could be weeks old, from the last time the item sat
  /// in the bags. Linking to that row would bank a pointer to scores nobody was
  /// looking at. One indexed point read on a click path, never per frame.</para>
  /// </summary>
  private static long? StandingReceiptId(uint itemId, bool isHq, long now)
  {
    using var cmd = new SqliteCommand(
      @"SELECT id FROM routing_receipts
        WHERE item_id = @iid AND is_hq = @hq AND created_at >= @since
        ORDER BY created_at DESC, id DESC LIMIT 1",
      _connection);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
    cmd.Parameters.AddWithValue("@since", now - ReceiptStandingWindowSeconds);
    return cmd.ExecuteScalar() is long id ? id : null;
  }

  // =========================================================================
  // Routing receipts (V20) - decisions with their alternatives
  // =========================================================================

  /// <summary>
  /// Records one routing decision with the ALTERNATIVE scores on the table when
  /// it was made (the 4.0 scoreboard's counterfactual food). Deduped: the same
  /// (item, hq, exit) within 24h is the same standing decision re-observed on a
  /// refresh, not a new one - one receipt speaks for it. A changed exit (new
  /// evidence flipped the verdict) always writes; verdict stability across
  /// evidence phases is one of the reads this table exists to answer.
  ///
  /// <para>Includes melt score provenance (<paramref name="scores"/>'s
  /// <see cref="MeltGrade"/>) and skillup standing (<paramref name="skillupColor"/>,
  /// null when ineligible) so <c>melt_score</c> carries units alongside its value.</para>
  /// </summary>
  internal static void InsertRoutingReceipt(uint itemId, bool isHq, int ilvl,
    string exit, string reason, bool isReview, string confidenceTier,
    RoutingScores? scores, int sealRate, bool sealRateEmpirical,
    double effectiveSealRate, bool sealDiscounted,
    int? ventureStock, int? weeklyBurn, string evidencePhase,
    DesynthSkillupColor? skillupColor)
  {
    var now = Plugin.Clock.UnixSeconds();
    using (var dupe = new SqliteCommand(
      @"SELECT 1 FROM routing_receipts
        WHERE item_id = @iid AND is_hq = @hq AND exit = @exit AND created_at >= @since
        LIMIT 1",
      _connection))
    {
      dupe.Parameters.AddWithValue("@iid", (long)itemId);
      dupe.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
      dupe.Parameters.AddWithValue("@exit", exit);
      dupe.Parameters.AddWithValue("@since", now - ReceiptStandingWindowSeconds);
      if (dupe.ExecuteScalar() is not null) return;
    }

    using var cmd = new SqliteCommand(
      @"INSERT INTO routing_receipts
          (created_at, item_id, is_hq, ilvl, exit, reason, is_review,
           confidence_tier, list_score, gc_score, melt_score, vendor_score,
           seal_rate, seal_rate_empirical, effective_seal_rate, seal_discounted,
           venture_stock, weekly_burn, evidence_phase, melt_grade, skillup_color)
        VALUES (@now, @iid, @hq, @ilvl, @exit, @reason, @review,
           @tier, @list, @gc, @melt, @vendor,
           @rate, @emp, @effrate, @disc, @stock, @burn, @phase, @grade, @color)",
      _connection);
    cmd.Parameters.AddWithValue("@now", now);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
    cmd.Parameters.AddWithValue("@ilvl", ilvl);
    cmd.Parameters.AddWithValue("@exit", exit);
    cmd.Parameters.AddWithValue("@reason", reason);
    cmd.Parameters.AddWithValue("@review", isReview ? 1 : 0);
    cmd.Parameters.AddWithValue("@tier", confidenceTier);
    cmd.Parameters.AddWithValue("@list", (object?)scores?.List ?? DBNull.Value);
    cmd.Parameters.AddWithValue("@gc", (object?)scores?.Gc ?? DBNull.Value);
    cmd.Parameters.AddWithValue("@melt", (object?)scores?.Melt ?? DBNull.Value);
    cmd.Parameters.AddWithValue("@vendor", (object?)scores?.Vendor ?? DBNull.Value);
    cmd.Parameters.AddWithValue("@rate", sealRate);
    cmd.Parameters.AddWithValue("@emp", sealRateEmpirical ? 1 : 0);
    // The rate the GC score was ACTUALLY computed at, and whether the runway
    // discount was in force - so a receipt reads back without knowing what the
    // threshold and factor knobs were set to that night.
    cmd.Parameters.AddWithValue("@effrate", effectiveSealRate);
    cmd.Parameters.AddWithValue("@disc", sealDiscounted ? 1 : 0);
    cmd.Parameters.AddWithValue("@stock", (object?)ventureStock ?? DBNull.Value);
    cmd.Parameters.AddWithValue("@burn", (object?)weeklyBurn ?? DBNull.Value);
    cmd.Parameters.AddWithValue("@phase", evidencePhase);
    // WHAT THE MELT NUMBER IS, beside the number (V44). An empty grade means the
    // verdict carried no scores at all - the pre-value exits (ban, protection,
    // always-vendor, venture panic), where no comparison ran - and it is written
    // rather than left to the column default so a recorded row can be told from a
    // pre-V44 one. Null colour = the item was not skillup-eligible, which on a row
    // that HAS a grade is a measurement, not a silence.
    cmd.Parameters.AddWithValue("@grade", scores is { } s ? s.MeltGrade.ToString() : "");
    cmd.Parameters.AddWithValue("@color", (object?)skillupColor?.ToString() ?? DBNull.Value);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// Flags the latest receipt for an item as player-overridden (a ruling moved it
  /// off the router's exit).
  ///
  /// <para>Unbounded in time (unlike <see cref="StandingReceiptId"/>): confidence assent
  /// checks flag the newest receipt regardless of age. Thus on variants whose latest
  /// receipt predates the standing window, the flag still updates while the override's
  /// <c>receipt_id</c> remains NULL.</para>
  /// </summary>
  internal static void MarkRoutingReceiptOverridden(uint itemId, bool isHq)
  {
    using var cmd = new SqliteCommand(
      @"UPDATE routing_receipts SET player_overrode = 1
        WHERE id = (SELECT id FROM routing_receipts
                    WHERE item_id = @iid AND is_hq = @hq
                    ORDER BY created_at DESC LIMIT 1)",
      _connection);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// Stamps what ACTUALLY happened onto the latest open receipt for an item -
  /// the executed side of the counterfactual join. Only the newest unexecuted
  /// receipt takes the stamp; older receipts keep their null (decision made,
  /// nothing fired - itself a signal).
  /// </summary>
  internal static void MarkRoutingReceiptExecuted(uint itemId, bool isHq, string action)
  {
    using var cmd = new SqliteCommand(
      @"UPDATE routing_receipts SET executed_action = @action
        WHERE id = (SELECT id FROM routing_receipts
                    WHERE item_id = @iid AND is_hq = @hq AND executed_action IS NULL
                    ORDER BY created_at DESC LIMIT 1)",
      _connection);
    cmd.Parameters.AddWithValue("@action", action);
    cmd.Parameters.AddWithValue("@iid", (long)itemId);
    cmd.Parameters.AddWithValue("@hq", isHq ? 1 : 0);
    cmd.ExecuteNonQuery();
  }

  /// <summary>
  /// The player's most recent persisted override per (item_id, is_hq) paired with its unix timestamp,
  /// stored as dated read-only context on Principle B Review and never auto-applied over fresh routing.
  /// </summary>
  internal static Dictionary<(uint ItemId, bool IsHq), (string PlayerVerdict, long CreatedAt)> GetLatestRoutingRulingsWithDate()
  {
    var rulings = new Dictionary<(uint, bool), (string, long)>();
    using var cmd = new SqliteCommand(
      @"SELECT item_id, is_hq, player_verdict, MAX(created_at)
        FROM routing_overrides
        GROUP BY item_id, is_hq",
      _connection);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
      rulings[((uint)reader.GetInt64(0), reader.GetInt32(1) != 0)] =
        (reader.GetString(2), reader.GetInt64(3));
    return rulings;
  }

  // ==========================================================================
  // Pull intents (V31) - the ruling that survives the retainer->bag crossing
  // ==========================================================================

  /// <summary>
  /// Banks (or re-banks) a pull-for-Melt or pull-for-GC ruling for an item variant.
  /// Written on pull completion so re-staging overwrites with the newest verb.
  /// </summary>
  internal static void UpsertPullIntent(uint itemId, bool isHq, string destination)
    => PullIntentSchema.Upsert(Connection, itemId, isHq, destination, Plugin.Clock.UnixSeconds());

  /// <summary>All unconsumed pull intents, keyed by item variant.</summary>
  internal static Dictionary<(uint ItemId, bool IsHq), string> GetOpenPullIntents()
    => PullIntentSchema.GetOpen(Connection);

  /// <summary>
  /// Stamps an open pull intent consumed once the item is executed or explicitly
  /// overridden in Review. When <paramref name="expectedDestination"/> is set,
  /// only intents for that destination are closed.
  /// </summary>
  internal static void ConsumePullIntent(uint itemId, bool isHq, string? expectedDestination = null)
    => PullIntentSchema.Consume(Connection, itemId, isHq, Plugin.Clock.UnixSeconds(), expectedDestination);
}
