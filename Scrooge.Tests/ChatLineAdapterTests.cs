using System.Collections.Generic;
using Scrooge.Capture;
using Scrooge.Capture.Adapters;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// What each chat-line adapter books, pinned against a literal row: the values are the ones
/// the listener and the fare tracker wrote before the seam, so the move behind one door
/// changed who writes and never what is written.
/// </summary>
public class ChatLineAdapterTests
{
  private const long T0 = 1_800_000_000;
  private const long Ms = T0 * 1000;

  internal sealed class Seam
  {
    internal readonly ArmedClaimTests.LogRecorder Log = new();
    internal readonly ListSink Sink = new();
    internal readonly Arbiter Door;
    internal readonly VendorSaleAdapter Vendor;
    internal readonly TeleportAdapter Teleport;
    internal readonly NpcPurchaseAdapter Npc;
    internal readonly FareAdapter Fare;
    internal readonly RetainerSaleAdapter RetainerSale;

    internal Seam()
    {
      var registry = new AdapterRegistry(Log);
      Door = new Arbiter(registry, Sink, Log);
      Vendor = new VendorSaleAdapter(Door, Log);
      Teleport = new TeleportAdapter(Door, Log);
      Npc = new NpcPurchaseAdapter(Door, Log);
      Fare = new FareAdapter(Log);
      RetainerSale = new RetainerSaleAdapter(Door);
      foreach (var a in new IClaimAdapter[] { Vendor, Teleport, Npc, Fare, RetainerSale })
        Assert.True(registry.SignIn(a));
    }
  }

  private static WalletChange Change(long delta, string flags = "NormalConditions") =>
    new(1, T0, 100_000, 100_000 + delta, delta, 129, flags, "", "");

  [Fact]
  public void A_vendor_sale_books_the_row_the_you_sell_line_always_wrote()
  {
    var seam = new Seam();
    seam.Vendor.Offer(new VendorSaleLine(20_000, 4), 5_000, "Clear Demimateria III", "Materia", false, T0, Ms);
    seam.Door.Witness(Change(20_000), Ms + 10);

    var expected = new Booking(
      Timestamp: T0, Direction: "earned", Source: "vendor_sale", Amount: 20_000,
      ItemId: 5_000, ItemName: "Clear Demimateria III", Category: "Materia", Quantity: 4, UnitPrice: 5_000, IsHq: false,
      RetainerName: "", Counterparty: "NPC Vendor", IsPending: false, MarketCity: "", Context: "", WalletBacked: true);
    Assert.Equal(expected, Assert.Single(seam.Sink.Rows));
  }

  [Fact]
  public void A_teleport_books_plain_gil_and_hands_its_row_id_to_the_destination_handshake()
  {
    var seam = new Seam();
    long? heard = null;
    seam.Teleport.OnBooked = id => heard = id;

    seam.Teleport.Offer(1_016, T0, Ms);
    seam.Door.Witness(Change(-1_016), Ms + 10);

    var expected = new Booking(
      Timestamp: T0, Direction: "spent", Source: "teleport", Amount: 1_016,
      ItemId: 0, ItemName: "", Category: "", Quantity: 1, UnitPrice: 1_016, IsHq: false,
      RetainerName: "", Counterparty: "", IsPending: false, MarketCity: "", Context: "", WalletBacked: true);
    Assert.Equal(expected, Assert.Single(seam.Sink.Rows));
    Assert.Equal(1, heard);
  }

  [Fact]
  public void An_npc_purchase_books_the_row_the_priced_purchase_line_always_wrote()
  {
    var seam = new Seam();
    seam.Door.Witness(Change(-1_500), Ms);

    var id = seam.Npc.Offer(1_500, 4_567, "Mythril Ink", "Miscellany", 3, true, T0, Ms + 10);

    var expected = new Booking(
      Timestamp: T0, Direction: "spent", Source: "npc_purchase", Amount: 1_500,
      ItemId: 4_567, ItemName: "Mythril Ink", Category: "Miscellany", Quantity: 3, UnitPrice: 500, IsHq: true,
      RetainerName: "", Counterparty: "NPC", IsPending: false, MarketCity: "", Context: "", WalletBacked: true);
    Assert.Equal(1, id);
    Assert.Equal(expected, Assert.Single(seam.Sink.Rows));
    Assert.Empty(seam.Log.Warnings);
  }

