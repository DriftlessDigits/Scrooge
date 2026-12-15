#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// THE VIEWER, replayed: an <see cref="IGame"/> rebuilt from recorded state,
/// never a tape of calls. Each domain answers the latest whole state recorded at or
/// before the replay's position, however often and in whatever order the code asks, so changed
/// code that asks new questions of a domain the Round read still gets answers. "At or before"
/// reaches to the position's horizon (<see cref="ReplaySession.Horizon"/>): a state is recorded
/// just after the record whose handling read it. A domain the Round never read by then stops
/// the replay: the capsule cannot say what the game held. The two session events are raised when the replay steps onto their record. Debug-only.
/// </summary>
internal sealed class ReplayGame : IGame
{
  private readonly ReplaySession _session;

  /// <summary>Per domain (kind), the indexes of its records in stream order.</summary>
  private readonly Dictionary<string, List<int>> _byKind = [];

  /// <summary>Each record's payload read back once, by index.</summary>
  private readonly Dictionary<int, object?> _read = [];

  private readonly object _gate = new();

  internal ReplayGame(ReplaySession session)
  {
    _session = session;
    for (var i = 0; i < session.Records.Count; i++)
    {
      var r = session.Records[i];
      if (r.Door != RecordingGame.Door) continue;
      if (!_byKind.TryGetValue(r.Kind, out var list)) _byKind[r.Kind] = list = [];
      list.Add(i);
    }
  }

  /// <inheritdoc/>
  public long? Gil => State<long?>(RecordingGame.GilKind);
  /// <inheritdoc/>
  public int? VentureTokens => State<int?>(RecordingGame.VentureTokensKind);
  /// <inheritdoc/>
  public SealWallet? Seals => State<SealWallet?>(RecordingGame.SealsKind);
  /// <inheritdoc/>
  public BagState? Bag => State<BagState?>(RecordingGame.BagKind);

  /// <inheritdoc/>
  public IReadOnlySet<uint>? GearsetItemIds
    => State(RecordingGame.GearsetItemIdsKind, p => p.Deserialize<uint[]?>(CapsuleWrites.Json) is { } ids ? (IReadOnlySet<uint>)ids.ToHashSet() : null);

  /// <inheritdoc/>
  public RetainerState? Retainers => State<RetainerState?>(RecordingGame.RetainersKind);
  /// <inheritdoc/>
  public SalvageState? Salvage => State<SalvageState?>(RecordingGame.SalvageKind);
  /// <inheritdoc/>
  public BoardListState? BoardList => State<BoardListState?>(RecordingGame.BoardListKind);
  /// <inheritdoc/>
  public int? GcSupplyTab => State<int?>(RecordingGame.GcSupplyTabKind);
  /// <inheritdoc/>
  public uint Territory => State<uint>(RecordingGame.TerritoryKind);

  /// <inheritdoc/>
  public ConditionState Conditions => State(RecordingGame.ConditionsKind, ConditionsOf)!;

  /// <inheritdoc/>
  public WindowState Windows => State<WindowState>(RecordingGame.WindowsKind);
  /// <inheritdoc/>
  public uint? TeleportStatus => State<uint?>(RecordingGame.TeleportStatusKind);
  /// <inheritdoc/>
  public IReadOnlyList<uint>? TeleportList => State<uint[]?>(RecordingGame.TeleportListKind);

  /// <inheritdoc/>
  public IReadOnlyList<WorldObject> EventObjects
    => State(RecordingGame.EventObjectsKind, p => (IReadOnlyList<WorldObject>)p.Deserialize<RecordedObject[]>(CapsuleWrites.Json)!
      .Select(o => new WorldObject(0, o.IsHousing, o.Name, o.Position)).ToArray())!;

  /// <inheritdoc/>
  public bool PlayerAvailable => State<bool>(RecordingGame.PlayerAvailableKind);
  /// <inheritdoc/>
  public PlayerFacts? Player => State<PlayerFacts?>(RecordingGame.PlayerKind);
  /// <inheritdoc/>
  public CharacterState? Character => State<CharacterState?>(RecordingGame.CharacterKind);

  /// <inheritdoc/>
  public event Action<int, int>? Logout;
  /// <inheritdoc/>
  public event Action<uint>? TerritoryChanged;

  /// <summary>The replay stepped onto a Viewer record: a recorded session event is raised now, in stream order.</summary>
  internal void Passed(CapsuleRecord record)
  {
    if (record.Kind == RecordingGame.LogoutKind)
      Logout?.Invoke(record.Payload.GetProperty("type").GetInt32(), record.Payload.GetProperty("code").GetInt32());
    else if (record.Kind == RecordingGame.TerritoryChangedKind)
      TerritoryChanged?.Invoke(record.Payload.GetProperty("territory").GetUInt32());
  }

  private T State<T>(string kind) => State(kind, p => p.Deserialize<T>(CapsuleWrites.Json))!;

  /// <summary>The latest recorded state of <paramref name="kind"/> at or before the position, read once per record.</summary>
  private T? State<T>(string kind, Func<JsonElement, T?> read)
  {
    var at = _session.Horizon;
    var index = -1;
    if (_byKind.TryGetValue(kind, out var list))
    {
      var found = list.BinarySearch(at);
      var before = found >= 0 ? found : ~found - 1;
      if (before >= 0) index = list[before];
    }
    if (index < 0)
      throw _session.Stop(RecordingGame.Door, $"for '{kind}' before the Round had read it");
    lock (_gate)
    {
      if (!_read.TryGetValue(index, out var value))
        _read[index] = value = read(_session.Records[index].Payload);
      return (T?)value;
    }
  }

  /// <summary>The recorded conditions, <c>{count, set}</c>, back to the whole flag array.</summary>
  private static ConditionState ConditionsOf(JsonElement p)
  {
    var flags = new bool[p.GetProperty("count").GetInt32()];
    foreach (var f in p.GetProperty("set").EnumerateArray()) flags[f.GetInt32()] = true;
    return new ConditionState(flags);
  }

  /// <summary>An event object as recorded: its native address is never saved, so a replayed one has none.</summary>
  private readonly record struct RecordedObject(bool IsHousing, string Name, Vector3 Position);
}
#endif
