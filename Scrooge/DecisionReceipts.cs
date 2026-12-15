using System;
using System.Collections.Generic;

namespace Scrooge;

/// <summary>
/// Pure core for decision receipts (no game reads, storage, or statics; linked into
/// <c>Scrooge.Tests</c>). Records one receipt per pricing decision in item-agnostic
/// relative coordinates derived from the live board and lane at decision time.
///
/// <para>Outcomes (time-to-clear or pull/evict closures) are filled later by GilTrack
/// confirmations or reconcilers, never at write time. <see cref="ReceiptGrading"/> scores
/// queue-insertion decisions against these receipts alongside <c>margin_donated</c> to
/// counter survivorship bias on cleared listings.</para>
/// </summary>
internal static class DecisionReceipts
{
  /// <summary>Lifecycle states of a receipt's outcome column.</summary>
  internal enum OutcomeState
  {
    /// <summary>Written, waiting on a sale confirm or a pull. The join is unfilled.</summary>
    Open,
    /// <summary>A GilTrack confirm filled time-to-clear.</summary>
    Cleared,
    /// <summary>An evict/pull closed the listing before it sold - the spot it took never got its test.</summary>
    NeverCleared,
    /// <summary>
    /// The pinch reconciler found the lane absent from a full sell-list read: the
    /// listing left the board while nobody watched (sold offline, expired, or pulled
    /// by another hand). Provisional - a late sale confirm upgrades it to Cleared.
    /// </summary>
    GoneUnobserved,
  }

  // arm_id remains reserved on the schema for future A/B insertion-position experiments.

  /// <summary>
  /// Decision-time inputs read off the live board and lane at pricing time;
  /// <see cref="Compute"/> converts them into item-agnostic relative coordinates.
  /// </summary>
  internal readonly record struct ReceiptInputs(
    long DecidedPrice,          // the price the decision landed on (or the held price)
    double LaneMedian,          // recency-weighted clearing price
    int LaneSampleCount,        // lane confidence: n
    double LaneWeightedAgeDays, // LaneModel.WeightedAgeDays
    double LaneSpread,          // lane confidence: relative spread of evidence (0 when unknown)
    int BoardDepth,             // competing foreign listings on the board
    double? VelocityPerDay,     // sales/day (the window's own span, or packet/community)
    int Quantity,               // this listing's stack size (observational only - Scrooge never splits)
    double? LaneStackNorm,      // typical sale quantity in the lane (observational only)
    double BandLow = 0,         // LaneModel.BandLow - weighted p25 of the window
    double BandHigh = 0,        // LaneModel.BandHigh - weighted p75
    int? QueuePosition = null,  // foreign rows still ahead (cheaper) after listing; 0 = front. Null = not listed (held).
    int ClusterSize = 0,        // foreign rows agreeing with the anchor's neighborhood, itself included
    int? CompetitorPosition = null, // competitor rows still ahead (crashers excluded); 0 = front of cluster line; null when unrecorded or held.
    int? BoardTotal = null,     // total board listing count (x-of-y); null when unavailable; depth < total means censored read.
    long? CrasherFloor = null,  // lowest price among stepped-over crashers, or null if none stepped over.
    long? CrasherCeiling = null,
    long? ClusterFloor = null,  // lowest price in the anchor cluster, or null with no board anchor.
    long? ClusterCeiling = null,
    int? CrowdBehind = null,    // competitor crowd behind a stepped-over crasher pack, or null when none.
    int? SeatAtWrite = null);    // 1-based true seat across all cheaper foreign rows (crashers included); null if never listed.

