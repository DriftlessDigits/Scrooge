using System;

namespace Scrooge;

/// <summary>
/// One captured pull: which box, what came out.
/// </summary>
internal readonly record struct CofferPull(uint Container, uint ItemId, int Quantity, bool IsHq);

/// <summary>
/// Pure matcher pairing the two edges of a Materiel Container pull - a bag-count drop
/// (<see cref="Arm"/>) and a "You obtain" chat line (<see cref="Obtain"/>) - regardless of
/// which event the game delivers first.
///
/// <para>Frame polling and chat events can arrive in either order within milliseconds, so
/// both edges are held for one time window and whichever arrives second closes the pair.
/// Unpaired obtain lines expire unbanked so unrelated loot never enters the table.</para>
/// </summary>
internal sealed class CofferPullMatch
{
  private readonly TimeSpan _window;

  private DateTime _armedUntil = DateTime.MinValue;
  private uint _armedContainer;

  private DateTime _obtainUntil = DateTime.MinValue;
  private (uint ItemId, int Quantity, bool IsHq) _obtain;

  internal CofferPullMatch(TimeSpan window) => _window = window;

  /// <summary>
  /// A watched container's count fell. Pairs with an obtain line still inside its
  /// window, or holds the arm for one window otherwise.
  /// </summary>
  internal CofferPull? Arm(uint container, DateTime now)
  {
    if (now <= _obtainUntil)
    {
      var pull = new CofferPull(container, _obtain.ItemId, _obtain.Quantity, _obtain.IsHq);
      Reset();
      return pull;
    }

    _armedContainer = container;
    _armedUntil = now + _window;
    return null;
  }

  /// <summary>
  /// A "You obtain" line with an item on it. Pairs with an arm still inside its
  /// window, or holds the line for one window otherwise.
  /// </summary>
  internal CofferPull? Obtain(uint itemId, int quantity, bool isHq, DateTime now)
  {
    if (now <= _armedUntil)
    {
      var pull = new CofferPull(_armedContainer, itemId, quantity, isHq);
      Reset();
      return pull;
    }

    _obtain = (itemId, quantity, isHq);
    _obtainUntil = now + _window;
    return null;
  }

  private void Reset()
  {
    _armedUntil = DateTime.MinValue;
    _armedContainer = 0;
    _obtainUntil = DateTime.MinValue;
  }
}
