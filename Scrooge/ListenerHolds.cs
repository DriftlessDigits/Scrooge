using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Reference-counted window listener registry: maintains one shared subscription per
/// listener across named holders (task queue or tag), switching the listener on with the
/// first hold and off with the last release. Holds may supply an <c>isStillWorking</c>
/// probe so <see cref="ReleaseIdle"/> drops stale holds from stopped queues.
///
/// <para>Pure and test-linked; <c>LiveActor</c> wires callbacks on the framework thread.</para>
/// </summary>
internal sealed class ListenerHolds
{
  private readonly Dictionary<string, Func<bool>?> _holders = [];

  /// <summary>Whether anyone holds it - the listener is on.</summary>
  internal bool IsHeld => _holders.Count > 0;

  /// <summary>The holders' names in hold order, for a log line.</summary>
  internal string Names => string.Join("/", _holders.Keys);

  /// <summary>
  /// Adds <paramref name="holder"/>'s hold, or refreshes its probe. True when this hold
  /// switched the listener on (it was the first), so the caller registers it.
  /// </summary>
  internal bool Hold(string holder, Func<bool>? stillWorking)
  {
    var wasHeld = IsHeld;
    _holders[holder] = stillWorking;
    return !wasHeld;
  }

  /// <summary>
  /// Drops <paramref name="holder"/>'s hold. True when this release switched the listener
  /// off (it was the last), so the caller unregisters it. Releasing a name that holds
  /// nothing changes nothing and answers false.
  /// </summary>
  internal bool Release(string holder) => _holders.Remove(holder) && !IsHeld;

  /// <summary>
  /// Drops every hold whose probe answers that its work has stopped (a hold without a
  /// probe never lapses). True when that switched the listener off.
  /// </summary>
  internal bool ReleaseIdle()
  {
    var wasHeld = IsHeld;
    foreach (var (holder, stillWorking) in _holders.ToList())
      if (stillWorking is { } probe && !probe()) _holders.Remove(holder);
    return wasHeld && !IsHeld;
  }
}
