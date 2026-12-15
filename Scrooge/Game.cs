using System;
using System.Collections.Generic;
using System.Numerics;

namespace Scrooge;

/// <summary>
/// Read-only game-state boundary for the plugin: bags, retainers, wallet, tokens, seals,
/// gearsets, salvage list, market-board proxy, player state, and location. Enforced by
/// <c>Scrooge.Tests/OrderRuleTests</c> so direct client-state singletons are not read
/// elsewhere (UI addon lookups sit outside this boundary; actions go through <see cref="IActor"/>).
///
/// <para><b>Whole-state domain answers.</b> Each property returns a complete domain snapshot
/// (whole bag, whole retainer roster, whole proxy list), and lookups over those snapshots
/// live in pure test-linked helpers (<see cref="GameReads"/>, <see cref="Bags"/>) driven in
/// tests by <c>FakeGame</c>. Recording whole snapshots preserves every input replays need.</para>
///
/// <para><b>Split into domains</b> so callers read only what they need (e.g., per-frame gil
/// polling reads only <see cref="Gil"/> without scanning bags or retainers). Live execution
/// wraps <c>LiveGame</c> in <c>Plugin.Game</c> (<c>Recording/RecordingGame.cs</c> records
/// answers while a capsule is open); Dalamud-free and linked into <c>Scrooge.Tests</c>.</para>
/// </summary>
internal interface IGame
{
  /// <summary>
  /// The wallet's gil as the game holds it: null when the inventory manager is
  /// unreadable, and the game's ZERO read passed through as 0 (it answers zero for an
  /// instant on logout and zoning). <see cref="GameReads.PlayerGil"/> is the reading
  /// every caller wants, with the phantom rule applied.
  /// </summary>
  long? Gil { get; }

  /// <summary>Venture token stock (the game resolves the currency container itself), or null when the inventory is unreadable.</summary>
  int? VentureTokens { get; }

  /// <summary>
  /// The Grand Company seal wallet: the player's company and its seals, current and cap.
  /// Null when the player state or the inventory is unreadable; a player with no company
  /// reads company 0 with no seals.
  /// </summary>
  SealWallet? Seals { get; }

  /// <summary>The four main inventory pages, every slot including the empty ones; null when the inventory manager is unreadable.</summary>
  BagState? Bag { get; }

  /// <summary>
  /// Every item id a saved gearset names (an HQ piece carries its +1,000,000 key, as the
  /// game stores it); null when the gearset module is unreadable.
  /// </summary>
  IReadOnlySet<uint>? GearsetItemIds { get; }

  /// <summary>The retainer roster in sorted order and the retainer the game calls active; null when the retainer manager is unreadable.</summary>
  RetainerState? Retainers { get; }

  /// <summary>The desynthesis agent's list, each row with the slot it points at; null when the agent is unreadable.</summary>
  SalvageState? Salvage { get; }

  /// <summary>The market board's own search proxy - the item it holds and its listing array; null when the proxy is unreadable.</summary>
  BoardListState? BoardList { get; }

  /// <summary>The Grand Company supply window's selected tab (0 supply, 1 provisioning, 2 expert delivery), or null when its agent is unreadable.</summary>
  int? GcSupplyTab { get; }

  /// <summary>The territory the player stands in (the TerritoryType row; 0 between areas).</summary>
  uint Territory { get; }

  /// <summary>Every condition flag the game holds, set or not.</summary>
  ConditionState Conditions { get; }

  /// <summary>
  /// The game windows the Round's location questions name (the retainer bell's, the Grand
  /// Company supply list), each open or not and ready or not - the Viewer's window answer,
  /// not a general window lookup.
  /// </summary>
  WindowState Windows { get; }

  /// <summary>The game's own answer about casting Teleport right now: 0 is castable, anything else its refusal code; null when the action manager is unreadable.</summary>
  uint? TeleportStatus { get; }

  /// <summary>The aetheryte ids in the teleport list, as the game last built it; null when the teleport system is unreadable.</summary>
  IReadOnlyList<uint>? TeleportList { get; }

  /// <summary>The valid, targetable event objects in the object table (plain and housing), with their names and positions.</summary>
  IReadOnlyList<WorldObject> EventObjects { get; }

