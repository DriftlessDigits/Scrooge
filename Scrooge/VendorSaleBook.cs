using ECommons.DalamudServices;
using Scrooge.Windows;

namespace Scrooge;

/// <summary>
/// Centralized NPC vendor sale booking across Hawk fallback, standing triage, and the
/// pinch vendor rider. Looks up the vendor price, floors quantity at 1 (an unread stack
/// size of 0 means unknown stack count rather than zero units), computes total gil,
/// accumulates the run's vendor total, emits the Run Log line, prints chat feedback, and
/// stamps the routing receipt. Gil transactions are booked separately by
/// <see cref="VendorSaleLine"/>.
///
/// <para>Each caller retains only its own surrounding updates (Hawk lifecycle progress,
/// triage tallies and book removal, rider never-cleared close and ledger retirement).</para>
/// </summary>
internal static class VendorSaleBook
{
  /// <summary>
  /// Books one vendor sale and returns the total gil it earned.
  ///
  /// <para><paramref name="quantity"/> is floored at 1 because callers reach here after
  /// selling a real item; 0 means unread stack size rather than zero quantity.</para>
  ///
  /// <para><paramref name="reason"/> is the Run Log explanation provided by the caller.</para>
  /// </summary>
  internal static int Record(uint itemId, string itemName, bool isHq, int quantity, string reason)
  {
    var qty = quantity > 0 ? quantity : 1;

    var basePriceLow = ItemCatalog.VendorPrice(itemId);

    if (!VendorSalePricing.TryComputeSale(basePriceLow, isHq, qty, out var vendorPrice, out var totalGil))
    {
      Svc.Log.Warning(
        $"[VendorSaleBook] Refused zero-price vendor sale for {RunLogVoice.Name(itemName, isHq)} (id {itemId}, qty {qty})");
      return 0;
    }

    Plugin.RunLog.AddVendorSale(totalGil);
    Plugin.RunLog.AddEntry(ItemOutcome.VendorSold, RunLogVoice.Name(itemName, isHq),
      RunLogVoice.Vendor(qty, totalGil, reason));

    Communicator.PrintVendorSold(itemName, vendorPrice, qty);

    // Gil transactions are booked solely by the game chat-line witness (VendorSaleLine);
    // this class owns only run-side logging and receipt stamping.

    // Stamp the executed Vendor exit so assent-clears-dissent recognizes completion.
    RoutingReceiptStamp.Executed(itemId, isHq, "Vendored");

    return totalGil;
  }
}
