using Dalamud.Configuration;
using Dalamud.Game.ClientState.Keys;
using System;
using System.Collections.Generic;

namespace Scrooge;

// PriceFloorMode lives in PriceFloor.cs (same namespace) so floor arithmetic and mode stay test-linked together.

/// <summary>
/// Persisted plugin configuration. Serialized to JSON by Dalamud.
/// Default values are used both for new installs and when deserializing
/// older configs that are missing newly added properties.
/// </summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
  public int Version { get; set; } = 0;

  // --- Pricing behavior ---

  /// <summary>Use HQ price when the listed item is HQ.</summary>
  public bool HQ { get; set; } = true;

  /// <summary>
  /// Undercut write style applied at the selected seat. The setter folds legacy or unknown
  /// stored values via <see cref="LegacyUndercutMode"/> during deserialization.
  /// </summary>
  public UndercutMode UndercutMode
  {
    get => _undercutMode;
    set => _undercutMode = LegacyUndercutMode.Fold(value);
  }

  private UndercutMode _undercutMode = FreshConfigDefaults.UndercutMode;

  /// <summary>
  /// Amount to undercut by, in gil. Ignored in every mode except FixedAmount;
  /// other write styles compute their step from the competing price.
  /// </summary>
  public int UndercutAmount { get; set; } = 1;

  /// <summary>
  /// THE QUEUE-CONFIDENCE RAIL. An upward reprice is a move BACKWARD in the queue -
  /// we are putting people in front of us on purpose - and the farther back one
  /// decision puts us, the more confidence it has to be able to show. This clamp
  /// bounds how far back a single step may move us on a single board read.
  ///
  /// <para>When enabled, an upward reprice may not exceed the current listing price
  /// by more than MaxPriceIncreasePercentage in one step (clamping and climbing on
  /// subsequent pinches rather than skipping, so a crushed lane is never frozen).</para>
  /// </summary>
  public bool EnableMaxPriceIncreaseCap { get; set; } = false;

  /// <summary>
  /// How far back in the queue one board read is allowed to move us: the per-pinch
  /// ceiling on an upward step, in percent of the current listing price. One read of
  /// a thinned board is weak evidence, so it buys a bounded move; successive passes
  /// that keep agreeing buy the rest, and the lane climbs the whole way over those
  /// passes rather than in one jump when competition delists.
  /// </summary>
  public float MaxPriceIncreasePercentage { get; set; } = 50.0f;

  /// <summary>Max random undercut in gil when Humanized mode rolls Random Pinch. Range: 1–10.</summary>
  public int HumanizedMaxPinch { get; set; } = 3;

  /// <summary>If true, undercut your own retainer listings too.</summary>
  public bool UndercutSelf { get; set; } = false;

  /// <summary>
  /// The mode half of the one floor law. None disables it (default), Vendor floors at
  /// the counter price, DomanEnclave at twice it. Combined with
  /// <see cref="MinimumListingPrice"/> by <c>PriceFloor.Effective</c> - see there for
  /// the law itself.
  /// </summary>
  public PriceFloorMode PriceFloorMode { get; set; } = FreshConfigDefaults.PriceFloorMode;

  /// <summary>
  /// The player's own half of the one floor law, in gil. Set to 0 to disable (default).
  ///
  /// <para>THE FLOOR IS ONE NUMBER: <c>max(this, PriceFloor.For(mode, vendor))</c>. An
  /// honest ask under it forfeits the List exit - it is never clamped up to reach the
  /// floor, because a clamped ask is a price nobody decided.</para>
  /// </summary>
  public int MinimumListingPrice { get; set; } = FreshConfigDefaults.MinimumListingPrice;

  // --- Lane pricing ---
  // "Listings are what people want; sales are what people paid." The lane
  // (recency-weighted clearing price from settled sales) is the pricing model;
  // the board is positioning only.

  /// <summary>
  /// "Dreamer line" multiplier (persisted property name kept for saved configs).
  /// Listings asking above going rate times this multiplier are flagged as dreamers and
  /// excluded from the competitor census, while remaining valid for the walk to undercut
  /// ahead of.
  /// </summary>
  public float UpwardRepriceMultiplier { get; set; } = 3.0f;

  /// <summary>
  /// Minimum settled sales needed to build a lane. Below this the lane
  /// abstains: hold-and-flag instead of pricing off an unvalidated board.
  /// </summary>
  public int LaneMinHistorySamples { get; set; } = RoutingDefaults.MinHistorySamples;

  /// <summary>
  /// Recency half-life (days) for lane weighting. Default 30d errs conservative
  /// toward holding on slow-moving items.
  /// </summary>
  public float LaneHalfLifeDays { get; set; } = 30f;

  /// <summary>
  /// Percent markup applied over an item's NQ price when pricing an HQ item with no
  /// HQ sales evidence. Clamped 0-100.
  /// </summary>
  public int HqPremiumPercent { get; set; } = 25;

  /// <summary>
  /// Maximum seat depth (foreign listings left ahead) the pricing walk accepts on its
  /// own authority before taking the front of the queue instead.
  /// </summary>
  public int SeatBudget { get; set; } = 4;

  // --- Timing ---

  /// <summary>When enabled, adds a jitter element to simulate human interaction.</summary>
  public bool EnableJitter { get; set; } = FreshConfigDefaults.EnableJitter;

  /// <summary>Random ± variance in ms applied to configurable delays. Slider range: 500–3500.</summary>
  public int JitterMS { get; set; } = 2000;

  /// <summary>Delay before opening the MB price list. Too low = prices fail to load.</summary>
  public int GetMBPricesDelayMS { get; set; } = FreshConfigDefaults.GetMbPricesDelayMs;

  /// <summary>
  /// Initial market-board await window (ms) for <see cref="BoardReadLadder"/>, the
  /// PostPinch hotkey's re-read wait, and recon's inter-item beat. Slow responses
  /// escalate through the ladder's retry windows.
  /// </summary>
  public const int MarketBoardKeepOpenMS = 3000;

  // --- Desynth automation ---

  /// <summary>
  /// Inject randomized 3-8s pauses every 8-15 items during a desynth run
  /// to mimic spontaneous player breaks.
  /// </summary>
  public bool DesynthHumanPauses { get; set; } = true;

  /// <summary>
  /// Base delay between item selections in a desynth run, in ms. Jittered ±400ms
  /// (real floor is Pacing.Jitter's 1 ms; the slider offers 800-4000). 1500 is the
  /// default and a comfortable human pace - there is no enforced floor.
  /// </summary>
  public int DesynthPerActionBaseMs { get; set; } = 1500;

  /// <summary>
  /// Shared ceiling in ms for waits spanning a server round trip (e.g., desynth Confirm
  /// to SalvageResult); UI-local waits keep their own shorter ceilings.
  /// </summary>
  public int ServerRoundTripCeilingMs { get; set; } = 10_000;

  // --- Hotkeys ---

  /// <summary>Enable hotkey to start auto-pinch from the retainer sell list.</summary>
  public bool EnablePinchKey { get; set; } = false;

  public VirtualKey PinchKey { get; set; } = VirtualKey.Q;

  /// <summary>Enable hotkey to auto-pinch when posting a new item.</summary>
  public bool EnablePostPinchkey { get; set; } = true;

  public VirtualKey PostPinchKey { get; set; } = VirtualKey.SHIFT;

  // --- Chat output ---

  public bool ShowErrorsInChat { get; set; } = FreshConfigDefaults.ShowErrorsInChat;

  public bool ShowPriceAdjustmentsMessages { get; set; } = FreshConfigDefaults.ShowPriceAdjustmentsMessages;

  public bool ShowRetainerNames { get; set; } = FreshConfigDefaults.ShowRetainerNames;

  // --- The Ledger (the Round's transcript) ---

  /// <summary>
  /// When enabled, the Ledger opens with each run and collects its lines - the
  /// Round's transcript while a Round is active, or a single run's log otherwise.
  /// Preserves legacy <see cref="EnablePinchRunLog"/> opt-outs during deserialization.
  /// </summary>
  public bool EnableLedger { get; set; } = true;

  /// <summary>
  /// Legacy key for <see cref="EnableLedger"/>, kept nullable so missing JSON keys do not
  /// overwrite the default with false; folded forward once on load and cleared.
  /// </summary>
  public bool? EnablePinchRunLog { get; set; }

  /// <summary>
  /// Rolling average time per item in milliseconds, persisted across runs.
  /// Used for ETA calculation. Updated at the end of each completed run.
  /// </summary>
  public float AvgMsPerItem { get; set; } = 0f;

  /// <summary>
  /// Rolling per-item pace PER ROUND STAGE (keyed by <see cref="RoundStage"/> name),
  /// measured the same way <see cref="AvgMsPerItem"/> is and blended the same way.
  /// The round's stage rail quotes these so an ETA is the stage's OWN measured pace
  /// rather than one blended number standing in for five different errands.
  ///
  /// <para>Empty until a stage has actually run once. A stage with no measurement
  /// says "no timing yet" rather than borrowing a neighbour's number - a rate
  /// nobody measured reads like a rule.</para>
  /// </summary>
  public Dictionary<string, float> AvgMsPerItemByStage { get; set; } = new();

  // --- Gil Tracking ---

  /// <summary>
  /// Number of days before a last sale price is considered stale.
  /// Used in the Hawk Window to dim old price data. Range: 0-100, default 30.
  /// </summary>
  public int StalePriceDays { get; set; } = 30;

  // --- Routing brain ---

  /// <summary>
  /// Fallback seals-to-gil conversion rate for scoring the GC exit until ten stamped
  /// venture returns exist, after which the measured per-player rate takes over.
  /// </summary>
  public int SealToGilRate { get; set; } = FreshConfigDefaults.SealToGilRate;

  // Smooth S-curve valuing GC seals as a function of venture token stock: full at/below
  // FullBelow, zero at/above ZeroAbove, smoothstep between so the token stockpile
  // self-centers around the midpoint. See SealRunway.cs.

  public int SealCurveFullBelow { get; set; } = RoutingDefaults.SealCurveFullBelow;

  public int SealCurveZeroAbove { get; set; } = RoutingDefaults.SealCurveZeroAbove;

  /// <summary>
  /// Ambiguity band, percent. When the winning exit's gil score and the
  /// runner-up land within this band, the item goes to Review with both
  /// reasons instead of a confident guess.
  /// </summary>
  public int RoutingReviewBandPct { get; set; } = RoutingDefaults.ReviewBandPct;

  // Legacy venture tilt threshold superseded by SealCurveFullBelow; RoutingInputs
  // populates RoutingConfig.VentureBandFull from SealCurveFullBelow at runtime.

  public int VentureBandFull { get; set; } = RoutingDefaults.VentureBandFull;

  // Imputed gil value added to desynth candidates for skillup-eligible items so
  // skillups compete directly on score (red rarer than yellow).
  public int SkillupWorthYellow { get; set; } = RoutingDefaults.SkillupWorthYellow;
  public int SkillupWorthRed { get; set; } = RoutingDefaults.SkillupWorthRed;

  // --- Universalis almanac ---

  /// <summary>
  /// Use Universalis (community market data) for two things: home-world
  /// velocity/recency to fill the pace axis for never-sold items, and DC-scope
  /// settled sale history, the going rate's substitute when the item's own
  /// window is thin - it prices only through the write, and only when local
  /// evidence is silent. Consumer only; offline = the
  /// plugin behaves exactly as if this were off.
  /// </summary>
  public bool EnableUniversalis { get; set; } = true;

  /// <summary>Data older than this is treated as NO data (stale = unknown).</summary>
  public int UniversalisTrustDays { get; set; } = 7;

  /// <summary>Cache TTL - velocity moves slowly, so refetch rarely.</summary>
  public int UniversalisCacheTtlHours { get; set; } = 18;

  // --- DTR / server info bar ---

  /// <summary>Show today's gil delta in the server info bar. Click opens the dashboard.</summary>
  public bool EnableDtrToday { get; set; } = true;

  // --- Gil Goals ---
  // Three independent buckets; 0 = that goal is off. Set from the dashboard's
  // Goals tab. Crossings celebrate once per target value - changing a target
  // re-arms it (see GilGoals).

  /// <summary>Bank target per retainer, in gil. Progress reads "N of M retainers at target".</summary>
  public long GoalPerRetainer { get; set; } = 0;

  /// <summary>Walking-around player gil target.</summary>
  public long GoalPlayerGil { get; set; } = 0;

  /// <summary>Total worth target (player + all retainers).</summary>
  public long GoalTotalGil { get; set; } = 0;

  // Celebration bookkeeping - owned by GilGoals, not user-facing.
  public long GoalPlayerCelebratedTarget { get; set; } = 0;
  public long GoalTotalCelebratedTarget { get; set; } = 0;
  public long GoalPerRetainerBaselineTarget { get; set; } = 0;
  public int GoalPerRetainerCelebratedCount { get; set; } = 0;

  /// <summary>Achieved-goal history, newest last.</summary>
  public List<GilGoalRecord> GoalHistory { get; set; } = [];

  /// <summary>
  /// Set of retainer names that are enabled for auto pinch.
  /// If empty or null, all retainers are enabled by default.
  /// If contains ALL_DISABLED_SENTINEL, all retainers are disabled.
  /// </summary>
  public const string ALL_DISABLED_SENTINEL = "__ALL_DISABLED__";
  
  public HashSet<string> EnabledRetainerNames { get; set; } = [];

  /// <summary>True when all retainers are disabled via <see cref="ALL_DISABLED_SENTINEL"/>.</summary>
  internal bool AreAllRetainersDisabled()
    => EnabledRetainerNames is { } set && set.Contains(ALL_DISABLED_SENTINEL);

  /// <summary>True when <paramref name="retainerName"/> is enabled for standing price checks.</summary>
  internal bool IsRetainerEnabled(string retainerName)
    => EnabledRetainerNames is not { } set || (!set.Contains(ALL_DISABLED_SENTINEL) && (set.Count == 0 || set.Contains(retainerName)));

  /// <summary>
  /// List of retainer names that were last fetched from the game.
  /// Used to display retainer selection even when the retainer list is not open.
  /// </summary>
  public List<string> LastKnownRetainerNames { get; set; } = [];

  /// <summary>
  /// Items permanently excluded from the Hawk Window.
  /// Keyed by Lumina item ID. Managed from the Hawk Window and ConfigWindow.
  /// </summary>
  public HashSet<uint> BannedItemIds { get; set; } = [];

  /// <summary>
  /// Items always vendor-sold during hawk runs via "Have Retainer Sell Items".
  /// Keyed by item ID - HQ items stored with +1M offset (e.g., HQ item 4856 = 1004856).
  /// Mutually exclusive with BannedItemIds (per HQ/NQ variant).
  /// </summary>
  public HashSet<uint> AlwaysVendorItemIds { get; set; } = [];

  /// <summary>
  /// When true, items that fail price floor or minimum listing price checks
  /// during hawk runs are vendor-sold instead of skipped.
  /// Only effective when PriceFloorMode is not DomanEnclave.
  /// </summary>
  public bool AutoVendorSellOnPriceCheckFail { get; set; } = false;

  /// <summary>
  /// When true, unanimous Pull &amp; Vendor rows for a retainer are pulled and vendored
  /// inside that retainer's pinch visit rather than waiting as a separate errand.
  /// Mixed or demoted rows still wait for explicit player confirmation.
  /// </summary>
  public bool PinchVendorRider { get; set; } = true;

  /// <summary>
  /// When true, Round runs open all Venture Coffers at the front of the melt stage
  /// (immediately before the bell stage) so unlocked items join the routable pool
  /// before the bell scans and composes rows. Round-context only; standalone manual
  /// desynth never opens coffers.
  /// </summary>
  public bool OpenVentureCoffers { get; set; } = true;

  // --- Round run model ---

  /// <summary>
  /// In-progress Round state persisted across reloads (done/current/halted stages),
  /// or null when no Round is underway. Written on every Round transition and expired if
  /// older than <see cref="RoundStalenessCeilingHours"/>.
  /// </summary>
  public RoundState? Round { get; set; }

  /// <summary>
  /// Summary tally from the most recently completed Round shown on the idle Rounds screen,
  /// or null until a Round finishes. Kept on config so the tally survives report dismissal
  /// and restart; <c>round_runs</c> stores timestamps only (see <see cref="LastRoundTally"/>).
  /// </summary>
  public LastRoundTally? LastRound { get; set; }

  /// <summary>
  /// How old a persisted round may be before restore RETIRES it instead of
  /// trusting it - a half-done round from hours ago is history, not a round.
  /// Seed a few hours; receipts never tune this (it is a sanity ceiling, not a
  /// cadence knob). Floored at 1h on read.
  /// </summary>
  public int RoundStalenessCeilingHours { get; set; } = 4;

  /// <summary>
  /// How long a banked recon decision stays fresh in hours (default 24).
  ///
  /// <para>Shared by both doors: recon scans items whose <c>decision_cache</c> row is
  /// missing or older than this cutoff, and the bell listing stage posts from cache only
  /// within the same cutoff. Clamped to at least 1h by <see cref="ReconFreshness.Cutoff"/>
  /// so bad values fall back to re-reading rather than posting stale prices.</para>
  /// </summary>
  public int ReconFreshHours { get; set; } = 24;

  // --- Legacy persisted keys (migrated on load) ---
  // Read once on first restore via LegacyRoundConfig.Fold, then nulled; nothing writes
  // them. SweepState stays defined so $type deserialization of older configs succeeds.

  /// <summary>Legacy spelling of <see cref="Round"/>; folded forward on load and nulled.</summary>
  public SweepState? Sweep { get; set; }

  /// <summary>
  /// Legacy nullable spelling of <see cref="RoundStalenessCeilingHours"/>; kept nullable so
  /// configs without the key do not overwrite the default with 0.
  /// </summary>
  public int? SweepStalenessCeilingHours { get; set; }

  /// <summary>
  /// Re-pinch floor in hours for the launch fit check (default 2h, clamped at 1h on read):
  /// if a full pinch completed more recently than this, Rounds skips Pinch automatically.
  /// </summary>
  public int RepinchFloorHours { get; set; } = 2;

  // --- Recording ---

  /// <summary>
  /// When enabled, starting a Round records a replay capsule beside the database (book copy,
  /// settings, label, and event stream - see <c>Recording/Capsule.cs</c>). Off by default;
  /// recording never changes Round decisions.
  /// </summary>
  public bool RecordRounds { get; set; } = false;

  /// <summary>
  /// Saves configuration to disk and records updated settings when a recording capsule is
  /// open so replays observe mid-Round setting changes.
  /// </summary>
  public void Save()
  {
    Plugin.PluginInterface.SavePluginConfig(this);
    Plugin.Recorder.SettingsSaved(this);
  }
}