  /// <summary>Whether the player's own game object exists - false while logged out or loading.</summary>
  bool PlayerAvailable { get; }

  /// <summary>The loaded player's home world and position; null when the player is not loaded.</summary>
  PlayerFacts? Player { get; }

  /// <summary>The player state's company and desynthesis skills; null when the player state is unreadable.</summary>
  CharacterState? Character { get; }

  /// <summary>The session ended (the game's logout type and code).</summary>
  event Action<int, int>? Logout;

  /// <summary>The player arrived in a new territory (its TerritoryType row).</summary>
  event Action<uint>? TerritoryChanged;
}

/// <summary>The Grand Company seal wallet: which company, its seals now, and the cap for the player's rank.</summary>
internal readonly record struct SealWallet(byte GcId, uint Current, uint Max);

/// <summary>The four main inventory pages' ordinals (the game's InventoryType values), in walk order - the one definition.</summary>
internal static class BagPages
{
  /// <summary>Inventory page 1.</summary>
  internal const uint Inventory1 = 0;

  /// <summary>Inventory page 2.</summary>
  internal const uint Inventory2 = 1;

  /// <summary>Inventory page 3.</summary>
  internal const uint Inventory3 = 2;

  /// <summary>Inventory page 4.</summary>
  internal const uint Inventory4 = 3;

  /// <summary>The four main pages, in order.</summary>
  internal static readonly uint[] Main = [Inventory1, Inventory2, Inventory3, Inventory4];
}

/// <summary>
/// One inventory slot as plain data, lifted out of native memory before any caller sees
/// it. <c>ItemId == 0</c> is an empty slot.
/// </summary>
/// <param name="Container">The page (an InventoryType ordinal, <see cref="BagPages"/>).</param>
/// <param name="Index">The slot's index on its page.</param>
/// <param name="ItemId">The item, NQ id (quality is <paramref name="IsHq"/>); 0 when empty.</param>
/// <param name="Quantity">The stack size.</param>
/// <param name="IsHq">The high-quality flag.</param>
/// <param name="Spiritbond">Spiritbond in hundredths (10,000 = 100%), or the collectability of a collectable.</param>
/// <param name="HasMateria">Any of the five materia slots is filled.</param>
internal readonly record struct BagSlot(
  uint Container, int Index, uint ItemId, int Quantity, bool IsHq, ushort Spiritbond, bool HasMateria);

/// <summary>
/// The four main pages as the game holds them: every slot of every page that could be
/// read, empties included, in page then slot order.
/// </summary>
/// <param name="ReadablePages">Bit <c>n</c> set = page <c>n</c> was read (a page the game would not hand over is absent, not empty).</param>
/// <param name="Slots">The slots, in walk order.</param>
internal sealed record BagState(uint ReadablePages, IReadOnlyList<BagSlot> Slots)
{
  /// <summary>Whether the page with this ordinal was read.</summary>
  internal bool PageRead(uint container) => container < 32 && (ReadablePages & (1u << (int)container)) != 0;

  /// <summary>Whether all four main pages (<see cref="BagPages.Main"/>) were read - the whole bag, not part of it.</summary>
  internal bool AllMainPagesRead
  {
    get
    {
      foreach (var page in BagPages.Main)
        if (!PageRead(page)) return false;
      return true;
    }
  }
}

/// <summary>One retainer as the manager holds it.</summary>
/// <param name="RetainerId">The retainer's id (the board names sellers by it).</param>
/// <param name="Name">The name, "" when the game holds none.</param>
/// <param name="Available">The game lists the retainer as available.</param>
/// <param name="VentureId">The RetainerTask row of the venture out; 0 when none.</param>
/// <param name="VentureComplete">When the venture completes, unix seconds; 0 when none.</param>
/// <param name="Gil">The retainer's gil, as last read at a bell.</param>
internal readonly record struct RetainerEntry(
  ulong RetainerId, string Name, bool Available, uint VentureId, long VentureComplete, long Gil)
{
  /// <summary>An available retainer with a venture out - the one filter the venture lookups share.</summary>
  internal bool VentureOut => Available && VentureId != 0;
}

