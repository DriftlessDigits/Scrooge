using System;
using System.Linq;
using Dalamud.Game.Chat;
using ECommons.DalamudServices;
using Scrooge.Capture;
using Scrooge.Capture.Adapters;

namespace Scrooge;

/// <summary>
/// Live chat listener for Challenge Log completions (<see cref="ChallengeLogLine"/>).
/// Resolves entry names against <see cref="ChallengeLogIndex"/> and forwards matched
/// entries with their sheet rewards to <see cref="ChallengeLogAdapter"/>.
///
/// <para>Driven by chat completions rather than the game's weekly flags because those flags
/// remain unloaded until the player opens the Challenge Log window. Lines with a sender
/// are ignored as player chat, and observed log kinds are logged for verification.</para>
/// </summary>
internal sealed class ChallengeLogWatch : IDisposable
{
  private readonly ChallengeLogIndex _entries;

  /// <summary>Reads the entry list off the sheet, names any name two entries share, and listens on the chat.</summary>
  internal ChallengeLogWatch()
  {
    _entries = new ChallengeLogIndex(GameSafe.ChallengeLogRows()
      .Select(r => new ChallengeLogEntry(r.RowId, r.Name.ExtractText(), r.GilRward)));
    if (_entries.Shared.Count > 0)
      Svc.Log.Warning($"[ChallengeLog] {_entries.Shared.Count} names belong to more than one entry, and a line naming one is offered none: "
        + string.Join(", ", _entries.Shared.Select(n => $"\"{n}\"")));
    GilTracker.Seam.ChallengeLog.OnBooked = id => Svc.Log.Information($"[ChallengeLog] booked row #{id}");
    Svc.Chat.ChatMessage += OnChatMessage;
    Svc.Log.Debug($"[ChallengeLog] listening for {_entries.Count} entries");
  }

  public void Dispose()
  {
    Svc.Chat.ChatMessage -= OnChatMessage;
    GilTracker.Seam.ChallengeLog.OnBooked = null;
  }

  private void OnChatMessage(IHandleableChatMessage message)
  {
    if (!ChallengeLogLine.TryParse(message.Sender.TextValue, message.Message.TextValue, out var name)) return;
    try
    {
      Hear(name, (int)message.LogKind, Plugin.Clock.NowMs);
    }
    catch (Exception ex)
    {
      Svc.Log.Warning(ex, $"[ChallengeLog] completion line for \"{name}\" failed");
    }
  }

  /// <summary>Offers the entry the completion line names; a name no entry carries, or more than one does, offers none, loud.</summary>
  private void Hear(string name, int kind, long nowMs)
  {
    if (_entries.Find(name) is not { } entry)
    {
      if (_entries.IsShared(name))
        Svc.Log.Warning($"[ChallengeLog] \"{name}\" complete (kind {kind}) - more than one entry carries the name, offered none");
      else
        Svc.Log.Warning($"[ChallengeLog] \"{name}\" complete (kind {kind}) - no entry on the sheet by that name, offered none");
      return;
    }
    Svc.Log.Information($"[ChallengeLog] entry {entry.Id} \"{entry.Name}\" complete (kind {kind}), listed reward {entry.Reward:N0}");
    if (GilTracker.Seam.ChallengeLog.Offer(entry, Plugin.Clock.UnixSeconds(), nowMs) is null)
      Svc.Log.Debug($"[ChallengeLog] entry {entry.Id} booked nothing on its line (armed, no listed reward, or a refused reclaim)");
  }
}
