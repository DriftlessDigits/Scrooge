using System;
using System.Collections.Generic;
using System.Linq;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace Scrooge;

/// <summary>
/// Live <see cref="IGame"/> implementation reading ClientStructs singletons, Dalamud
/// client state, condition flags, object table, and ECommons player helpers with
/// full null-guarding on every pointer dereference.
///
/// <para>Per-frame domains (bag, roster, salvage list, condition flags, event objects,
/// character state) reuse the prior immutable snapshot object whenever a full comparison
/// shows no field changed. Event objects still read targetable names each call to detect
/// renames.</para>
///
/// <para>Session events (<see cref="Logout"/>, <see cref="TerritoryChanged"/>) hook
/// <c>Svc.ClientState</c> lazily on first subscriber and unhook on last subscriber.</para>
///
/// <para>Live-only window lookups and reads live in domain partials (<c>LiveGame.Windows.cs</c>,
/// <c>LiveGame.Retainer.cs</c>, <c>LiveGame.TurnIn.cs</c>); game actions live on
/// <see cref="LiveActor"/>.</para>
/// </summary>
internal sealed unsafe partial class LiveGame : IGame
{
  /// <summary>
  /// Venture token item ID (21072). Callers treat a 0 stock count as ambiguous rather than
  /// forcing a hard override.
  /// </summary>
  private const uint VentureTokenItemId = 21072;

  /// <summary>Action id 5 = Teleport, the shared "cast it" action every aetheryte port uses.</summary>
  private const uint TeleportActionId = 5;

  /// <summary>
  /// Guards the reusable read buffers and the previous answers they are compared against
  /// (bag, roster and its name bytes, salvage list, condition flags, event objects, player
  /// state): a read fills a buffer, compares it with the last answer and may
  /// replace that answer, and two readers interleaving would hand one of them the other's
  /// half-filled buffer.
  /// </summary>
  private readonly object _gate = new();

  private readonly List<BagSlot> _bagRead = new(160);
  private BagState? _bag;

  private readonly List<nint> _rosterRead = new(10);
  private RetainerState? _retainers;
  private byte[][] _rosterNames = [];
  private byte[]? _activeName;

  private readonly List<SalvageRow> _salvageRead = new(160);
  private SalvageState? _salvage;

  private readonly List<bool> _conditionRead = new(128);
  private ConditionState? _conditions;

  private readonly List<WorldObject> _objectRead = new(16);
  private IReadOnlyList<WorldObject> _objects = Array.Empty<WorldObject>();

  private readonly float[] _desynthRead = new float[CharacterState.DesynthJobCount];
  private CharacterState? _character;

  // ==========================================================================
  // The wallet
  // ==========================================================================

