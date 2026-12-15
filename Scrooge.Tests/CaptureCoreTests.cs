using System.Collections.Generic;
using System.Linq;
using Scrooge.Capture;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The gil book's one front door (gil capture seam, ratified 2026-10-15): one writer per
/// capture class, first claim books and a second is loud, a change nobody claims within a
/// second falls to the catchall (or a retainer transfer at the bell), and a wallet-backed
/// booking no witnessed change backs is refused.
/// </summary>
public class CaptureCoreTests
{
  private const long T0 = 1_800_000_000;

  private sealed class LogRecorder : ICaptureLog
  {
    public List<string> Warnings { get; } = [];

    public List<string> Infos { get; } = [];

    public List<string> Debugs { get; } = [];

    public void Warning(string msg) => Warnings.Add(msg);

    public void Info(string msg) => Infos.Add(msg);

    public void Debug(string msg) => Debugs.Add(msg);
  }

  /// <summary>Claims every change it is shown, under its capture class.</summary>
  private sealed class Greedy(string source) : IClaimAdapter
  {
    public string Source { get; } = source;

    public Booking? Claim(WalletChange change) => Booking.For(change, Source);
  }

  /// <summary>Claims changes that match a predicate.</summary>
  private sealed class Picky(string source, System.Func<WalletChange, bool> mine) : IClaimAdapter
  {
    public string Source { get; } = source;

    public Booking? Claim(WalletChange change) => mine(change) ? Booking.For(change, Source) : null;
  }

  private static WalletChange Change(long id, long ts, long delta, string flags = "NormalConditions",
      string line = "[57] You sell a thing.", string retainer = "") =>
    new(id, ts, 100_000, 100_000 + delta, delta, 129, flags, "", line, retainer);

  private static (Arbiter Door, ListSink Sink, LogRecorder Log) Door(params IClaimAdapter[] adapters)
  {
    var log = new LogRecorder();
    var registry = new AdapterRegistry(log);
    foreach (var a in adapters) registry.SignIn(a);
    var sink = new ListSink();
    return (new Arbiter(registry, sink, log), sink, log);
  }

  [Fact]
  public void A_second_adapter_for_a_claimed_source_is_refused()
  {
    var log = new LogRecorder();
    var registry = new AdapterRegistry(log);
    var first = new Greedy("vendor_sale");
    var second = new Greedy("vendor_sale");

    Assert.True(registry.SignIn(first));
    Assert.False(registry.SignIn(second));

    Assert.Same(first, Assert.Single(registry.Adapters));
    var warning = Assert.Single(log.Warnings);
    Assert.Contains("vendor_sale", warning);
    Assert.Contains("refused", warning);
  }

  [Fact]
  public void The_first_claim_books_and_a_second_claimant_is_logged_as_a_contest()
  {
    var (door, sink, log) = Door(new Greedy("vendor_sale"), new Greedy("npc_purchase"));

    door.Witness(Change(1, T0, 1_234), T0 * 1000);

    var row = Assert.Single(sink.Rows);
    Assert.Equal("vendor_sale", row.Source);
    Assert.Equal("earned", row.Direction);
    Assert.Equal(1_234, row.Amount);
    var contest = Assert.Single(log.Warnings);
    Assert.Contains("vendor_sale", contest);
    Assert.Contains("npc_purchase", contest);
    Assert.Contains("witness #1", contest);
    Assert.Contains("1234", contest.Replace(",", ""));
    Assert.Contains("territory 129", contest);
    Assert.Empty(door.Unclaimed);
  }

  [Fact]
  public void An_unclaimed_change_books_as_catchall_only_once_a_second_has_passed_then_is_forgotten()
  {
    var (door, sink, _) = Door();
    var change = Change(1, T0, -399, line: "[57] Something cost gil.");
    var arrived = T0 * 1000;

    door.Witness(change, arrived);
    door.Tick(arrived + 999);
    Assert.Empty(sink.Rows);
    Assert.Single(door.Unclaimed);

    door.Tick(arrived + 1000);
    var row = Assert.Single(sink.Rows);
    Assert.Equal(GilSources.Catchall, row.Source);
    Assert.Equal("spent", row.Direction);
    Assert.Equal(399, row.Amount);
    Assert.Equal(T0, row.Timestamp);
    Assert.Equal("chat [57] Something cost gil.; territory 129; flags NormalConditions", row.Context);
    Assert.True(row.WalletBacked);
    Assert.Empty(door.Unclaimed);

    door.Tick(arrived + 60_000);
    Assert.Single(sink.Rows);
  }

