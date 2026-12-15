using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Scrooge.Recording;

/// <summary>
/// THE VIEWER, RECORDED: an <see cref="IGame"/> over the real one
/// that writes what the Round saw into its capsule. Live it is <c>Plugin.Game</c>, installed
/// once over the <c>LiveGame</c>; the tests put it over a <c>FakeGame</c>.
///
/// <para><b>Only changes are recorded.</b> Each domain writes its whole answer (door
/// <c>viewer</c>, kind the domain's name, payload the answer, null when unreadable) only when
/// it differs from the last answer that domain recorded in this capsule (each domain keeps an
/// <see cref="AnswerWatch{T}"/>, named by its <c>Kind</c> constant). A domain that hands
/// back the very object it answered last (per-frame domains do when nothing changed) is
/// settled by reference alone; any other answer is compared by content, its serialized form
/// against the last one recorded, because the answer records hold lists and a record's own
/// equality compares lists by reference. The value domains (the gil, the territory, the
/// windows...) compare by value. A new capsule (its generation changes) forgets every domain,
/// so the first read in a Round records.</para>
///
/// <para><b>What a domain's record holds</b>: the answer as it is, except the three whose
/// shape is not data - an event object's address is left out (a native pointer means nothing
/// out of game; the record keeps whether it is a housing object, its name and its position,
/// and two answers that differ only in addresses are the same answer); the condition flags are
/// recorded as their count and the ordinals set; the gearset ids are sorted.</para>
///
/// <para><b>The two session events</b> are recorded when the real Viewer raises them, before
/// any subscriber hears them. This Viewer subscribes to the real one when its own first
/// subscriber arrives and unsubscribes after its last leaves, so the real Viewer's
/// hook-on-first-subscriber behaviour is unchanged; subscribers hear it in subscription order.</para>
///
/// <para><b>Off is a pass-through</b>: with no capsule open every member hands back the real
/// Viewer's answer, the same object, after one check. With one open it still does - recording
/// never changes an answer, and a fault while recording goes to the capsule's fault path
/// (<see cref="CapsuleWrites"/>), never to the caller. Dalamud-free and linked into the tests.</para>
/// </summary>
internal sealed class RecordingGame : IGame
{
  /// <summary>The door the Viewer's records come through.</summary>
  internal const string Door = "viewer";

  // The kinds: one per domain (its whole answer, when it changed), and the two session events.

  /// <summary>The gil on hand.</summary>
  internal const string GilKind = "gil";

  /// <summary>The venture tokens.</summary>
  internal const string VentureTokensKind = "venture-tokens";

  /// <summary>The seal wallet.</summary>
  internal const string SealsKind = "seals";

  /// <summary>The bags.</summary>
  internal const string BagKind = "bag";

  /// <summary>The item ids the saved gearsets hold, sorted.</summary>
  internal const string GearsetItemIdsKind = "gearset-item-ids";

  /// <summary>The retainer roster.</summary>
  internal const string RetainersKind = "retainers";

  /// <summary>The salvage list.</summary>
  internal const string SalvageKind = "salvage";

  /// <summary>The board's own list (the search proxy).</summary>
  internal const string BoardListKind = "board-list";

  /// <summary>The supply list's tab.</summary>
  internal const string GcSupplyTabKind = "gc-supply-tab";

  /// <summary>The territory.</summary>
  internal const string TerritoryKind = "territory";

  /// <summary>The condition flags, as their count and the ordinals set.</summary>
  internal const string ConditionsKind = "conditions";

  /// <summary>The windows.</summary>
  internal const string WindowsKind = "windows";

  /// <summary>The teleport's status.</summary>
  internal const string TeleportStatusKind = "teleport-status";

  /// <summary>The teleport list.</summary>
  internal const string TeleportListKind = "teleport-list";

  /// <summary>The event objects in reach, each without its address.</summary>
  internal const string EventObjectsKind = "event-objects";

  /// <summary>Whether the player is available.</summary>
  internal const string PlayerAvailableKind = "player-available";

  /// <summary>The player's facts.</summary>
  internal const string PlayerKind = "player";

  /// <summary>The character's state.</summary>
  internal const string CharacterKind = "character";

  /// <summary>The logout event (<c>{type, code}</c>).</summary>
  internal const string LogoutKind = "logout";

