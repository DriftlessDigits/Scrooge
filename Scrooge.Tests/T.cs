namespace Scrooge.Tests;

/// <summary>
/// Input factories. Defaults describe the least interesting item alive:
/// marketable equipment, no evidence of anything, unvendorable — each test
/// states only the facts that matter to it.
/// </summary>
internal static class T
{
  /// <summary>Default config: review band 15%, venture bands 1250/750/500.</summary>
  public static RoutingConfig Cfg(int? reviewBandPct = null) => new()
  {
    RoutingReviewBandPct = reviewBandPct ?? 15,
  };

  public static RoutingBatch Batch(int? stock = null, int sealRate = 25,
    bool empirical = false, RoutingConfig? cfg = null) => new()
  {
    VentureStock = stock,
    SealToGilRate = sealRate,
    SealRateEmpirical = empirical,
    Rules = cfg ?? new RoutingConfig(),
    NowUnix = BatchNowUnix,
  };

  /// <summary>The fixed instant every test batch is stamped at (2026-09-15 00:00 UTC). The pure rules never read it; Collect does.</summary>
  public const long BatchNowUnix = 1_789_430_400;

  public static RoutingItemInputs Gear(
    int vendor = 0,
    (int Price, long Timestamp, int? SoldAfterDays)? sale = null,
    int? saleAgeDays = null,
    long? melt = null,
    MeltPrior? meltPrior = null,
    int? seals = null,
    double? velocity = null,
    long? communityMedian = null,
    int communityCount = 0,
    ListWrite? write = null,
    bool equipment = true,
    bool marketable = true,
    bool? desynthable = null,
    bool skillup = false,
    bool redSkillup = false,
    bool banned = false,
    bool alwaysVendor = false,
    bool isProtected = false,
    string protection = "") => new()
  {
    ItemId = 1,
    IsHq = false,
    Name = "Test Gear",
    Ilvl = 100,
    IsEquipment = equipment,
    IsMarketable = marketable,
    // Desynth eligibility mirrors production: melt evidence or a skillup color
    // can only exist for a desynthable item, so default it true whenever those
    // are present unless a test states otherwise.
    IsDesynthable = desynthable ?? (melt is not null || meltPrior is not null || skillup || redSkillup),
    VendorPrice = vendor,
    LastSale = sale,
    LastSaleAgeDays = saleAgeDays,
    MeltValuePerAttempt = melt,
    MeltBandPrior = meltPrior,
    SealValue = seals,
    MarketVelocity = velocity,
    Write = write,
    CommunityMedian = communityMedian,
    CommunitySampleCount = communityCount,
    DesynthColor = redSkillup ? DesynthSkillupColor.Red : skillup ? DesynthSkillupColor.Yellow : null,
    DesynthSkillupEligible = skillup || redSkillup,
    IsBanned = banned,
    IsAlwaysVendor = alwaysVendor,
    IsProtected = isProtected,
    ProtectionReason = protection,
  };

  /// <summary>
  /// The write (Board Pricing ruling 5): what the spine would list the item at
  /// today. Confident by default - a board of five read an hour ago, ten sales
  /// behind the going rate, our own tape. A doubt branch is the thin ice the
  /// router turns into a review when the write wins.
  /// </summary>
  public static ListWrite Write(
    long ask,
    DoubtBranch doubt = DoubtBranch.None,
    LaneSource source = LaneSource.Local,
    int sellers = 5,
    int sales = 10,
    double? boardAgeHours = 1,
    LaneOutcome outcome = LaneOutcome.Undercut,
    bool listing = true)
    => new(ask, outcome, listing, doubt, source, sellers, sales, boardAgeHours);

  /// <summary>The spine held: one sale, no board read. A hold is not a price.</summary>
  public static ListWrite Held()
    => new(null, LaneOutcome.HeldThinHistory, false, DoubtBranch.NoTape, null, 0, 1, null);
}
