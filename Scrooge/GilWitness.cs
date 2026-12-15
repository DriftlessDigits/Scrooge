using System;
using Dalamud.Game.Chat;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using Scrooge.Capture;

namespace Scrooge;

/// <summary>
/// Frame-level wallet change witness writing raw balance transitions to <c>gil_witness</c>
/// with territory, condition flags, open addons, and the latest relevant chat line so
/// every writer in the ledger can be audited against <see cref="WalletAudit"/>.
///
/// <para>Also feeds <see cref="Arbiter"/> on the capture seam: each witnessed change is
/// offered to adapters on the same frame before adapter leashes and the 1s catchall wait
/// run; logout clears pending state. The witness row writes first as audit ground truth;
/// capture errors are logged without dropping the row.</para>
///
/// <para>Captures system, loot, and obtain chat channels (0, 57, 62, 2105, 2110, 2238,
/// 2622, 2874, 3001, 3006). Null or transient-zero reads from
/// <see cref="GameReads.PlayerGil"/> are ignored without resetting the baseline so zoning
/// and logout zeroes never produce phantom deltas; logout clears the baseline for character
/// switches.</para>
/// </summary>
internal sealed class GilWitness : IDisposable
{
  private long? _last;
  private string _lastLine = "";
  private long _lastLineAt;

  /// <summary>
  /// True once a witness subscribed to the frame, the chat and logout. False means the gil
  /// book is blind: no wallet change is witnessed and no capture books.
  /// </summary>
  internal static bool Live { get; private set; }

  /// <summary>Subscribes to the frame, the chat and logout; from here every wallet change is witnessed.</summary>
  internal GilWitness()
  {
    Svc.Framework.Update += OnFrameworkUpdate;
    Svc.Chat.ChatMessage += OnChatMessage;
    Plugin.Game.Logout += OnLogout;
    Live = true;
  }

  public void Dispose()
  {
    Svc.Framework.Update -= OnFrameworkUpdate;
    Svc.Chat.ChatMessage -= OnChatMessage;
    Plugin.Game.Logout -= OnLogout;
  }

  /// <summary>The session ended: nothing the seam holds can still pair with its change, and the next wallet read is a baseline.</summary>
  private void OnLogout(int type, int code)
  {
    _last = null;
    try
    {
      GilTracker.Seam.Reset();
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "[GilWitness] seam reset failed");
    }
  }

  private void OnChatMessage(IHandleableChatMessage message)
  {
    var kind = (int)message.LogKind;
    // Record system, loot, obtain, and gil-relevant chat channels; ignore all other chat.
    if (kind is not (0 or 57 or 62 or 2105 or 2110 or 2238 or 2622 or 2874 or 3001 or 3006)) return;
    var text = message.Message.TextValue;
    _lastLine = $"[{kind}] {(text.Length <= 160 ? text : text[..160] + "...")}";
    _lastLineAt = Plugin.Clock.UnixSeconds();
  }

  private void OnFrameworkUpdate(IFramework framework)
  {
    Witness();
    // The seam guards its own frame; this is the last fence.
    try
    {
      GilTracker.Seam.Frame(Plugin.Clock.NowMs);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "[GilWitness] seam frame failed");
    }
  }

  /// <summary>Writes the row for a wallet change on this frame, then offers the same change to the door.</summary>
  private void Witness()
  {
    if (Plugin.Game.PlayerGil() is not long gil) return;
    if (_last is not long last) { _last = gil; return; }
    if (gil == last) return;
    _last = gil;

    var now = Plugin.Clock.UnixSeconds();
    var line = now - _lastLineAt <= 10 ? _lastLine : "";
    var territory = Plugin.Game.Territory;
    var flags = GameStateWitness.Flags();
    var addons = GameStateWitness.OpenAddons();
    long id = 0;
    try
    {
      id = GilStorage.InsertGilWitness(now, last, gil, territory, flags, addons, line);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning($"[GilWitness] insert failed: {ex.Message}");
    }

    try
    {
      var change = new WalletChange(id, now, last, gil, gil - last, territory, flags, addons, line);
      // The retainer name rides only at the bell: off it the manager's active retainer is stale.
      if (change.AtBell) change = change with { RetainerAtBell = Plugin.Game.ActiveRetainerName() ?? "" };
      GilTracker.Seam.Witness(change, Plugin.Clock.NowMs);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, "[GilWitness] seam witness failed");
    }
  }
}