  /// <summary>The territory-changed event (<c>{territory}</c>).</summary>
  internal const string TerritoryChangedKind = "territory-changed";

  private readonly IGame _inner;
  private readonly ICapsuleSink _sink;

  private readonly AnswerWatch<long?> _gil = AnswerWatch<long?>.ByValue(Door, GilKind);
  private readonly AnswerWatch<int?> _ventureTokens = AnswerWatch<int?>.ByValue(Door, VentureTokensKind);
  private readonly AnswerWatch<SealWallet?> _seals = AnswerWatch<SealWallet?>.ByValue(Door, SealsKind);
  private readonly AnswerWatch<BagState?> _bag = AnswerWatch<BagState?>.ByContent(Door, BagKind);
  private readonly AnswerWatch<IReadOnlySet<uint>?> _gearsets = AnswerWatch<IReadOnlySet<uint>?>.ByContent(Door, GearsetItemIdsKind,
    ids => ids?.OrderBy(id => id).ToArray());
  private readonly AnswerWatch<RetainerState?> _retainers = AnswerWatch<RetainerState?>.ByContent(Door, RetainersKind);
  private readonly AnswerWatch<SalvageState?> _salvage = AnswerWatch<SalvageState?>.ByContent(Door, SalvageKind);
  private readonly AnswerWatch<BoardListState?> _boardList = AnswerWatch<BoardListState?>.ByContent(Door, BoardListKind);
  private readonly AnswerWatch<int?> _gcSupplyTab = AnswerWatch<int?>.ByValue(Door, GcSupplyTabKind);
  private readonly AnswerWatch<uint> _territory = AnswerWatch<uint>.ByValue(Door, TerritoryKind);
  private readonly AnswerWatch<ConditionState> _conditions = AnswerWatch<ConditionState>.ByContent(Door, ConditionsKind, ConditionsShape);
  private readonly AnswerWatch<WindowState> _windows = AnswerWatch<WindowState>.ByValue(Door, WindowsKind);
  private readonly AnswerWatch<uint?> _teleportStatus = AnswerWatch<uint?>.ByValue(Door, TeleportStatusKind);
  private readonly AnswerWatch<IReadOnlyList<uint>?> _teleportList = AnswerWatch<IReadOnlyList<uint>?>.ByContent(Door, TeleportListKind);
  private readonly AnswerWatch<IReadOnlyList<WorldObject>> _eventObjects = AnswerWatch<IReadOnlyList<WorldObject>>.ByContent(Door, EventObjectsKind,
    objects => objects.Select(o => new RecordedObject(o.IsHousing, o.Name, o.Position)).ToArray());
  private readonly AnswerWatch<bool> _playerAvailable = AnswerWatch<bool>.ByValue(Door, PlayerAvailableKind);
  private readonly AnswerWatch<PlayerFacts?> _player = AnswerWatch<PlayerFacts?>.ByValue(Door, PlayerKind);
  private readonly AnswerWatch<CharacterState?> _character = AnswerWatch<CharacterState?>.ByContent(Door, CharacterKind);

  private readonly object _eventGate = new();
  private Action<int, int>? _logout;
  private Action<uint>? _territoryChanged;

  /// <summary>The Viewer <paramref name="inner"/>, recorded into whatever capsule <paramref name="sink"/> holds open.</summary>
  /// <exception cref="ArgumentNullException">No sink (see <see cref="CapsuleWrites.Require"/>).</exception>
  internal RecordingGame(IGame inner, ICapsuleSink sink)
  {
    _inner = inner;
    _sink = CapsuleWrites.Require(sink, nameof(RecordingGame));
  }

  /// <inheritdoc/>
  public long? Gil => _gil.Seen(_inner.Gil, _sink);

  /// <inheritdoc/>
  public int? VentureTokens => _ventureTokens.Seen(_inner.VentureTokens, _sink);

  /// <inheritdoc/>
  public SealWallet? Seals => _seals.Seen(_inner.Seals, _sink);

  /// <inheritdoc/>
  public BagState? Bag => _bag.Seen(_inner.Bag, _sink);

  /// <inheritdoc/>
  public IReadOnlySet<uint>? GearsetItemIds => _gearsets.Seen(_inner.GearsetItemIds, _sink);

