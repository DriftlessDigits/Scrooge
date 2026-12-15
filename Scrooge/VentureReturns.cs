using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Scrooge;

/// <summary>
/// Venture-return tracking: captures each collected venture reward from chat and
/// derives gil-per-venture plus the empirical seals-to-gil rate for GC scoring.
///
/// Data source is chat rather than the <c>RetainerTaskResult</c> addon (which carries
/// only button labels in <c>AtkValues</c>). Rewards emit <c>"You obtain ..."</c>
/// with an <c>ItemPayload</c> (item id + HQ). <c>"You obtain"</c> lines buffer while
/// a retainer session is open and flush on <c>"You pay &lt;name&gt; N ventures."</c>
/// with retainer attribution and token cost; unattributed buffers expire loudly.
/// </summary>
internal sealed class VentureReturnTracker : IDisposable
{
  private static readonly Regex QuantityPattern = new(@"\b(\d+)\b", RegexOptions.Compiled);

  /// <summary>The collect's closing line: You pay RetainerA 2 ventures. Name and the
  /// tokens actually paid, in the same ordered stream as the loot.</summary>
  private static readonly Regex PayPattern =
    new(@"^You pay (.+?) (\d+) ventures?\.", RegexOptions.Compiled);

  /// <summary>Buffered loot awaiting its pay line.</summary>
  private readonly List<(DateTime At, uint ItemId, int Qty, bool IsHq)> _pending = [];
  private static readonly TimeSpan PendingTtl = TimeSpan.FromSeconds(30);

  // Stamp bank: the game clears a retainer's VentureId before the result dialog's
  // PostSetup fires, so outstanding venture IDs are polled periodically while out
  // and banked per retainer (GameSafe skips transitional zeros).
  private readonly Dictionary<string, uint> _ventureBank = new(StringComparer.Ordinal);
  private DateTime _nextBankPoll = DateTime.MinValue;
  private static readonly TimeSpan BankPollEvery = TimeSpan.FromSeconds(5);


  // Dedup: both reward phrasings ("is added to your inventory" / "You obtain")
  // and re-shown dialogs must never double-count the same venture.
  private (string Retainer, uint ItemId, int Qty, long Minute)? _lastCapture;

  public VentureReturnTracker()
  {
    Svc.Chat.ChatMessage += OnChatMessage;
    Svc.Framework.Update += OnFrameworkUpdate;
  }

  public void Dispose()
  {
    Svc.Chat.ChatMessage -= OnChatMessage;
    Svc.Framework.Update -= OnFrameworkUpdate;
  }

  /// <summary>
  /// The stamp bank's poll: every 5 seconds, every outstanding venture id by
  /// retainer. Cheap (one struct walk, no SQL, no sheets), and the only moment the
  /// id is readable at all - see the bank's field note.
  /// </summary>
  private void OnFrameworkUpdate(Dalamud.Plugin.Services.IFramework _)
  {
    SweepPending();
    if (Plugin.Clock.UtcDateTime() < _nextBankPoll) return;
    _nextBankPoll = Plugin.Clock.UtcDateTime() + BankPollEvery;
    try
    {
      foreach (var (name, ventureId) in Plugin.Game.RetainerVentures())
        _ventureBank[name] = ventureId;
    }
    catch { /* unreadable this tick - the bank keeps what it had */ }
  }