/// <summary>The retainer roster in sorted order, and the one the game calls active (stale off the bell; null when none).</summary>
internal sealed record RetainerState(IReadOnlyList<RetainerEntry> Roster, RetainerEntry? Active);

/// <summary>One row of the desynthesis list: the slot it points at, and what that slot holds (null when the game would not hand the slot over).</summary>
internal readonly record struct SalvageRow(uint Container, int Slot, BagSlot? Item);

/// <summary>The desynthesis agent: the filter category on show and its list, in the agent's order.</summary>
internal sealed record SalvageState(int Category, IReadOnlyList<SalvageRow> Rows);

/// <summary>One row of the board's search proxy.</summary>
internal readonly record struct BoardRow(
  uint ItemId, ulong ListingId, long UnitPrice, ulong RetainerId, bool IsHq, string Seller, int Quantity);

/// <summary>
/// The market board's search proxy: the item it last searched, the listing count it
/// claims, and the rows it holds (the first <see cref="ListingCount"/>, as far as its array goes).
/// </summary>
internal sealed record BoardListState(uint SearchItemId, int ListingCount, IReadOnlyList<BoardRow> Listings);

/// <summary>The loaded player: home world (World row) and position.</summary>
internal readonly record struct PlayerFacts(uint HomeWorld, Vector3 Position);

/// <summary>
/// The player state: the Grand Company (0 = none) and the eight desynthesis skills,
/// CRP (class job 8) through CUL (15), raw - hundredths included.
/// </summary>
internal sealed record CharacterState(byte GrandCompany, IReadOnlyList<float> DesynthLevels)
{
  /// <summary>The first desynthesis class job, CRP; <see cref="DesynthLevels"/> holds CRP first - the one definition of the range.</summary>
  internal const byte FirstDesynthJob = 8;

  /// <summary>How many desynthesis class jobs there are, CRP (8) through CUL (15).</summary>
  internal const int DesynthJobCount = 8;

  /// <summary>Where a class job's skill sits in <see cref="DesynthLevels"/>, or -1 for a job that cannot desynthesize.</summary>
  internal static int DesynthIndexOf(byte classJobId)
    => classJobId >= FirstDesynthJob && classJobId - FirstDesynthJob < DesynthJobCount ? classJobId - FirstDesynthJob : -1;
}

/// <summary>A valid, targetable event object in the world: its address (for the Actor), whether it is a housing object, its name and position.</summary>
internal readonly record struct WorldObject(nint Address, bool IsHousing, string Name, Vector3 Position);

/// <summary>Every condition flag the game holds, by its ordinal (the ConditionFlag value). A flag past the end reads unset, as the game's own indexer does.</summary>
internal sealed class ConditionState
{
  private readonly bool[] _set;

  /// <summary>A copy of <paramref name="set"/>, indexed by flag ordinal.</summary>
  internal ConditionState(IReadOnlyList<bool> set)
  {
    _set = new bool[set.Count];
    for (var i = 0; i < _set.Length; i++) _set[i] = set[i];
  }

  /// <summary>No flag set, and none held.</summary>
  internal static ConditionState None { get; } = new([]);

  /// <summary>How many flags the game holds.</summary>
  internal int Count => _set.Length;

  /// <summary>Whether the flag with this ordinal is set; false past the end.</summary>
  internal bool this[int flag] => flag >= 0 && flag < _set.Length && _set[flag];

  /// <summary>A state of <paramref name="count"/> flags with exactly <paramref name="set"/> raised - the tests' builder.</summary>
  internal static ConditionState With(int count, params int[] set)
  {
    var flags = new bool[count];
    foreach (var f in set) flags[f] = true;
    return new ConditionState(flags);
  }
}

/// <summary>
/// One game window as the Viewer saw it: <see cref="Open"/> when the game holds it at all
/// (loaded, shown or not), <see cref="Ready"/> when it is also visible and fully loaded -
/// the game's own two answers. A window not open is never ready.
/// </summary>
internal readonly record struct WindowFacts(bool Open, bool Ready)
{
  /// <summary>Open and ready - the tests' builder for a window on screen.</summary>
  internal static WindowFacts Shown { get; } = new(true, true);

  /// <summary>Open but still loading - the tests' builder for a window not ready yet.</summary>
  internal static WindowFacts Loading { get; } = new(true, false);
}

