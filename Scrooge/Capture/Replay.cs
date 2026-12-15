using System.Collections.Generic;

namespace Scrooge.Capture;

/// <summary>
/// Runs recorded <c>gil_witness</c> rows through a fresh <see cref="Arbiter"/> and
/// <see cref="ListSink"/> and returns the bookings in row order. Each row is witnessed at its
/// own second and the clock advances past the catchall wait before the next row so unclaimed
/// rows book in order.
/// </summary>
internal static class Replay
{
  /// <summary>
  /// Signs the adapters in, in the order given, witnesses every row, and returns the
  /// bookings in row order. Refusals and contests go to <paramref name="log"/> exactly as
  /// they would live.
  /// </summary>
  internal static IReadOnlyList<Booking> Run(IEnumerable<WalletChange> rows, IEnumerable<IClaimAdapter> adapters,
      ICaptureLog log, int waitMs = 1000)
  {
    var registry = new AdapterRegistry(log);
    foreach (var adapter in adapters) registry.SignIn(adapter);
    var sink = new ListSink();
    var door = new Arbiter(registry, sink, log, waitMs);
    foreach (var row in rows)
    {
      var nowMs = row.Ts * 1000;
      door.Witness(row, nowMs);
      door.Tick(nowMs + waitMs);
    }
    return sink.Rows;
  }
}
