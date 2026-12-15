using System.Collections.Generic;
using Scrooge.Capture;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The chat-line claim's two orders, one mechanism: a line that lands before its wallet
/// change arms and claims the change when the door offers it; a line that lands after books
/// through the direct door and consumes the held change; an armed claim no change matches
/// within the leash expires and books nothing.
/// </summary>
public class ArmedClaimTests
{
  private const long T0 = 1_800_000_000;
  private const long Ms = T0 * 1000;

  internal sealed class LogRecorder : ICaptureLog
  {
    public List<string> Warnings { get; } = [];

    public List<string> Infos { get; } = [];

    public List<string> Debugs { get; } = [];

    public void Warning(string msg) => Warnings.Add(msg);

    public void Info(string msg) => Infos.Add(msg);

    public void Debug(string msg) => Debugs.Add(msg);
  }

  /// <summary>The thinnest adapter over an armed claim: what the three line adapters do, minus their booking values.</summary>
  private sealed class LineAdapter(ArmedClaim line) : IClaimAdapter
  {
    public string Source => line.Source;

    public Booking? Claim(WalletChange change) => line.Claim(change);

    public void Booked(Booking booking, long rowId, long nowMs) => line.Booked(rowId);
  }

  private static WalletChange Change(long id, long delta, string line = "[57] You sell a Futon for 1,200 gil.") =>
    new(id, T0, 100_000, 100_000 + delta, delta, 129, "NormalConditions", "", line);

  private static (Arbiter Door, ArmedClaim Line, ListSink Sink, LogRecorder Log) Seam()
  {
    var log = new LogRecorder();
    var registry = new AdapterRegistry(log);
    var sink = new ListSink();
    var door = new Arbiter(registry, sink, log);
    var line = new ArmedClaim(door, GilSources.VendorSale, log);
    registry.SignIn(new LineAdapter(line));
    return (door, line, sink, log);
  }

  private static Booking Sale(long amount) => Booking.Gil(T0, "earned", GilSources.VendorSale, amount);

  [Fact]
  public void A_line_that_lands_first_arms_and_claims_the_matching_wallet_change()
  {
    var (door, line, sink, log) = Seam();

    Assert.Null(line.Offer(Sale(1_200), Ms));
    Assert.Empty(sink.Rows);
    Assert.Equal(1, line.Armed);

    door.Witness(Change(1, 1_200), Ms + 50);

    Assert.Equal(GilSources.VendorSale, Assert.Single(sink.Rows).Source);
    Assert.Empty(door.Unclaimed);
    Assert.Equal(0, line.Armed);
    door.Tick(Ms + 60_000);
    Assert.Single(sink.Rows);
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_line_that_lands_after_its_wallet_change_books_through_the_door_and_consumes_the_held_change()
  {
    var (door, line, sink, log) = Seam();
    door.Witness(Change(1, 1_200), Ms);

    var id = line.Offer(Sale(1_200), Ms + 300);

    Assert.Equal(1, id);
    Assert.Equal(GilSources.VendorSale, Assert.Single(sink.Rows).Source);
    Assert.Empty(door.Unclaimed);
    Assert.Equal(0, line.Armed);
    door.Tick(Ms + 60_000);
    Assert.Single(sink.Rows);
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void An_armed_claim_no_change_matches_within_the_leash_expires_and_the_later_change_falls_to_the_catchall()
  {
    var (door, line, sink, log) = Seam();
    line.Offer(Sale(1_200), Ms);

    line.Expire(Ms + ArmedClaim.LineLeashMs);
    Assert.Equal(1, line.Armed);
    line.Expire(Ms + ArmedClaim.LineLeashMs + 1);
    Assert.Equal(0, line.Armed);
    Assert.Contains(log.Debugs, d => d.Contains("expired") && d.Contains("vendor_sale"));
    Assert.Empty(sink.Rows);

    door.Witness(Change(1, 1_200), Ms + 3_000);
    door.Tick(Ms + 4_000);
    Assert.Equal(GilSources.Catchall, Assert.Single(sink.Rows).Source);
  }

  [Fact]
  public void An_armed_claim_does_not_claim_a_change_of_another_amount_or_direction()
  {
    var (door, line, sink, _) = Seam();
    line.Offer(Sale(1_200), Ms);

    door.Witness(Change(1, 1_199), Ms + 10);
    door.Witness(Change(2, -1_200), Ms + 20);
    door.Tick(Ms + 1_020);

    Assert.Equal([GilSources.Catchall, GilSources.Catchall], sink.Rows.ConvertAll(r => r.Source));
    Assert.Equal(1, line.Armed);
  }

  [Fact]
  public void Two_lines_armed_before_their_changes_each_claim_their_own_oldest_first()
  {
    var (door, line, sink, _) = Seam();
    line.Offer(Sale(500) with { ItemName = "first" }, Ms);
    line.Offer(Sale(500) with { ItemName = "second" }, Ms + 10);

    door.Witness(Change(1, 500), Ms + 20);
    door.Witness(Change(2, 500), Ms + 30);

    Assert.Equal(["first", "second"], sink.Rows.ConvertAll(r => r.ItemName));
  }

  [Fact]
  public void The_booked_row_id_reaches_the_line_on_both_orders()
  {
    var (door, line, _, _) = Seam();
    var heard = new List<long>();
    line.OnBooked = heard.Add;

    line.Offer(Sale(1_200), Ms);
    door.Witness(Change(1, 1_200), Ms + 10);
    door.Witness(Change(2, 800), Ms + 20);
    line.Offer(Sale(800), Ms + 30);

    Assert.Equal([1L, 2L], heard);
  }
}
