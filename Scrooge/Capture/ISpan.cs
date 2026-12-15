namespace Scrooge.Capture;

/// <summary>
/// A span as the hook that drives it sees one: open it under a name, close it, ask whether it
/// is open. The window trackers hold their spans through this, so a span that does more than
/// claim every change inside it (the repair span, which also carries the count lines) answers
/// the same hooks as a plain <see cref="SpanAdapter"/>.
/// </summary>
internal interface ISpan
{
  /// <summary>The <c>transactions.source</c> the span books under.</summary>
  string Source { get; }

  /// <summary>True between <see cref="Open"/> and <see cref="Close"/>.</summary>
  bool IsOpen { get; }

  /// <summary>Starts the span: every change offered from here books under this name and counterparty.</summary>
  void Open(string name = "", string counterparty = "");

  /// <summary>Ends the span: later changes pass to the next adapter, or to the catchall.</summary>
  void Close();
}
