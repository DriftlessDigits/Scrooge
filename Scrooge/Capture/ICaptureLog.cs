namespace Scrooge.Capture;

/// <summary>
/// The capture door's logging interface, injected rather than using static Dalamud loggers so
/// the capture seam stays pure C# and links into unit tests. Warning logs loud contract events
/// (refused sign-ins, phantom refusals, contested claims); Info logs notable declines; Debug
/// traces accepted sign-ins and booked rows.
/// </summary>
internal interface ICaptureLog
{
  /// <summary>
  /// Logs a refused sign-in, refused phantom booking, or claim contest; always surfaced as a
  /// warning and never swallowed.
  /// </summary>
  void Warning(string msg);

  /// <summary>
  /// The visible line that is no fault: something an adapter declined that is worth
  /// learning from (a fare-sized drop with no travel behind it), seen at the default level.
  /// </summary>
  void Info(string msg);

  /// <summary>The quiet trail: every accepted sign-in and every row booked.</summary>
  void Debug(string msg);
}