  /// <summary>
  /// THE COLLECT IS A CHAT PARAGRAPH, and the pay line is its signature. The
  /// stream for one collect is ordered and self-describing:
  ///
  /// <code>
  ///   You obtain 10 Allagan silver pieces.                 &lt;- loot, one line each
  ///   You obtain 4 clumps of tumbleclaw weeds.
  ///   You assign your retainer "..."                       &lt;- (reassign, ignored)
  ///   You pay RetainerA 2 ventures.                        &lt;- closes it: NAME + COST
  /// </code>
  ///
  /// Obtain lines buffer while a retainer session is open, then flush attributed
  /// to the retainer the PAY LINE names - same ordered stream as the loot, so the
  /// AutoRetainer race that mis-stamped the first exploration structurally cannot
  /// cross a collect's rows onto another retainer. The venture id is the bank's
  /// entry for that name; the token cost is the pay line's own number - the game
  /// saying what was actually paid. Does not gate on completion headings because
  /// Quick Explorations emit none.
  /// </summary>
  private void OnChatMessage(IHandleableChatMessage chatMessage)
  {
    try
    {
      var text = chatMessage.Message.TextValue;

      if (PayPattern.Match(text) is { Success: true } pay)
      {
        var tokens = int.TryParse(pay.Groups[2].Value, out var t) && t > 0 ? t : (int?)null;
        FlushPending(pay.Groups[1].Value, tokens, "pay line");
        return;
      }

      // Verb gate filters duplicate "... is added to your inventory" lines; scope uses
      // OccupiedSummoningBell (not ActiveRetainerName alone, which lingers after closing
      // the bell) and omits completion-line gating since Quick Explorations emit none.
      if (!text.StartsWith("You obtain", StringComparison.OrdinalIgnoreCase)
          || !Plugin.Game.Conditions[(int)Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedSummoningBell]
          || Plugin.Game.ActiveRetainerName() is null)
        return;

      var itemPayload = chatMessage.Message.Payloads.OfType<ItemPayload>().FirstOrDefault();
      if (itemPayload == null)
      {
        Svc.Log.Debug($"[Ventures] obtain line with no ItemPayload dropped: \"{text}\"");
        return;
      }

      // Quantity: leading count when present ("You obtain 2 ..."), else 1; keep raw debug log.
      var qtyMatch = QuantityPattern.Match(text);
      var quantity = qtyMatch.Success && int.TryParse(qtyMatch.Groups[1].Value, out var n) && n > 0 ? n : 1;
      Svc.Log.Debug($"[Ventures] buffered obtain line: \"{text}\" -> qty {quantity}");

      _pending.Add((Plugin.Clock.UtcDateTime(), itemPayload.ItemId, quantity, itemPayload.IsHQ));
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Ventures] capture failed: {ex.Message}");
    }
  }

  /// <summary>
  /// Banks the buffered loot to the retainer the pay line names. Cost rides the
  /// FIRST row only (cost-once: a multi-line collect must not bank the same tokens
  /// once per reward); the pay line's own count outranks the sheet's, because it
  /// is what was actually paid.
  /// </summary>
  private void FlushPending(string payLineName, int? tokensPaid, string why)
  {
    if (_pending.Count == 0) return;
    var rows = _pending.ToList();
    _pending.Clear();

    var retainer = payLineName;

    var ventureId = _ventureBank.TryGetValue(retainer, out var banked) ? banked : (uint?)null;
    var (sheetCost, category) = ResolveVenture(ventureId);
    var cost = tokensPaid ?? sheetCost;

    var now = Plugin.Clock.UnixSeconds();
    foreach (var (_, itemId, quantity, isHq) in rows)
    {
      var key = (retainer, itemId, quantity, now / 60);
      if (_lastCapture == key) continue;
      _lastCapture = key;
      GilStorage.InsertVentureReturn(now, retainer, itemId, quantity, isHq, ventureId, cost, category);
      Svc.Log.Info($"[Ventures] {retainer}: {quantity}x {itemId}{(isHq ? " HQ" : "")} " +
        $"captured from chat ({(ventureId is { } vid ? $"venture {vid} {category}{(cost is { } c ? $" {c} tokens" : "")}" : "unstamped")}, {why})");
      cost = null; // cost-once: siblings carry NULL
    }
    VentureReturns.InvalidateCache();
  }

  /// <summary>
  /// A stale buffer is loot whose pay line never came - a view-only collect, or a
  /// non-venture "You obtain" that happened near an open retainer (a bell run's
  /// pulls, say). With no pay line there is no attribution, and a guessed owner
  /// would bank somebody's bell pull as a venture return - so the stale buffer
  /// DROPS, loudly, and the log says what was lost.
  /// </summary>
  private void SweepPending()
  {
    if (_pending.Count == 0) return;
    if (Plugin.Clock.UtcDateTime() - _pending[0].At < PendingTtl) return;
    Svc.Log.Warning($"[Ventures] {_pending.Count} buffered loot line(s) dropped - "
      + "no pay line arrived to attribute them");
    _pending.Clear();
  }

  /// <summary>
  /// The banked venture id against the RetainerTask sheet: token cost and coarse
  /// category. (null, null) whenever anything in the chain doesn't resolve - an
  /// unstamped row is a fine outcome, a lost capture is not.
  /// </summary>
  private static (int? Cost, string? Category) ResolveVenture(uint? ventureId)
  {
    if (ventureId is not { } id || id == 0) return (null, null);
    try
    {
      var sheet = Svc.Data.GetExcelSheet<RetainerTask>();
      if (!sheet.TryGetRow(id, out var task)) return (null, null);

      string? randomName = null;
      if (task.IsRandom &&
          Svc.Data.GetExcelSheet<RetainerTaskRandom>().TryGetRow(task.Task.RowId, out var random))
        randomName = random.Name.ExtractText();

      return ((int)task.VentureCost, VentureStamp.Category(task.IsRandom, randomName));
    }
    catch (Exception ex)
    {
      Svc.Log.Debug($"[Ventures] venture {ventureId} did not resolve: {ex.Message}");
      return (null, null);
    }
  }
}

