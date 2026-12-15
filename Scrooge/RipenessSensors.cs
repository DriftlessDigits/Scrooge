using System;

namespace Scrooge;

/// <summary>
/// Pure core for the Ledger's ripeness line. Reports how old the last full pinch board
/// scan and recon's last banked decision are so the player can tell whether prices reflect
/// a fresh board or an older pass. Deliberately exposes no thresholds or color gates.
/// </summary>
internal static class RipenessSensors
{
  /// <summary>
  /// Human-honest age text - see <see cref="Durations.Elapsed"/>, which owns the
  /// grammar. Kept under this name because the ripeness vocabulary is what the
  /// header, the bell's plan and the standing book all ask for.
  /// </summary>
  internal static string AgeText(long seconds) => Durations.Elapsed(seconds);
  /// <summary>
  /// Formats the header's two age clocks: the last full pinch board scan and recon's
  /// last banked decision.
  ///
  /// <para>Prints "no board scan yet" / "no bag scan yet" instead of an epoch age
  /// when unrecorded, and collapses both clocks into one clause when their rendered
  /// age strings match so the header does not repeat the same age twice.</para>
  /// </summary>
  /// <param name="lastScanAt">Unix seconds of the last full board read, 0 for never.</param>
  /// <param name="now">Unix seconds, now.</param>
  /// <param name="reconBankedAt">Unix seconds of recon's last banked decision, 0 for never.</param>
  /// <param name="reconItems">How many variants recon holds a banked decision for.</param>
  internal static string HeaderClocks(long lastScanAt, long now, long reconBankedAt, int reconItems)
  {
    var boardAge = lastScanAt > 0 ? AgeText(now - lastScanAt) : null;
    var reconAge = reconBankedAt > 0 && reconItems > 0 ? AgeText(now - reconBankedAt) : null;
    var items = $"{reconItems:N0} item{(reconItems == 1 ? "" : "s")}";

    if (boardAge is not null && reconAge is not null
        && string.Equals(boardAge, reconAge, StringComparison.Ordinal))
      return $"board and bag scan both read {boardAge} old, {items}";

    var board = boardAge is not null ? $"board read {boardAge} old" : "no board scan yet";
    var recon = reconAge is not null ? $"bag scan {reconAge} old on {items}" : "no bag scan yet";
    return $"{board}; {recon}";
  }
}