  /// <summary>
  /// Computed item-agnostic coordinates for a decision receipt. Null values represent
  /// genuinely absent metrics rather than synthetic zeroes. Legacy columns
  /// (<c>position_in_lane</c>, <c>undercut_target_ratio</c>) remain in SQLite untouched
  /// and are left NULL on new inserts.
  /// </summary>
  internal readonly record struct ReceiptCoordinates(
    int BoardDepth,
    double? VelocityPerDay,
    int LaneSampleCount,
    double LaneSpread,
    double LaneWeightedAgeDays,
    double? ForecastClearingDays, // baseline estimate: positions ahead divided by velocity
    int Quantity,
    double? LaneStackNorm,
    // Relative band bounds (p25/median, p75/median) for comparing lane spread and clear
    // accuracy across items of arbitrary price scales.
    double? BandLowRatio,
    double? BandHighRatio,
    // Foreign rows ahead (cheaper) after listing (0 = front, null = held).
    // ClusterSize counts competitors grouped at the anchor.
    int? QueuePosition,
    int ClusterSize,
    // Competitor-only insertion index (excluding stepped-over crashers).
    // Raw queue position remains observational; raw minus competitor measures bait depth.
    int? CompetitorPosition,
    // Total listings reported by the search proxy (BoardDepth < BoardTotal indicates censored read).
    int? BoardTotal = null,
    // Gil price bounds of stepped-over crashers and anchor cluster for receipt readability.
    long? CrasherFloor = null,
    long? CrasherCeiling = null,
    long? ClusterFloor = null,
    long? ClusterCeiling = null,
    // Total competitors standing behind a stepped-over crasher pack, or null when none.
    int? CrowdBehind = null,
    // True 1-based seat bought across all foreign rows (crashers included); null if never listed.
    int? SeatAtWrite = null);

  /// <summary>
  /// Converts decision-time facts into relative coordinates. Returns null ratios when
  /// lane median is zero or absent so thin/held items still capture board and stack facts.
  /// See <see cref="ReceiptCoordinates"/> for field semantics.
  /// </summary>
  internal static ReceiptCoordinates Compute(ReceiptInputs i)
  {
    // Baseline clearing window: expected days until this listing clears if ahead rows
    // clear at observed velocity ((BoardDepth + 1) / sales-per-day), for outcome comparison.
    double? forecast = i.VelocityPerDay is double v && v > 0
      ? (i.BoardDepth + 1) / v
      : null;

    return new ReceiptCoordinates(
      BoardDepth: i.BoardDepth,
      VelocityPerDay: i.VelocityPerDay,
      LaneSampleCount: i.LaneSampleCount,
      LaneSpread: i.LaneSpread,
      LaneWeightedAgeDays: i.LaneWeightedAgeDays,
      ForecastClearingDays: forecast,
      Quantity: i.Quantity,
      LaneStackNorm: i.LaneStackNorm,
      BandLowRatio: i.LaneMedian > 0 && i.BandLow > 0 ? i.BandLow / i.LaneMedian : null,
      BandHighRatio: i.LaneMedian > 0 && i.BandHigh > 0 ? i.BandHigh / i.LaneMedian : null,
      QueuePosition: i.QueuePosition,
      ClusterSize: i.ClusterSize,
      CompetitorPosition: i.CompetitorPosition,
      BoardTotal: i.BoardTotal,
      CrasherFloor: i.CrasherFloor,
      CrasherCeiling: i.CrasherCeiling,
      ClusterFloor: i.ClusterFloor,
      ClusterCeiling: i.ClusterCeiling,
      CrowdBehind: i.CrowdBehind,
      SeatAtWrite: i.SeatAtWrite);
  }

  /// <summary>
  /// Retention helper: keeps the newest <paramref name="keep"/> receipts within one listing
  /// lane <c>(item_id, is_hq, retainer_name)</c> so table growth stays bounded per retainer
  /// listing rather than by time. Given newest-first receipt ids, returns ids beyond the keep window.
  /// </summary>
  internal static List<long> ReceiptsToPrune(IReadOnlyList<long> newestFirstIds, int keep)
  {
    var prune = new List<long>();
    if (keep < 0) keep = 0;
    for (var idx = keep; idx < newestFirstIds.Count; idx++)
      prune.Add(newestFirstIds[idx]);
    return prune;
  }

  /// <summary>
  /// Time-to-clear in whole days from when a receipt's listing was written to when
  /// GilTrack confirmed the sale. Clamped at 0 (a confirm timestamped before the
  /// receipt - clock skew - reads as same-day, never negative).
  /// </summary>
  internal static int TimeToClearDays(long receiptCreatedUnix, long soldAtUnix)
    => Durations.WholeDays(soldAtUnix - receiptCreatedUnix);
}
