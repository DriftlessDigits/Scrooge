using System;
using Scrooge.Capture.Adapters;

namespace Scrooge.Capture;

/// <summary>
/// THE SEAM'S COMPOSITION ROOT: the registry, the door over a booking sink, its log, and
/// the fourteen adapters registered in claim order. Callers reach their adapter through here
/// rather than writing to the book directly. Chat-line adapters sign in first and spans after
/// them, with the enclosing duty span last: chat lines claim single changes while spans claim
/// unclaimed changes inside a window, so finer claims win and enclosing spans name only what
/// nothing finer claimed. Pure C# linked into tests over a list sink; live builds it over the
/// gil book and plugin log in <c>LiveSeam</c>. The frame witness calls <see cref="Witness"/> on
/// a wallet change and <see cref="Frame"/> every frame; every millisecond passed in comes from
/// <see cref="IClock.NowMs"/> (<c>Plugin.Clock</c>) - the seam keeps no clock of its own, so
/// tests and replays drive it deterministically. Logout and unload call <see cref="Reset"/> so
/// nothing held crosses into the next session.
/// </summary>
internal sealed class CaptureSeam
{
  private readonly ICaptureLog _log;

  internal AdapterRegistry Registry { get; }
  internal Arbiter Arbiter { get; }
  internal VendorSaleAdapter VendorSale { get; }
  internal TeleportAdapter Teleport { get; }
  internal NpcPurchaseAdapter NpcPurchase { get; }
  internal FareAdapter Fare { get; }
  internal RetainerSaleAdapter RetainerSale { get; }
  internal BoardPurchaseAdapter Board { get; }
  /// <summary>A Challenge Log entry's completion line, claiming the wallet rise of its listed reward. Signed in ahead of the spans, so a line first inside a FATE or a duty claims as the entry; a line after a span or the door's fallback booked the change reclaims that row.</summary>
  internal ChallengeLogAdapter ChallengeLog { get; }
  internal SpanAdapter Quest { get; } = new(GilSources.QuestReward);
  internal SpanAdapter Fate { get; } = new(GilSources.FateReward);
  /// <summary>The Repairs window's span, carrying the "N items repaired." lines as each repair row's quantity.</summary>
  internal RepairAdapter Repair { get; }
  internal SpanAdapter FcChest { get; } = new(GilSources.FcChest);
  internal SpanAdapter CustomDelivery { get; } = new(GilSources.CustomDelivery);
  internal SpanAdapter WondrousTails { get; } = new(GilSources.WondrousTails);

  /// <summary>
  /// THE WRITER OF <c>duty_reward</c>: a span from duty enter to duty leave (covering a
  /// ContentFinderCondition outside Eureka, Bozja, and Occult Crescent), claiming each
  /// unclaimed wallet change inside it under the duty name, earned or spent by sign. Signed in
  /// last as an enclosing span: a vendor sale, quest reward, or repair inside a duty books under
  /// its own class, and the duty claims only what nothing finer claimed.
  /// </summary>
  internal SpanAdapter Duty { get; } = new(GilSources.DutyReward, encloses: true);

  /// <summary>
  /// Builds the door over <paramref name="sink"/> and signs the adapters in, in claim order.
  /// <paramref name="categoryOf"/> names a board purchase's item category (the live side reads
  /// the item sheet); without one a board row carries no category.
  /// </summary>
  internal CaptureSeam(IBookingSink sink, ICaptureLog log, Func<uint, string>? categoryOf = null)
  {
    _log = log;
    Registry = new AdapterRegistry(log);
    Arbiter = new Arbiter(Registry, sink, log);
    VendorSale = new VendorSaleAdapter(Arbiter, log);
    Teleport = new TeleportAdapter(Arbiter, log);
    NpcPurchase = new NpcPurchaseAdapter(Arbiter, log);
    Fare = new FareAdapter(log);
    RetainerSale = new RetainerSaleAdapter(Arbiter);
    Board = new BoardPurchaseAdapter(Arbiter, log, categoryOf ?? (_ => ""));
    ChallengeLog = new ChallengeLogAdapter(Arbiter, log);
    Repair = new RepairAdapter(log);
    Registry.SignIn(VendorSale);
    Registry.SignIn(Teleport);
    Registry.SignIn(NpcPurchase);
    Registry.SignIn(Fare);
    Registry.SignIn(RetainerSale);
    Registry.SignIn(Board);
    Registry.SignIn(ChallengeLog);
    Registry.SignIn(Quest);
    Registry.SignIn(Fate);
    Registry.SignIn(Repair);
    Registry.SignIn(FcChest);
    Registry.SignIn(CustomDelivery);
    Registry.SignIn(WondrousTails);
    Registry.SignIn(Duty);
  }

  /// <summary>
  /// Contests the door logged since the plugin loaded: two non-enclosing adapters claiming one
  /// witnessed change. Preserved across <see cref="Reset"/>.
  /// </summary>
  internal int Contests => Arbiter.Contests;

  /// <summary>Offers a witnessed wallet change to the door. A throw is logged with its stack and never escapes.</summary>
  internal void Witness(WalletChange change, long nowMs)
  {
    try
    {
      Arbiter.Witness(change, nowMs);
    }
    catch (Exception ex)
    {
      _log.Warning($"[Capture] witness #{change.Id} failed: {ex}");
    }
  }

  /// <summary>
  /// One frame of the seam: every signed-in adapter drops what it holds past its leash, in
  /// sign-in order, each under its own guard so one throw never skips the others; then the
  /// door books what waited out the catchall window. A throw is logged with its stack.
  /// </summary>
  internal void Frame(long nowMs)
  {
    var adapters = Registry.Adapters;
    for (var i = 0; i < adapters.Count; i++)
    {
      try
      {
        adapters[i].Expire(nowMs);
      }
      catch (Exception ex)
      {
        _log.Warning($"[Capture] {adapters[i].Source} expiry failed: {ex}");
      }
    }
    try
    {
      Arbiter.Tick(nowMs);
    }
    catch (Exception ex)
    {
      _log.Warning($"[Capture] catchall tick failed: {ex}");
    }
  }

  /// <summary>
  /// Forgets everything the seam holds, booking none: the door's held changes, then every
  /// signed-in adapter's armed lines, prompted fare, held drops and open spans, so a stale
  /// claim never outlives a character. Called on logout and on unload; calling it twice is
  /// harmless.
  /// </summary>
  internal void Reset()
  {
    Arbiter.Reset();
    var adapters = Registry.Adapters;
    for (var i = 0; i < adapters.Count; i++)
      adapters[i].Reset();
  }
}