/// <summary>
/// The windows the Round's location questions name, each as <see cref="WindowFacts"/>; the
/// default is every window closed. The retainer bell session puts four on screen - the
/// roster, the sell view, the retainer menu and the sale history - the turn-in's place is
/// the fifth, and the desynthesis selector is the sixth.
/// </summary>
/// <param name="RetainerList">The bell's roster (<c>RetainerList</c>).</param>
/// <param name="RetainerSellList">A retainer's sell view (<c>RetainerSellList</c>).</param>
/// <param name="RetainerHistory">A retainer's sale history (<c>RetainerHistory</c>).</param>
/// <param name="SelectString">The retainer menu (<c>SelectString</c>, the game's generic choice window).</param>
/// <param name="GrandCompanySupplyList">The Grand Company supply window (<c>GrandCompanySupplyList</c>).</param>
/// <param name="SalvageItemSelector">The desynthesis item selector (<c>SalvageItemSelector</c>).</param>
internal readonly record struct WindowState(
  WindowFacts RetainerList,
  WindowFacts RetainerSellList,
  WindowFacts RetainerHistory,
  WindowFacts SelectString,
  WindowFacts GrandCompanySupplyList,
  WindowFacts SalvageItemSelector = default);

/// <summary>
/// A summoning bell the plugin can see, and how far away it measured: the object, the
/// raw centre-to-centre distance, and the reach the game honours there.
/// </summary>
internal readonly record struct BellSighting(WorldObject Object, float Yalms, float ValidRange)
{
  /// <summary>The distance said the way a receipt says it: one decimal, "3.2y".</summary>
  internal string Text => $"{(Yalms < 0f ? 0f : Yalms):0.0}y";

  /// <summary>Close enough that the game will accept the interact.</summary>
  internal bool InRange => Yalms < ValidRange;

  /// <summary>The reach this bell was measured against, for the decline log.</summary>
  internal string RangeText => $"{ValidRange:0.0}y";
}

/// <summary>
/// Lookups over <see cref="IGame"/> domain snapshots (parallel to <see cref="ClockReads"/>).
/// Each helper reads a single domain snapshot cleanly and preserves null/unavailable semantics.
/// </summary>
internal static class GameReads
{
  /// <summary>
  /// Player gil, or null when unreadable (inventory absent during zoning/startup, or the
  /// transient 0 reading emitted briefly on logout and zone transitions). Treating a
  /// transient zero as real would fabricate wallet-sized swings in the ledger, so 0 maps
  /// to null (the phantom rule).
  /// </summary>
  internal static long? PlayerGil(this IGame game) => game.Gil is long gil && gil != 0 ? gil : null;

  /// <summary>
  /// The seal wallet as the turn-in reads it: current, cap and company - or null when the
  /// wallet is unreadable or the player has no Grand Company.
  /// </summary>
  internal static (uint Current, uint Max, byte GcId)? CompanySeals(this IGame game)
    => game.Seals is { GcId: not 0 } s ? (s.Current, s.Max, s.GcId) : null;

  /// <summary>The active retainer's name, or null when none is active, its name is empty, or the manager is unreadable.</summary>
  internal static string? ActiveRetainerName(this IGame game)
    => game.Retainers?.Active is { Name: { Length: > 0 } name } ? name : null;

  /// <summary>
  /// Every available retainer's OUTSTANDING venture id, by name - the stamp bank's feed.
  /// Zero ids are skipped (no venture out, and a transitional zero must never overwrite a
  /// banked real id), and so is a retainer with no name. Empty when the manager is unreadable.
  /// </summary>
  internal static List<(string Name, uint VentureId)> RetainerVentures(this IGame game)
  {
    var list = new List<(string, uint)>();
    if (game.Retainers is not { } state) return list;
    var roster = state.Roster;
    for (var i = 0; i < roster.Count; i++)
    {
      var r = roster[i];
      if (!r.VentureOut) continue;
      if (r.Name.Length > 0) list.Add((r.Name, r.VentureId));
    }
    return list;
  }

