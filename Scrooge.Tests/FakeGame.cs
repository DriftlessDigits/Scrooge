namespace Scrooge.Tests;

/// <summary>
/// A game the tests hold in their hands: every domain of <see cref="IGame"/> is a plain
/// settable answer, and the two session events are raised on demand. One per test - xUnit
/// runs test classes in parallel, so nothing here is static. Every answer starts at its
/// unreadable value (null, nothing set, nobody loaded), the state the game is in before a
/// character loads.
///
/// <para>The tests' own, beside <see cref="FakeClock"/>: nothing in the plugin builds one.
/// The replay door (a later slice) is a fake game rebuilt from a capsule's recorded state;
/// this is the hand-built one.</para>
/// </summary>
internal sealed class FakeGame : IGame
{
  /// <inheritdoc/>
  public long? Gil { get; set; }

  /// <inheritdoc/>
  public int? VentureTokens { get; set; }

  /// <inheritdoc/>
  public SealWallet? Seals { get; set; }

  /// <inheritdoc/>
  public BagState? Bag { get; set; }

  /// <inheritdoc/>
  public IReadOnlySet<uint>? GearsetItemIds { get; set; }

  /// <inheritdoc/>
  public RetainerState? Retainers { get; set; }

  /// <inheritdoc/>
  public SalvageState? Salvage { get; set; }

  /// <inheritdoc/>
  public BoardListState? BoardList
  {
    get => BoardListFault is { } fault ? throw fault : _boardList;
    set => _boardList = value;
  }
  private BoardListState? _boardList;

  /// <summary>When set, reading <see cref="BoardList"/> throws it - a proxy read that fails.</summary>
  internal Exception? BoardListFault { get; set; }

  /// <inheritdoc/>
  public int? GcSupplyTab { get; set; }

  /// <inheritdoc/>
  public uint Territory { get; set; }

  /// <inheritdoc/>
  public ConditionState Conditions { get; set; } = ConditionState.None;

  /// <inheritdoc/>
  public WindowState Windows { get; set; }

  /// <inheritdoc/>
  public uint? TeleportStatus { get; set; }

  /// <inheritdoc/>
  public IReadOnlyList<uint>? TeleportList { get; set; }

  /// <inheritdoc/>
  public IReadOnlyList<WorldObject> EventObjects { get; set; } = [];

  /// <inheritdoc/>
  public bool PlayerAvailable { get; set; }

  /// <inheritdoc/>
  public PlayerFacts? Player { get; set; }

  /// <inheritdoc/>
  public CharacterState? Character { get; set; }

  /// <inheritdoc/>
  public event Action<int, int>? Logout;

  /// <inheritdoc/>
  public event Action<uint>? TerritoryChanged;

  /// <summary>Ends the session: every logout subscriber hears it, in the order they subscribed.</summary>
  internal void RaiseLogout(int type = 0, int code = 0) => Logout?.Invoke(type, code);

  /// <summary>Announces a territory arrival. <see cref="Territory"/> is the caller's to set; the event only speaks.</summary>
  internal void RaiseTerritoryChanged(uint territoryId) => TerritoryChanged?.Invoke(territoryId);

  /// <summary>A bag of the four main pages, every page read, holding exactly <paramref name="slots"/> - the tests' builder.</summary>
  internal static BagState BagOf(params BagSlot[] slots) => new(0b1111u, slots);
}
