using ECommons.DalamudServices;
using System;

namespace Scrooge;

/// <summary>
/// Centralized routing-receipt stamp helpers for executors with uniform
/// warn-and-continue failure handling so a failed stamp logs the item and
/// action without halting execution.
/// </summary>
internal static class RoutingReceiptStamp
{
  /// <summary>
  /// Stamps the newest unexecuted routing receipt with the act that fired
  /// (Listed / Vendored / Desynthed / TurnedIn). A failure logs a warning and
  /// lets the executor continue.
  /// </summary>
  internal static void Executed(uint itemId, bool isHq, string action)
  {
    if (itemId == 0) return;
    try { GilStorage.MarkRoutingReceiptExecuted(itemId, isHq, action); }
    catch (Exception ex) { Svc.Log.Warning($"[Receipt] {action} stamp failed for {itemId}: {ex.Message}"); }
  }

  /// <summary>
  /// Closes open decision receipts as never-cleared when a pull/vendor removes
  /// the listing without an MB sale. Confirmed MB sales close receipts via
  /// GilTracker instead and never reach a pull.
  /// </summary>
  internal static void NeverCleared(uint itemId, bool isHq)
  {
    if (itemId == 0) return;
    try { GilStorage.CloseReceiptsNeverCleared(itemId, isHq); }
    catch (Exception ex) { Svc.Log.Warning($"[Receipt] never-cleared close failed for {itemId}: {ex.Message}"); }
  }
}
