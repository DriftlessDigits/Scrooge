using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Scrooge;

/// <summary>
/// Passive watcher for Materiel Container 3.0 / 4.0 pulls into <c>coffer_pulls</c>.
///
/// <para>Because these containers are opened manually from inventory with no dedicated
/// dialog lifecycle, <see cref="CofferPullWatcher"/> polls watched container counts on
/// Framework update and pairs bag decreases with "You obtain" <c>ItemPayload</c> chat
/// lines in either order via <see cref="CofferPullMatch"/>.</para>
///
/// <para>Only decreases in the sheet-resolved watched container IDs can arm a capture;
/// unrelated "You obtain" lines arrive disarmed and drop immediately in
/// <see cref="OnChatMessage"/>.</para>
/// </summary>
internal sealed class CofferPullWatcher : IDisposable
{
  /// <summary>
  /// The boxes worth watching, by their exact sheet names. 3.0 and 4.0 are the two
  /// the quartermaster sells for seals; the older tiers are not seal exits.
  /// </summary>
  private static readonly string[] WatchedNames =
    ["Materiel Container 3.0", "Materiel Container 4.0"];

  private static readonly Regex QuantityPattern = new(@"\b(\d+)\b", RegexOptions.Compiled);
  private static readonly TimeSpan ArmWindow = TimeSpan.FromSeconds(5);

  /// <summary>Resolved container ids. Empty = nothing resolved, and the watcher idles.</summary>
  private readonly uint[] _watched;

  /// <summary>
  /// Last readable bag count per watched id. A missing entry is "no baseline" -
  /// the state an unreadable poll drops back to, and the state that cannot arm.
  /// </summary>
  private readonly Dictionary<uint, int> _baseline = [];

  private readonly CofferPullMatch _match = new(ArmWindow);

  // Dedup: the same box+pull inside one minute is the same event re-heard, not a
  // second box (the VentureReturnTracker rule, same reason).
  private (uint Container, uint ItemId, int Qty, long Minute)? _lastCapture;

  public CofferPullWatcher()
  {
    _watched = ResolveWatchedIds();

    Svc.Framework.Update += OnFrameworkUpdate;
    Svc.Chat.ChatMessage += OnChatMessage;
  }

  public void Dispose()
  {
    Svc.Framework.Update -= OnFrameworkUpdate;
    Svc.Chat.ChatMessage -= OnChatMessage;
  }

  /// <summary>
  /// Resolves IDs of the watched box names from <see cref="ItemCatalog"/> once at construction.
  /// </summary>
  private static uint[] ResolveWatchedIds()
  {
    var found = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
    foreach (var watched in WatchedNames)
    {
      if (ItemCatalog.TryResolveItemId(watched, out var itemId))
        found[watched] = itemId;
      else
        Svc.Log.Info($"[Coffers] \"{watched}\" did not resolve on the Item sheet - not watching it");
    }

    if (found.Count > 0)
      Svc.Log.Info($"[Coffers] watching {string.Join(", ", found.Select(kv => $"{kv.Key} ({kv.Value})"))}");

    return [.. found.Values];
  }

  /// <summary>
  /// Polls watched container quantities via <see cref="Bags.WholeQuantityOf"/> so partially
  /// read bags never look like dropped box counts and accidentally arm a pull.
  /// </summary>
  private void OnFrameworkUpdate(IFramework _)
  {
    if (_watched.Length == 0) return;

    // Logged out / loading: forget every baseline without arming. The count is not
    // "0 boxes", it is "no answer", and the difference is the phantom-pull guard.
    if (!Plugin.Game.PlayerAvailable)
    {
      _baseline.Clear();
      return;
    }

    try
    {
      var bag = Plugin.Game.Bag;
      foreach (var id in _watched)
        Observe(id, Bags.WholeQuantityOf(bag, id));
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Coffers] bag poll failed: {ex.Message}");
    }
  }

  private void Observe(uint containerId, int? reading)
  {
    switch (CofferPullPairing.Decide(_baseline.TryGetValue(containerId, out var known) ? known : null, reading))
    {
      case CofferCountMove.Forget:
        _baseline.Remove(containerId);
        return;

      case CofferCountMove.Rebaseline:
        _baseline[containerId] = reading!.Value;
        return;

      case CofferCountMove.Arm:
        _baseline[containerId] = reading!.Value;
        Svc.Log.Debug($"[Coffers] container {containerId} count fell to {reading} - armed for the pull");
        Bank(_match.Arm(containerId, Plugin.Clock.UtcDateTime()), "chat line arrived first");
        return;

      default:
        return;
    }
  }

  private void OnChatMessage(IHandleableChatMessage chatMessage)
  {
    try
    {
      // Every unwatched coffer in the game exits on the prefix test; the ones that
      // pass are held one window by the matcher and expire unbanked unless a watched
      // count falls around them.
      var text = chatMessage.Message.TextValue;
      if (!text.StartsWith("You obtain", StringComparison.OrdinalIgnoreCase))
        return;

      var itemPayload = chatMessage.Message.Payloads.OfType<ItemPayload>().FirstOrDefault();
      if (itemPayload == null)
      {
        Svc.Log.Debug($"[Coffers] skipped (no ItemPayload): {text}");
        return;
      }

      var qtyMatch = QuantityPattern.Match(text);
      var quantity = qtyMatch.Success && int.TryParse(qtyMatch.Groups[1].Value, out var n) && n > 0 ? n : 1;

      Bank(_match.Obtain(itemPayload.ItemId, quantity, itemPayload.IsHQ, Plugin.Clock.UtcDateTime()), "arm came first");
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[Coffers] capture failed: {ex.Message}");
    }
  }

  /// <summary>Writes a closed pair, once. Null is the matcher still waiting on its other edge.</summary>
  private void Bank(CofferPull? paired, string order)
  {
    if (paired is not { } pull) return;

    var now = Plugin.Clock.UnixSeconds();
    var key = (pull.Container, pull.ItemId, pull.Quantity, now / 60);
    if (_lastCapture == key) return;
    _lastCapture = key;

    GilStorage.InsertCofferPull(now, pull.Container, pull.ItemId, pull.Quantity, pull.IsHq);
    Svc.Log.Info($"[Coffers] container {pull.Container}: {pull.Quantity}x {pull.ItemId}" +
      $"{(pull.IsHq ? " HQ" : "")} captured from chat ({order})");
  }
}