/// <summary>
/// Derived venture economics over a rolling window. Values returns with the
/// player's own quality-split sale prices, vendor floor as the fallback - using
/// local evidence only.
/// </summary>
internal static class VentureReturns
{
  internal const int WindowDays = 30;

  private static (long GilPerVenture, int Ventures, long TotalValue)? _cached;
  // Derived in the same pass as _cached so there is exactly one window read and one
  // cache clock for both numbers.
  private static int? _cachedRate;
  private static DateTime _cacheAt = DateTime.MinValue;

  internal static void InvalidateCache() => _cacheAt = DateTime.MinValue;

  /// <summary>Rolling-window stats, cached 5 minutes. Null when storage is unavailable.</summary>
  internal static (long GilPerVenture, int Ventures, long TotalValue)? Stats()
  {
    if (Plugin.Clock.UtcDateTime() - _cacheAt < TimeSpan.FromMinutes(5))
      return _cached;
    _cacheAt = Plugin.Clock.UtcDateTime();

    try
    {
      var rows = GilStorage.GetVentureReturns(WindowDays);
      if (rows.Count == 0)
      {
        _cachedRate = null;
        return _cached = (0, 0, 0);
      }

      var lastSales = ReadLastSalePrices();

      var valued = new System.Collections.Generic.List<(long Value, int? VentureCost)>(rows.Count);
      long total = 0;
      foreach (var r in rows)
      {
        var value = EstimatedTotalValue(r.ItemId, r.IsHq, r.Quantity, lastSales);
        total += value;
        valued.Add((value, r.VentureCost));
      }

      _cachedRate = VentureStamp.StampedSealToGilRate(valued);

      // One capture row per collected venture (the dialog shows one reward).
      var ventures = rows.Count;
      return _cached = (total / ventures, ventures, total);
    }
    catch
    {
      _cachedRate = null;
      return _cached = null;
    }
  }

  /// <summary>Loads the last-sale map once for venture valuation, logging any storage failure.</summary>
  internal static IReadOnlyDictionary<(uint ItemId, bool IsHq), (int Price, long Timestamp, int? SoldAfterDays)> ReadLastSalePrices()
  {
    try { return GilStorage.GetLastSalePrices(); }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "[Ventures] Failed to read last-sale prices; falling back to vendor values");
      return new Dictionary<(uint ItemId, bool IsHq), (int Price, long Timestamp, int? SoldAfterDays)>();
    }
  }

  /// <summary>Total estimated value for <paramref name="quantity"/> units using <paramref name="lastSales"/>, else vendor price.</summary>
  internal static long EstimatedTotalValue(
    uint itemId,
    bool isHq,
    int quantity,
    IReadOnlyDictionary<(uint ItemId, bool IsHq), (int Price, long Timestamp, int? SoldAfterDays)> lastSales)
    => quantity > 0 ? (long)ValuePerUnit(itemId, isHq, lastSales) * quantity : 0L;

  /// <summary>Own last sale for the variant from <paramref name="lastSales"/>, else vendor price.</summary>
  internal static int ValuePerUnit(
    uint itemId,
    bool isHq,
    IReadOnlyDictionary<(uint ItemId, bool IsHq), (int Price, long Timestamp, int? SoldAfterDays)> lastSales)
  {
    if (lastSales.TryGetValue((itemId, isHq), out var sale) && sale.Price > 0)
      return sale.Price;
    return ItemCatalog.VendorPrice(itemId);
  }

  /// <summary>
  /// The empirical seals-to-gil rate: what the STAMPED ventures in the window
  /// returned, over the seals their tokens actually cost. Null until 10+ stamped
  /// rows exist - callers fall back to the config placeholder. THE number the GC
  /// exit was waiting for.
  ///
  /// <para>Uses stamped rows only (<c>VentureCost</c> from the sheet). Unstamped rows
  /// are excluded from both numerator and denominator rather than imputing cost, while
  /// <see cref="Stats"/> keeps all rows for type-blind gil-per-venture.</para>
  /// </summary>
  internal static int? EmpiricalSealToGilRate()
  {
    Stats(); // fills _cachedRate in the same window read
    return _cachedRate;
  }

  /// <summary>Token stock delta per day over the window (negative = burning), or null.</summary>
  internal static double? BurnPerDay()
  {
    try
    {
      if (GilStorage.GetVentureTokenSpan(WindowDays) is not { } span)
        return null;
      var days = (span.Last.Ts - span.First.Ts) / (double)Durations.DaySeconds;
      return days >= 1 ? (span.Last.Tokens - span.First.Tokens) / days : null;
    }
    catch { return null; }
  }
}