  [Fact]
  public void An_unclaimed_change_at_the_bell_books_as_a_retainer_transfer_named_for_the_retainer()
  {
    var (door, sink, _) = Door();
    var change = Change(1, T0, -50_000, flags: "NormalConditions|OccupiedSummoningBell",
      line: "", retainer: "RetainerA");

    door.Witness(change, T0 * 1000);
    door.Tick(T0 * 1000 + 1000);

    var row = Assert.Single(sink.Rows);
    Assert.Equal(GilSources.RetainerTransfer, row.Source);
    Assert.Equal("spent", row.Direction);
    Assert.Equal(50_000, row.Amount);
    Assert.Equal("RetainerA", row.RetainerName);
    Assert.Equal("RetainerA", row.Counterparty);
    Assert.Equal("chat ; territory 129; flags NormalConditions|OccupiedSummoningBell; retainer RetainerA", row.Context);
  }

  [Fact]
  public void A_named_adapter_outranks_the_catchall_however_long_the_wait()
  {
    var (door, sink, _) = Door(new Greedy("repair"));

    door.Witness(Change(1, T0, -399), T0 * 1000);
    door.Tick(T0 * 1000 + 3_600_000);

    Assert.Equal("repair", Assert.Single(sink.Rows).Source);
  }

  [Fact]
  public void A_zero_delta_change_is_ignored()
  {
    var (door, sink, log) = Door(new Greedy("repair"));

    door.Witness(Change(1, T0, 0), T0 * 1000);
    door.Tick(T0 * 1000 + 60_000);

    Assert.Empty(sink.Rows);
    Assert.Empty(door.Unclaimed);
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_wallet_backed_booking_with_no_witnessed_change_is_refused()
  {
    var (door, sink, log) = Door();

    var id = door.Book(Booking.Gil(T0, "spent", "teleport", 376));

    Assert.Null(id);
    Assert.Empty(sink.Rows);
    Assert.Contains("refused: no witnessed wallet change backs teleport spent 376", Assert.Single(log.Warnings));
  }

  [Fact]
  public void A_wallet_backed_booking_that_matches_a_held_change_books_and_consumes_it()
  {
    var (door, sink, log) = Door();
    door.Witness(Change(1, T0, -376), T0 * 1000);

    var id = door.Book(Booking.Gil(T0, "spent", "teleport", 376));

    Assert.NotNull(id);
    Assert.Equal("teleport", Assert.Single(sink.Rows).Source);
    Assert.Empty(door.Unclaimed);
    door.Tick(T0 * 1000 + 60_000);
    Assert.Single(sink.Rows);
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_retainer_sale_books_straight_through_with_no_wallet_change_behind_it()
  {
    var (door, sink, log) = Door();
    var sale = new Booking(
      Timestamp: T0, Direction: "earned", Source: "retainer_sale", Amount: 9_500,
      ItemId: 5_057, ItemName: "Futon", Category: "Furnishing", Quantity: 1, UnitPrice: 9_500, IsHq: false,
      RetainerName: "RetainerA", Counterparty: "A Buyer", IsPending: false, MarketCity: "Limsa Lominsa",
      Context: "", WalletBacked: false);

    var id = door.Book(sale);

    Assert.NotNull(id);
    Assert.Same(sale, Assert.Single(sink.Rows));
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_span_adapter_claims_every_change_while_open_and_none_after_close()
  {
    var duty = new SpanAdapter("duty_reward");
    var (door, sink, _) = Door(duty);
    var ms = T0 * 1000;

    duty.Open();
    door.Witness(Change(1, T0, 1_000), ms);
    door.Witness(Change(2, T0 + 1, 2_500), ms + 1_000);
    door.Witness(Change(3, T0 + 2, 400), ms + 2_000);
    duty.Close();
    door.Witness(Change(4, T0 + 3, 77), ms + 3_000);

    Assert.Equal(3, sink.Rows.Count);
    Assert.All(sink.Rows, r => Assert.Equal("duty_reward", r.Source));
    Assert.Equal(3_900, sink.Rows.Sum(r => r.Amount));

    door.Tick(ms + 4_000);
    Assert.Equal(GilSources.Catchall, sink.Rows[^1].Source);
    Assert.Equal(77, sink.Rows[^1].Amount);
  }

  [Fact]
  public void Replay_books_exactly_one_row_per_witness_row_in_row_order()
  {
    var vendor = new Picky("vendor_sale", c => c.LastLine.Contains("You sell"));
    WalletChange[] rows =
    [
      Change(1, T0, 1_200, line: "[2105] You sell a Futon for 1,200 gil."),
      Change(2, T0 + 5, -399, line: "[57] 1 item repaired."),
      Change(3, T0 + 9, 25_000, flags: "NormalConditions|OccupiedSummoningBell", line: "", retainer: "RetainerA"),
    ];
    var log = new LogRecorder();

    var booked = Replay.Run(rows, [vendor], log);

    Assert.Equal(["vendor_sale", GilSources.Catchall, GilSources.RetainerTransfer], booked.Select(b => b.Source));
    Assert.Equal([T0, T0 + 5, T0 + 9], booked.Select(b => b.Timestamp));
    Assert.Equal([1_200L, 399, 25_000], booked.Select(b => b.Amount));
    Assert.Empty(log.Warnings);
  }
}