  /// <inheritdoc/>
  public RetainerState? Retainers => _retainers.Seen(_inner.Retainers, _sink);

  /// <inheritdoc/>
  public SalvageState? Salvage => _salvage.Seen(_inner.Salvage, _sink);

  /// <inheritdoc/>
  public BoardListState? BoardList => _boardList.Seen(_inner.BoardList, _sink);

  /// <inheritdoc/>
  public int? GcSupplyTab => _gcSupplyTab.Seen(_inner.GcSupplyTab, _sink);

  /// <inheritdoc/>
  public uint Territory => _territory.Seen(_inner.Territory, _sink);

  /// <inheritdoc/>
  public ConditionState Conditions => _conditions.Seen(_inner.Conditions, _sink);

  /// <inheritdoc/>
  public WindowState Windows => _windows.Seen(_inner.Windows, _sink);

  /// <inheritdoc/>
  public uint? TeleportStatus => _teleportStatus.Seen(_inner.TeleportStatus, _sink);

  /// <inheritdoc/>
  public IReadOnlyList<uint>? TeleportList => _teleportList.Seen(_inner.TeleportList, _sink);

  /// <inheritdoc/>
  public IReadOnlyList<WorldObject> EventObjects => _eventObjects.Seen(_inner.EventObjects, _sink);

  /// <inheritdoc/>
  public bool PlayerAvailable => _playerAvailable.Seen(_inner.PlayerAvailable, _sink);

  /// <inheritdoc/>
  public PlayerFacts? Player => _player.Seen(_inner.Player, _sink);

  /// <inheritdoc/>
  public CharacterState? Character => _character.Seen(_inner.Character, _sink);

  /// <inheritdoc/>
  public event Action<int, int>? Logout
  {
    add => Relay(ref _logout, value, adding: true, () => _inner.Logout += OnLogout, () => _inner.Logout -= OnLogout);
    remove => Relay(ref _logout, value, adding: false, () => _inner.Logout += OnLogout, () => _inner.Logout -= OnLogout);
  }

  /// <inheritdoc/>
  public event Action<uint>? TerritoryChanged
  {
    add => Relay(ref _territoryChanged, value, adding: true,
      () => _inner.TerritoryChanged += OnTerritoryChanged, () => _inner.TerritoryChanged -= OnTerritoryChanged);
    remove => Relay(ref _territoryChanged, value, adding: false,
      () => _inner.TerritoryChanged += OnTerritoryChanged, () => _inner.TerritoryChanged -= OnTerritoryChanged);
  }

  /// <summary>
  /// Adds or removes one subscriber of this Viewer's event, and holds the real Viewer's event
  /// only while this one has any: <paramref name="hook"/> with the first subscriber,
  /// <paramref name="unhook"/> after the last - so the real Viewer's hook-on-first-subscriber
  /// behaviour is unchanged.
  /// </summary>
  private void Relay<T>(ref T? handlers, T? value, bool adding, Action hook, Action unhook) where T : Delegate
  {
    lock (_eventGate)
    {
      var had = handlers is not null;
      handlers = (T?)(adding ? Delegate.Combine(handlers, value) : Delegate.Remove(handlers, value));
      var has = handlers is not null;
      if (!had && has) hook();
      else if (had && !has) unhook();
    }
  }

  private void OnLogout(int type, int code)
  {
    if (CapsuleWrites.IsOpen(_sink)) CapsuleWrites.Write(_sink, Door, LogoutKind, new { type, code });
    _logout?.Invoke(type, code);
  }

  private void OnTerritoryChanged(uint territory)
  {
    if (CapsuleWrites.IsOpen(_sink)) CapsuleWrites.Write(_sink, Door, TerritoryChangedKind, new { territory });
    _territoryChanged?.Invoke(territory);
  }

  /// <summary>The condition flags as data: how many the game holds, and the ordinals set.</summary>
  private static object ConditionsShape(ConditionState conditions)
  {
    var set = new List<int>();
    for (var i = 0; i < conditions.Count; i++)
      if (conditions[i]) set.Add(i);
    return new { count = conditions.Count, set };
  }

  /// <summary>An event object as recorded: everything but its address.</summary>
  private readonly record struct RecordedObject(bool IsHousing, string Name, Vector3 Position);
}