  [Fact]
  public void A_fare_claims_the_drop_made_in_transit_and_books_the_prompt_as_its_witness()
  {
    var seam = new Seam();
    long? heard = null;
    seam.Fare.OnBooked = id => heard = id;

    seam.Fare.Arm(614, "Travel to Vylbrand for 614 gil?", 129, Ms);
    seam.Door.Witness(Change(-614, "NormalConditions|BetweenAreas|BetweenAreas51"), Ms + 4_000);

    var expected = new Booking(
      Timestamp: T0, Direction: "spent", Source: "fare", Amount: 614,
      ItemId: 0, ItemName: "", Category: "", Quantity: 1, UnitPrice: 614, IsHq: false,
      RetainerName: "", Counterparty: "", IsPending: false, MarketCity: "",
      Context: "prompt \"Travel to Vylbrand for 614 gil?\"; from territory 129; flags NormalConditions|BetweenAreas|BetweenAreas51",
      WalletBacked: true);
    Assert.Equal(expected, Assert.Single(seam.Sink.Rows));
    Assert.Equal(1, heard);
    Assert.False(seam.Fare.IsArmed);
  }

  [Fact]
  public void A_fare_sized_drop_with_no_travel_behind_it_is_not_a_fare_and_disarms()
  {
    var seam = new Seam();
    seam.Fare.Arm(614, "Travel to Vylbrand for 614 gil?", 129, Ms);

    seam.Door.Witness(Change(-614), Ms + 1_000);
    seam.Door.Tick(Ms + 2_000);

    Assert.Equal(GilSources.Catchall, Assert.Single(seam.Sink.Rows).Source);
    Assert.False(seam.Fare.IsArmed);
    Assert.Contains(seam.Log.Infos, d => d.Contains("not a fare"));
  }

  [Fact]
  public void A_fare_waits_through_other_wallet_moves_and_expires_unpaid_after_thirty_seconds()
  {
    var seam = new Seam();
    seam.Fare.Arm(614, "Travel to Vylbrand for 614 gil?", 129, Ms);

    seam.Door.Witness(Change(-99, "NormalConditions|BetweenAreas"), Ms + 1_000);
    Assert.True(seam.Fare.IsArmed);
    seam.Fare.Expire(Ms + FareAdapter.LeashMs);
    Assert.True(seam.Fare.IsArmed);
    seam.Fare.Expire(Ms + FareAdapter.LeashMs + 1);
    Assert.False(seam.Fare.IsArmed);
    Assert.Contains(seam.Log.Debugs, d => d.Contains("expired unpaid"));
  }

  [Fact]
  public void A_retainer_sale_line_books_a_pending_row_the_wallet_never_backs()
  {
    var seam = new Seam();

    var id = seam.RetainerSale.BookPending(new RetainerSaleLine(12_375, 99, "Gridania"),
      5_595, "Dark Matter Cluster", "Crystal", false, T0);

    var expected = new Booking(
      Timestamp: T0, Direction: "earned", Source: "retainer_sale", Amount: 12_375,
      ItemId: 5_595, ItemName: "Dark Matter Cluster", Category: "Crystal", Quantity: 99, UnitPrice: 125, IsHq: false,
      RetainerName: "", Counterparty: "", IsPending: true, MarketCity: "Gridania", Context: "", WalletBacked: false);
    Assert.Equal(1, id);
    Assert.Equal(expected, Assert.Single(seam.Sink.Rows));
    Assert.Empty(seam.Log.Warnings);
  }

  [Fact]
  public void A_retainer_sale_off_the_history_books_the_sale_named_for_retainer_and_buyer()
  {
    var seam = new Seam();

    var id = seam.RetainerSale.BookFromHistory(5_057, "Futon", "Furnishing", 1, 9_500, 9_500, false,
      "A Buyer", "RetainerA", T0);

    var expected = new Booking(
      Timestamp: T0, Direction: "earned", Source: "retainer_sale", Amount: 9_500,
      ItemId: 5_057, ItemName: "Futon", Category: "Furnishing", Quantity: 1, UnitPrice: 9_500, IsHq: false,
      RetainerName: "RetainerA", Counterparty: "A Buyer", IsPending: false, MarketCity: "", Context: "", WalletBacked: false);
    Assert.Equal(1, id);
    Assert.Equal(expected, Assert.Single(seam.Sink.Rows));
  }

  [Fact]
  public void The_retainer_sale_adapter_never_claims_a_wallet_change()
  {
    var seam = new Seam();

    Assert.Null(seam.RetainerSale.Claim(Change(9_500)));
  }
}