  /// <summary>
  /// Seconds until the SOONEST venture completes across the player's available retainers,
  /// against <paramref name="now"/> (unix seconds) - the return clock the fit check races
  /// the pinch estimate against. Null when no venture clock is readable (manager
  /// unreadable, or no retainer has a venture out); 0 when one is already complete.
  /// </summary>
  internal static long? SoonestVentureReturnSeconds(this IGame game, long now)
  {
    if (game.Retainers is not { } state) return null;
    long? soonest = null;
    var roster = state.Roster;
    for (var i = 0; i < roster.Count; i++)
    {
      var r = roster[i];
      if (!r.VentureOut) continue;
      if (r.VentureComplete <= 0) continue;
      var remaining = r.VentureComplete - now;
      var secs = remaining > 0 ? remaining : 0;
      if (soonest is null || secs < soonest) soonest = secs;
    }
    return soonest;
  }

  /// <summary>Every named retainer's (name, gil), available or not; empty when the manager is unreadable.</summary>
  internal static List<(string Name, long Gil)> RetainerBalances(this IGame game)
  {
    var balances = new List<(string, long)>();
    if (game.Retainers is not { } state) return balances;
    var roster = state.Roster;
    for (var i = 0; i < roster.Count; i++)
      if (roster[i].Name.Length > 0) balances.Add((roster[i].Name, roster[i].Gil));
    return balances;
  }

  /// <summary>Whether a board listing's retainer is one of the player's own; false when the manager is unreadable.</summary>
  internal static bool IsOwnRetainer(this IGame game, ulong retainerId)
  {
    if (game.Retainers is not { } state) return false;
    var roster = state.Roster;
    for (var i = 0; i < roster.Count; i++)
      if (roster[i].RetainerId == retainerId) return true;
    return false;
  }

  /// <summary>
  /// The player's desynthesis skill for a class job, RAW (hundredths kept - the colour
  /// cascade compares the float). The eight DoH jobs are 8 (CRP) to 15 (CUL); any other
  /// id, or an unreadable player state, answers 0, which classifies Red and gates nothing.
  /// The 0 outside the range is the game's own: <c>PlayerState.GetDesynthesisLevel</c>
  /// answers 0 for a class job below 8 or above 15.
  /// </summary>
  internal static float DesynthLevel(this IGame game, byte classJobId)
  {
    var at = CharacterState.DesynthIndexOf(classJobId);
    return game.Character is { } c && at >= 0 && at < c.DesynthLevels.Count ? c.DesynthLevels[at] : 0f;
  }

  /// <summary>
  /// The nearest summoning bell to the player at ANY distance, or null when the player is
  /// not loaded or no bell is in the object table. A bell is an event object named
  /// <paramref name="bellName"/> or <paramref name="bellNameJp"/> (case-insensitive);
  /// distance is RAW centre-to-centre, and the range is <see cref="BellReach.ValidRangeFor"/>
  /// for its kind (the semantics are AutoRetainer's - see <c>GameSafe.NearestSummoningBell</c>).
  /// Unbounded on purpose: the range test belongs to the caller.
  /// </summary>
  internal static BellSighting? NearestBell(this IGame game, string bellName, string bellNameJp)
  {
    if (game.Player is not { } me) return null;
    BellSighting? best = null;
    var bestDistance = float.MaxValue;
    var objects = game.EventObjects;
    for (var i = 0; i < objects.Count; i++)
    {
      var obj = objects[i];
      if (!string.Equals(obj.Name, bellName, StringComparison.OrdinalIgnoreCase)
          && !string.Equals(obj.Name, bellNameJp, StringComparison.OrdinalIgnoreCase)) continue;
      var distance = Vector3.Distance(me.Position, obj.Position);
      if (distance >= bestDistance) continue;
      best = new BellSighting(obj, distance, BellReach.ValidRangeFor(obj.IsHousing));
      bestDistance = distance;
    }
    return best;
  }

  /// <summary>The desynthesis list's index of the row pointing at this slot, or -1 when the agent is unreadable or no row does.</summary>
  internal static int SalvageIndexOf(this IGame game, uint container, int slot)
  {
    if (game.Salvage is not { } salvage) return -1;
    var rows = salvage.Rows;
    for (var i = 0; i < rows.Count; i++)
      if (rows[i].Container == container && rows[i].Slot == slot) return i;
    return -1;
  }
}
