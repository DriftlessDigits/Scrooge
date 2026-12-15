using System;
using System.Linq;
using System.Text;

namespace Scrooge;

/// <summary>
/// /scrooge sitrep - the one-paste diagnostic dump. Everything
/// a debugging session opens with (version/build, config posture, board
/// freshness, venture state, run states, DB counts) assembled into a single
/// clipboard-ready block, so "paste me a sitrep" replaces twenty questions.
/// Every section guards independently: a broken read reports itself inline and
/// the rest of the dump still arrives - a diagnostic that dies mid-diagnosis
/// is the disease it exists to cure.
/// </summary>
/// <summary>
/// The scalars the dump quotes, read in one pass by
/// <see cref="GilStorage.ReadSitrepCounts"/>.
/// </summary>
internal readonly record struct SitrepCounts(
  long Listings,
  long ListingsValue,
  long VentureTokens,
  long RoutingReceipts,
  long ReceiptsExecuted,
  long ReceiptsOverridden,
  long Overrides,
  long OpenFlags,
  long DesynthRuns,
  long MarketEvents);

internal static class Sitrep
{
  internal static string Build()
  {
    var sb = new StringBuilder(1024);
    var now = Plugin.Clock.UtcNow;

    // Lazy, not eager: every section still guards independently (a broken read
    // reports itself inline and the rest of the dump arrives), and a Lazy that
    // faulted rethrows into whichever section asks next - so the three sections
    // that need counts each say so, off ONE database pass.
    var counts = new Lazy<SitrepCounts>(GilStorage.ReadSitrepCounts);

    sb.AppendLine($"=== Scrooge sitrep {now.ToLocalTime():yyyy-MM-dd HH:mm} ===");

    Section(sb, "build", () =>
      $"v{typeof(Plugin).Assembly.GetName().Version} - {BuildStamp.Line}");

    Section(sb, "config", () =>
    {
      var c = Plugin.Configuration;
      return $"run transcript {(c.EnableLedger ? "ON" : "OFF")}, skillup worth {c.SkillupWorthYellow:N0}/{c.SkillupWorthRed:N0}, "
           + $"desynth base {c.DesynthPerActionBaseMs}ms, server ceiling {c.ServerRoundTripCeilingMs}ms";
    });

    // Routing drivers: live empirical seal rate (or config fallback), S-curve anchors,
    // review band, price floor, and always-vendor count used by routing decisions.
    Section(sb, "routing", () =>
    {
      var c = Plugin.Configuration;
      int? measured = null;
      try { measured = VentureReturns.EmpiricalSealToGilRate(); }
      catch { /* storage unavailable - the fallback wording below is then true */ }
      var sealRate = measured is int m
        ? $"seal rate {m} gil/seal (measured from venture returns; config fallback {c.SealToGilRate})"
        : $"seal rate {c.SealToGilRate} gil (placeholder; nothing measured yet)";
      return sealRate + ", "
           + $"seal curve full<={c.SealCurveFullBelow:N0} zero>={c.SealCurveZeroAbove:N0} tokens, "
           + $"review band {c.RoutingReviewBandPct}%, "
           + $"floor {c.PriceFloorMode} (minimum {c.MinimumListingPrice:N0}), "
           + $"always-vendor {c.AlwaysVendorItemIds.Count} items";
    });

    // FIRST, because it is the answer to "why is every other line broken". Storage
    // fails CLOSED now: a failed migration leaves no connection at all rather than a
    // half-climbed one, so the sections below throw honestly - and this line says why.
    Section(sb, "storage", () => GilStorage.StorageAvailable
      ? "open"
      : "UNAVAILABLE - the database failed to open or migrate this session (see the log); every read below is dead");

    Section(sb, "board", () =>
    {
      var lastScan = GilStorage.GetLastFullScanTime();
      // Two ripeness clocks matching the dashboard readout (pinch scan + recon bank).
      var banked = GilStorage.GetDecisionCacheBankTimes();
      var reconAt = banked.Count > 0 ? banked.Values.Max() : 0L;
      var ripeness = RipenessSensors.HeaderClocks(
        lastScan, now.ToUnixTimeSeconds(), reconAt, banked.Count);
      // Standing book headline from StandingBookFeed, matching the dashboard readout.
      var book = StandingBookFeed.Read(counts.Value.ListingsValue, lastScan);
      var age = lastScan > 0 ? now.ToUnixTimeSeconds() - lastScan : (long?)null;
      return $"{ripeness}; {counts.Value.Listings} listings at last look, "
           + StandingBook.Headline(book.Value, book.BookKept, age);
    });

    Section(sb, "venture", () =>
    {
      var tokens = counts.Value.VentureTokens;
      var burn = GilStorage.MeasureWeeklyVentureBurn();
      return burn is int wb
        ? $"{tokens:N0} tokens, burn {wb:N0}/wk"
        : $"{tokens:N0} tokens, burn unmeasured (needs 6.5d of snapshots)";
    });

    Section(sb, "universalis", () =>
      $"{UniversalisStats.PendingCount} stats fetches pending");

    // Include all run orchestrators (including recon with its stall watchdog).
    Section(sb, "runs", () =>
      $"desynth {(Plugin.DesynthOrchestrator.IsRunning ? "RUNNING" : "idle")}, "
      + $"gc turn-in {(Plugin.GcTurnIn.IsRunning ? "RUNNING" : "idle")}, "
      + $"standing listings {(Plugin.StandingOrchestrator.IsRunning ? "RUNNING" : "idle")}, "
      + $"recon {(Plugin.PinchHost.ReconRunning ? "RUNNING" : "idle")}");

    // Desynth skill ladder top and per-class levels.
    Section(sb, "desynth skill", () =>
    {
      var top = GameSafe.MaxDesynthLevel();
      var skills = string.Join(", ", DesynthInventoryScanner.ClassJobAbbrev
        .OrderBy(kv => kv.Key)
        .Select(kv => $"{kv.Value} {Plugin.Game.DesynthLevel(kv.Key):0.##}"));
      return $"ladder top {top}; {skills}";
    });

    Section(sb, "db", () =>
    {
      var c = counts.Value;
      return $"routing receipts {c.RoutingReceipts} ({c.ReceiptsExecuted} executed, {c.ReceiptsOverridden} overridden), "
           + $"overrides {c.Overrides}, open flags {c.OpenFlags}, desynth runs {c.DesynthRuns}, market events {c.MarketEvents}";
    });

    // Database size and per-table footprint breakdown.
    Section(sb, "footprint", () => DbFootprint.Read(GilStorage.Connection, GilStorage.DbPath).Line());

    // Capture coverage summary across capture classes and latest landing timestamps.
    Section(sb, "captures", () => CaptureCoverage.Read(GilStorage.Connection).Line(now.ToUnixTimeSeconds()));
    Section(sb, "witness", () => SaleAudit.Read(GilStorage.Connection).Line(now.ToUnixTimeSeconds()));
    // Its own line, ahead of the audit, so a failed audit read cannot hide it.
    if (!GilWitness.Live) sb.AppendLine("wallet: WITNESS DOWN - the gil book is blind");
    Section(sb, "wallet", () => WalletAudit.Read(GilStorage.Connection).Line(now.ToUnixTimeSeconds()));
    Section(sb, "contests", () => $"{GilTracker.Seam.Arbiter.Contests} this session");

    return sb.ToString();
  }

  /// <summary>One guarded line: "name: value" or "name: <read failed: reason>".</summary>
  private static void Section(StringBuilder sb, string name, Func<string> read)
  {
    string value;
    try { value = read(); }
    catch (Exception ex) { value = $"<read failed: {ex.Message}>"; }
    sb.Append(name).Append(": ").AppendLine(value);
  }
}
