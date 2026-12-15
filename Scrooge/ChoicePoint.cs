using System;

namespace Scrooge;

/// <summary>
/// Central dispatch point for player choices during a Round. Every UI choice becomes a
/// <see cref="PlayerChoice"/> and passes through here so listeners are notified before
/// the applier executes the choice.
///
/// <para><see cref="Made"/> is the recording seam (<c>Recording.ChoiceRecorder</c>): it hears
/// every choice before its effects run so recordings capture the choice even if applying
/// throws. Listener exceptions are logged and ignored so recording never blocks a player
/// action; applier exceptions propagate normally. Enforced by <c>OrderRuleTests.ChoiceRule</c>.</para>
/// </summary>
internal sealed class ChoicePoint
{
  private readonly Action<PlayerChoice> _apply;
  private readonly Action<Exception, string> _logError;

  /// <summary>A point whose choices are applied by <paramref name="apply"/>.</summary>
  /// <param name="apply">Runs one choice's effect - the code its press ran.</param>
  /// <param name="logError">Where a listener that threw is said, at Error (live, the plugin log).</param>
  /// <exception cref="ArgumentNullException">
  /// No applier (a point that cannot apply would swallow every press), or no log (a listener's
  /// fault would be swallowed in silence).
  /// </exception>
  internal ChoicePoint(Action<PlayerChoice> apply, Action<Exception, string> logError)
  {
    _apply = apply ?? throw new ArgumentNullException(nameof(apply),
      "A choice point needs an applier - without one every press would be heard and then dropped.");
    _logError = logError ?? throw new ArgumentNullException(nameof(logError),
      "A choice point needs a log - a listener that throws is caught there, and without one its fault would go unsaid.");
  }

  /// <summary>Raised for every choice, before it is applied. The recorder's seam; live, the recorder listens.</summary>
  internal event Action<PlayerChoice>? Made;

  /// <summary>
  /// Makes one choice: tells each listener, then applies it. A listener that throws is
  /// logged at Error and skipped - the choice is applied anyway, and the listeners after
  /// it still hear it. An exception from the apply propagates to the press.
  /// </summary>
  /// <param name="choice">The player's choice.</param>
  /// <exception cref="ArgumentNullException">No choice: a press that made nothing is a bug at the press.</exception>
  internal void Make(PlayerChoice choice)
  {
    ArgumentNullException.ThrowIfNull(choice);
    foreach (var listener in Made?.GetInvocationList() ?? [])
    {
      try
      {
        ((Action<PlayerChoice>)listener)(choice);
      }
      catch (Exception ex)
      {
        _logError(ex, $"[Choice] A choice listener threw on {choice.GetType().Name} - the choice is applied anyway: {ex.Message}");
      }
    }
    _apply(choice);
  }
}