  /// <inheritdoc/>
  public long? Gil
  {
    get
    {
      var im = InventoryManager.Instance();
      if (im == null) return null;
      return (long)im->GetGil();
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// Uses <c>GetInventoryItemCount</c> so the inventory manager resolves the proper token
  /// container; callers treat 0 as ambiguous rather than forcing a hard override.
  /// </remarks>
  public int? VentureTokens
  {
    get
    {
      var im = InventoryManager.Instance();
      if (im == null) return null;
      return im->GetInventoryItemCount(VentureTokenItemId);
    }
  }

  /// <inheritdoc/>
  public SealWallet? Seals
  {
    get
    {
      var ps = PlayerState.Instance();
      if (ps == null) return null;
      var gc = ps->GrandCompany;
      if (gc == 0) return new SealWallet(0, 0, 0);

      var im = InventoryManager.Instance();
      if (im == null) return null;
      return new SealWallet(gc, im->GetCompanySeals(gc), im->GetMaxCompanySeals(gc));
    }
  }

  // ==========================================================================
  // The inventory
  // ==========================================================================

  /// <inheritdoc/>
  public BagState? Bag
  {
    get
    {
      var im = InventoryManager.Instance();
      if (im == null) return null;

      lock (_gate)
      {
        _bagRead.Clear();
        uint readable = 0;
        foreach (var page in BagPages.Main)
        {
          var container = im->GetInventoryContainer((InventoryType)page);
          if (container == null) continue;
          readable |= 1u << (int)page;
          for (var i = 0; i < container->Size; i++)
          {
            var slot = container->GetInventorySlot(i);
            if (slot == null) continue;
            _bagRead.Add(SlotOf(page, i, slot));
          }
        }

        if (_bag is { } last && last.ReadablePages == readable && Same(_bagRead, last.Slots)) return last;
        return _bag = new BagState(readable, Freeze(_bagRead));
      }
    }
  }

  /// <inheritdoc/>
  public IReadOnlySet<uint>? GearsetItemIds
  {
    get
    {
      var module = RaptureGearsetModule.Instance();
      if (module == null) return null;

      var ids = new HashSet<uint>();
      for (var i = 0; i < 100; i++) // gearset count cap
      {
        var entry = module->GetGearset(i);
        if (entry == null || !entry->Flags.HasFlag(RaptureGearsetModule.GearsetFlag.Exists))
          continue;

        foreach (var slot in entry->Items)
        {
          if (slot.ItemId == 0) continue;
          ids.Add(slot.ItemId);
        }
      }
      return ids;
    }
  }

  /// <summary>One slot as plain data. Materia is "any of the five slots filled".</summary>
  private static BagSlot SlotOf(uint container, int index, InventoryItem* slot)
  {
    var hasMateria = false;
    for (var m = 0; m < 5; m++)
    {
      if (slot->Materia[m] != 0) { hasMateria = true; break; }
    }
    return new BagSlot(container, index, slot->ItemId, slot->Quantity,
      (slot->Flags & InventoryItem.ItemFlags.HighQuality) != 0,
      slot->SpiritbondOrCollectability, hasMateria);
  }

  // ==========================================================================
  // The retainers
  // ==========================================================================

  /// <inheritdoc/>
  /// <remarks>
  /// Iterates retainers by sorted index and compares raw name bytes so unchanged frames
  /// avoid decoding strings.
  /// </remarks>
  public RetainerState? Retainers
  {
    get
    {
      var rm = RetainerManager.Instance();
      if (rm == null) return null;

      lock (_gate)
      {
        _rosterRead.Clear();
        for (uint i = 0; i < rm->GetRetainerCount(); i++)
        {
          var retainer = rm->GetRetainerBySortedIndex(i);
          if (retainer != null) _rosterRead.Add((nint)retainer);
        }
        var active = rm->GetActiveRetainer();

        if (_retainers is { } last && SameRoster(last, active)) return last;

        var roster = new RetainerEntry[_rosterRead.Count];
        var names = new byte[_rosterRead.Count][];
        for (var i = 0; i < roster.Length; i++)
        {
          var r = (RetainerManager.Retainer*)_rosterRead[i];
          roster[i] = EntryOf(r);
          names[i] = r->Name.ToArray();
        }
        _rosterNames = names;
        _activeName = active == null ? null : active->Name.ToArray();
        return _retainers = new RetainerState(Array.AsReadOnly(roster), active == null ? null : EntryOf(active));
      }
    }
  }

  private static RetainerEntry EntryOf(RetainerManager.Retainer* r)
    => new(r->RetainerId, r->NameString ?? "", r->Available, r->VentureId, (long)r->VentureComplete, r->Gil);

  /// <summary>Every field of the roster just walked (and the active retainer) equals the last answer's.</summary>
  private bool SameRoster(RetainerState last, RetainerManager.Retainer* active)
  {
    if (last.Roster.Count != _rosterRead.Count || _rosterNames.Length != _rosterRead.Count) return false;
    for (var i = 0; i < _rosterRead.Count; i++)
    {
      var r = (RetainerManager.Retainer*)_rosterRead[i];
      if (!SameEntry(r, last.Roster[i], _rosterNames[i])) return false;
    }
    if (active == null) return last.Active is null;
    return last.Active is { } a && _activeName is { } bytes && SameEntry(active, a, bytes);
  }

  private static bool SameEntry(RetainerManager.Retainer* r, RetainerEntry e, byte[] nameBytes)
    => r->RetainerId == e.RetainerId
      && r->Available == e.Available
      && r->VentureId == e.VentureId
      && (long)r->VentureComplete == e.VentureComplete
      && r->Gil == e.Gil
      && r->Name.SequenceEqual(nameBytes);

  // ==========================================================================
  // The windows' agents
  // ==========================================================================

  /// <inheritdoc/>
  /// <remarks>
  /// SalvageListItem.ItemId is a game-internal id that does not map to the Item sheet, so
  /// each row carries the inventory slot it points at, read from the inventory manager -
  /// any container the agent names, the armoury included. A row whose container or slot
  /// the game will not hand over carries no item.
  /// </remarks>
  public SalvageState? Salvage
  {
    get
    {
      var agent = AgentSalvage.Instance();
      if (agent == null) return null;
      var im = InventoryManager.Instance();

      lock (_gate)
      {
        _salvageRead.Clear();
        var count = (int)agent->ItemCount;
        for (var i = 0; i < count; i++)
        {
          var entry = agent->ItemList[i];
          var container = (uint)entry.InventoryType;
          var index = (int)entry.InventorySlot;
          BagSlot? item = null;
          if (im != null)
          {
            var slots = im->GetInventoryContainer(entry.InventoryType);
            if (slots != null)
            {
              var slot = slots->GetInventorySlot(index);
              if (slot != null) item = SlotOf(container, index, slot);
            }
          }
          _salvageRead.Add(new SalvageRow(container, index, item));
        }
        var category = (int)agent->SelectedCategory;

        if (_salvage is { } last && last.Category == category && Same(_salvageRead, last.Rows)) return last;
        return _salvage = new SalvageState(category, Freeze(_salvageRead));
      }
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// The compare-price offerings packet carries only page 1; <c>InfoProxyItemSearch</c>
  /// holds up to 100 listings populated by <c>AddPage</c> packets. Read on board batches.
  /// </remarks>
  public BoardListState? BoardList
  {
    get
    {
      var module = InfoModule.Instance();
      if (module == null) return null;
      var proxy = (InfoProxyItemSearch*)module->GetInfoProxyById(InfoProxyId.ItemSearch);
      if (proxy == null) return null;

      var held = (int)proxy->ListingCount;
      var listings = proxy->Listings;
      var rows = new List<BoardRow>();
      for (var i = 0; i < held && i < listings.Length; i++)
      {
        ref var l = ref listings[i];
        rows.Add(new BoardRow(l.ItemId, l.ListingId, (long)l.UnitPrice, l.RetainerId, l.IsHqItem,
          l.CharacterName.ToString(), (int)l.Quantity));
      }
      return new BoardListState(proxy->SearchItemId, held, rows);
    }
  }

  /// <inheritdoc/>
  public int? GcSupplyTab
  {
    get
    {
      var agent = AgentGrandCompanySupply.Instance();
      return agent == null ? null : agent->SelectedTab;
    }
  }

  // ==========================================================================
  // The place
  // ==========================================================================

  /// <inheritdoc/>
  public uint Territory => Svc.ClientState.TerritoryType;

  /// <inheritdoc/>
  public ConditionState Conditions
  {
    get
    {
      lock (_gate)
      {
        _conditionRead.Clear();
        var condition = Svc.Condition;
        var max = condition.MaxEntries;
        for (var i = 0; i < max; i++) _conditionRead.Add(condition[i]);

        if (_conditions is { } last && last.Count == _conditionRead.Count)
        {
          var same = true;
          for (var i = 0; i < _conditionRead.Count && same; i++) same = last[i] == _conditionRead[i];
          if (same) return last;
        }
        return _conditions = new ConditionState(_conditionRead);
      }
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// Value snapshot of the six addon open/ready states used for stage location checks.
  /// </remarks>
  public WindowState Windows => new(
    Window("RetainerList"),
    Window("RetainerSellList"),
    Window("RetainerHistory"),
    Window("SelectString"),
    Window("GrandCompanySupplyList"),
    Window("SalvageItemSelector"));

  /// <summary>
  /// The pure condition-flag numbers (<see cref="Rounds.RoundLocation"/>, which cannot see
  /// Dalamud) checked one-to-one against Dalamud's own <c>ConditionFlag</c>: one line per flag
  /// whose number moved, naming the flag and both numbers; empty when every pin holds. A
  /// Dalamud update that renumbered a flag would otherwise have the occupancy check read the
  /// wrong flag in silence. Run once at plugin load, which logs each line as an error.
  /// </summary>
  internal static List<string> ConditionFlagDrift()
  {
    var drift = new List<string>();
    void Pin(string name, int pure, Dalamud.Game.ClientState.Conditions.ConditionFlag live)
    {
      if (pure != (int)live)
        drift.Add($"[Viewer] ConditionFlag.{name} is {(int)live} in Dalamud but RoundLocation reads {pure} - the occupancy check is reading the wrong flag.");
    }
    Pin(nameof(Rounds.RoundLocation.Occupied), Rounds.RoundLocation.Occupied, Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied);
    Pin(nameof(Rounds.RoundLocation.Occupied30), Rounds.RoundLocation.Occupied30, Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied30);
    Pin(nameof(Rounds.RoundLocation.OccupiedInEvent), Rounds.RoundLocation.OccupiedInEvent, Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInEvent);
    Pin(nameof(Rounds.RoundLocation.OccupiedInQuestEvent), Rounds.RoundLocation.OccupiedInQuestEvent, Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInQuestEvent);
    Pin(nameof(Rounds.RoundLocation.Occupied33), Rounds.RoundLocation.Occupied33, Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied33);
    Pin(nameof(Rounds.RoundLocation.Occupied38), Rounds.RoundLocation.Occupied38, Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied38);
    Pin(nameof(Rounds.RoundLocation.Occupied39), Rounds.RoundLocation.Occupied39, Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39);
    Pin(nameof(Rounds.RoundLocation.OccupiedSummoningBell), Rounds.RoundLocation.OccupiedSummoningBell, Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedSummoningBell);
    return drift;
  }

  /// <summary>One window by its addon name: open when the game holds it, ready when it is also shown and loaded.</summary>
  private static WindowFacts Window(string name)
  {
    if (!ECommons.GenericHelpers.TryGetAddonByName<FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase>(name, out var addon))
      return default;
    return new WindowFacts(true, ECommons.GenericHelpers.IsAddonReady(addon));
  }

  /// <inheritdoc/>
  /// <remarks>
  /// <c>ActionManager.GetActionStatus</c> on the Teleport action itself: the game's own answer
  /// about combat, occupancy, duty-bound and everything else it will grow later.
  /// </remarks>
  public uint? TeleportStatus
  {
    get
    {
      var am = ActionManager.Instance();
      if (am == null) return null;
      return am->GetActionStatus(ActionType.Action, TeleportActionId);
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// Telepo's TeleportList is populated by UpdateAetheryteList (an act - the port's caller
  /// makes it first, as the game's own Teleport window does); this reads what it built.
  /// </remarks>
  public IReadOnlyList<uint>? TeleportList
  {
    get
    {
      var telepo = Telepo.Instance();
      if (telepo == null) return null;
      var ids = new List<uint>();
      foreach (var entry in telepo->TeleportList)
        ids.Add(entry.AetheryteId);
      return ids;
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// Includes both <c>EventObj</c> and <c>HousingEventObject</c> (for housing bells),
  /// filtered to targetable objects whose interactions can succeed.
  /// </remarks>
  public IReadOnlyList<WorldObject> EventObjects
  {
    get
    {
      lock (_gate)
      {
        _objectRead.Clear();
        foreach (var obj in Svc.Objects)
        {
          if (obj is null || !obj.IsValid()) continue;
          if (obj.ObjectKind is not (Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj
              or Dalamud.Game.ClientState.Objects.Enums.ObjectKind.HousingEventObject)) continue;
          if (!obj.IsTargetable) continue;
          _objectRead.Add(new WorldObject(obj.Address,
            obj.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.HousingEventObject,
            obj.Name.TextValue, obj.Position));
        }

        if (Same(_objectRead, _objects)) return _objects;
        return _objects = Freeze(_objectRead);
      }
    }
  }

  // ==========================================================================
  // The player
  // ==========================================================================

  /// <inheritdoc/>
  public bool PlayerAvailable => ECommons.GameHelpers.Player.Available;

  /// <inheritdoc/>
  public PlayerFacts? Player
  {
    get
    {
      if (!ECommons.GameHelpers.Player.Available
          || ECommons.GameHelpers.Player.Object is not { } me)
        return null;
      return new PlayerFacts(me.HomeWorld.RowId, me.Position);
    }
  }

  /// <inheritdoc/>
  public CharacterState? Character
  {
    get
    {
      var ps = PlayerState.Instance();
      if (ps == null) return null;

      lock (_gate)
      {
        var gc = ps->GrandCompany;
        for (var j = 0; j < CharacterState.DesynthJobCount; j++)
          _desynthRead[j] = ps->GetDesynthesisLevel(CharacterState.FirstDesynthJob + (uint)j);

        if (_character is { } last && last.GrandCompany == gc)
        {
          var same = true;
          for (var j = 0; j < CharacterState.DesynthJobCount && same; j++) same = last.DesynthLevels[j] == _desynthRead[j];
          if (same) return last;
        }
        return _character = new CharacterState(gc, Array.AsReadOnly((float[])_desynthRead.Clone()));
      }
    }
  }

  // ==========================================================================
  // The session events
  // ==========================================================================

  private readonly object _eventGate = new();
  private readonly Relay<Action<int, int>> _logout;
  private readonly Relay<Action<uint>> _territoryChanged;

  /// <summary>Builds the two relays; neither hooks anything until its first subscriber arrives.</summary>
  internal LiveGame()
  {
    _logout = new Relay<Action<int, int>>(_eventGate,
      hook: () => Svc.ClientState.Logout += OnLogout,
      unhook: () => Svc.ClientState.Logout -= OnLogout);
    _territoryChanged = new Relay<Action<uint>>(_eventGate,
      hook: () => Svc.ClientState.TerritoryChanged += OnTerritoryChanged,
      unhook: () => Svc.ClientState.TerritoryChanged -= OnTerritoryChanged);
  }

  /// <inheritdoc/>
  public event Action<int, int>? Logout
  {
    add => _logout.Add(value);
    remove => _logout.Remove(value);
  }

  /// <inheritdoc/>
  public event Action<uint>? TerritoryChanged
  {
    add => _territoryChanged.Add(value);
    remove => _territoryChanged.Remove(value);
  }

  private void OnLogout(int type, int code) => _logout.Subscribers?.Invoke(type, code);

  private void OnTerritoryChanged(uint territoryId) => _territoryChanged.Subscribers?.Invoke(territoryId);

  /// <summary>
  /// One re-raised session event: its subscribers, combined exactly as a field-like event
  /// combines them (so they hear it in subscription order), and the client-state hook, put
  /// up when the first subscriber arrives and taken down when the last leaves. The hook and
  /// the unhook run under the Viewer's event lock, beside the change that caused them.
  /// </summary>
  private sealed class Relay<T> where T : Delegate
  {
    private readonly object _lock;
    private readonly Action _hook;
    private readonly Action _unhook;

    /// <summary>A relay that runs <paramref name="hook"/> on its first subscriber and <paramref name="unhook"/> after its last, under <paramref name="gate"/>.</summary>
    internal Relay(object gate, Action hook, Action unhook)
    {
      _lock = gate;
      _hook = hook;
      _unhook = unhook;
    }

    /// <summary>Every subscriber, in subscription order; null when none.</summary>
    internal T? Subscribers { get; private set; }

    /// <summary>Whether the client-state event is hooked (there is at least one subscriber).</summary>
    internal bool Hooked { get; private set; }

    /// <summary>Adds a subscriber, hooking the client-state event if it is the first.</summary>
    internal void Add(T? value)
    {
      lock (_lock)
      {
        Subscribers = (T?)Delegate.Combine(Subscribers, value);
        if (Subscribers != null && !Hooked)
        {
          _hook();
          Hooked = true;
        }
      }
    }

    /// <summary>Removes a subscriber, unhooking the client-state event if it was the last.</summary>
    internal void Remove(T? value)
    {
      lock (_lock)
      {
        Subscribers = (T?)Delegate.Remove(Subscribers, value);
        if (Subscribers == null && Hooked)
        {
          _unhook();
          Hooked = false;
        }
      }
    }
  }

  // ==========================================================================
  // The comparison
  // ==========================================================================

  /// <summary>The read just made equals the last answer, element for element.</summary>
  private static bool Same<T>(List<T> read, IReadOnlyList<T> last) where T : struct, IEquatable<T>
  {
    if (read.Count != last.Count) return false;
    for (var i = 0; i < read.Count; i++)
      if (!read[i].Equals(last[i])) return false;
    return true;
  }

  /// <summary>A read-only copy of the read, to hand out as an answer that never changes under its holder.</summary>
  private static IReadOnlyList<T> Freeze<T>(List<T> read) => Array.AsReadOnly(read.ToArray());
}
