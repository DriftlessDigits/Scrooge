using System;
using System.Linq;
using Scrooge.Capture;
using Scrooge.Capture.Adapters;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// What each span adapter books: every witnessed wallet change inside its span is one row
/// under its capture class, named for the span, and nothing after the span closes (gil
/// capture seam ruling 9). The values are the ones the old window-diff writers put on their
/// one net row - the listener's <c>RecordGilTransaction</c>, <c>ExchangeTracker.RecordExchange</c>,
/// <c>SpecialExchangeTracker.Record</c>, the board's settle - so the move changed how many rows
/// a span books and never what a row says. Repair, FC chest, custom delivery and Wondrous Tails
/// have never moved the wallet since the witness existed, so their changes here are synthetic;
/// the FATE change is a real witness row.
/// </summary>
public class SpanAdapterTests
{
  private const long T0 = 1_800_000_000;
  private const long Ms = T0 * 1000;

  /// <summary>
  /// The live seam - the real composition root, its claim order, frame and reset - over a list
  /// and a log recorder. Board rows carry a stand-in category so a test can read it back.
  /// </summary>
  internal static (CaptureSeam Seam, ListSink Sink, ArmedClaimTests.LogRecorder Log) Live()
  {
    var sink = new ListSink();
    var log = new ArmedClaimTests.LogRecorder();
    return (new CaptureSeam(sink, log, id => id == 0 ? "" : $"Category {id}"), sink, log);
  }

  /// <summary>The window span that books under a capture class.</summary>
  private static ISpan Window(CaptureSeam seam, string source) => source switch
  {
    GilSources.QuestReward => seam.Quest,
    GilSources.FateReward => seam.Fate,
    GilSources.Repair => seam.Repair,
    GilSources.FcChest => seam.FcChest,
    GilSources.CustomDelivery => seam.CustomDelivery,
    _ => seam.WondrousTails,
  };

  private static WalletChange Change(long id, long ts, long delta, string flags = "NormalConditions", string addons = "") =>
    new(id, ts, 100_000, 100_000 + delta, delta, 129, flags, addons, "");

  [Fact]
  public void A_duty_books_one_row_per_change_inside_it_named_for_the_duty_and_none_after_leave()
  {
    var (seam, sink, log) = Live();
    seam.Duty.Open("Windurst: The Third Walk");
    seam.Witness(Change(1, T0, 1_250), Ms);
    seam.Witness(Change(2, T0 + 60, 1_800), Ms + 60_000);
    seam.Witness(Change(3, T0 + 90, -300), Ms + 90_000);
    seam.Duty.Close();
    seam.Witness(Change(4, T0 + 120, 77), Ms + 120_000);
    seam.Frame(Ms + 121_000);

    var first = new Booking(
      Timestamp: T0, Direction: "earned", Source: "duty_reward", Amount: 1_250,
      ItemId: 0, ItemName: "Windurst: The Third Walk", Category: "", Quantity: 1, UnitPrice: 1_250, IsHq: false,
      RetainerName: "", Counterparty: "", IsPending: false, MarketCity: "",
      Context: "chat ; territory 129; flags NormalConditions", WalletBacked: true);
    Assert.Equal(first, sink.Rows[0]);
    Assert.Equal(["duty_reward", "duty_reward", "duty_reward", GilSources.Catchall], sink.Rows.Select(r => r.Source));
    Assert.Equal(["earned", "earned", "spent", "earned"], sink.Rows.Select(r => r.Direction));
    Assert.All(sink.Rows.Take(3), r => Assert.Equal("Windurst: The Third Walk", r.ItemName));
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_board_span_names_each_drop_by_the_oldest_waiting_line_fee_included()
  {
    var (seam, sink, log) = Live();
    seam.Board.Open();
    Assert.Null(seam.Board.OnPurchaseLine(44_001, "Ascendant Twine", 1, false));
    Assert.Null(seam.Board.OnPurchaseLine(44_002, "Majestic Polish", 3, true));
    seam.Witness(Change(1, T0, -46_091, addons: "ItemSearch|ItemSearchResult"), Ms);
    seam.Witness(Change(2, T0 + 12, -31_496, addons: "ItemSearch|ItemSearchResult"), Ms + 12_000);
    seam.Board.Close();

    var first = new Booking(
      Timestamp: T0, Direction: "spent", Source: "mb_purchase", Amount: 46_091,
      ItemId: 44_001, ItemName: "Ascendant Twine", Category: "Category 44001", Quantity: 1, UnitPrice: 46_091, IsHq: false,
      RetainerName: "", Counterparty: "Market Board", IsPending: false, MarketCity: "", Context: "", WalletBacked: true);
    Assert.Equal(first, sink.Rows[0]);
    var second = sink.Rows[1];
    Assert.Equal(("Majestic Polish", 3, 10_498, true, 31_496L), (second.ItemName, second.Quantity, second.UnitPrice, second.IsHq, second.Amount));
    Assert.Equal(2, sink.Rows.Count);
    Assert.Equal(0, seam.Board.Waiting);
  }

  [Fact]
  public void A_drop_whose_line_lands_after_it_books_named_through_the_door()
  {
    var (seam, sink, log) = Live();
    seam.Board.Open();
    seam.Witness(Change(1, T0, -46_091), Ms);
    Assert.Empty(sink.Rows);

    var id = seam.Board.OnPurchaseLine(44_001, "Ascendant Twine", 1, false);

    Assert.Equal(1, id);
    var b = Assert.Single(sink.Rows);
    Assert.Equal(("mb_purchase", "Ascendant Twine", 46_091L, T0), (b.Source, b.ItemName, b.Amount, b.Timestamp));
    Assert.Empty(seam.Arbiter.Unclaimed);
  }

  [Fact]
  public void A_drop_no_line_names_within_the_wait_books_as_unknown_item_before_the_catchall()
  {
    var (seam, sink, log) = Live();
    seam.Board.Open();
    seam.Witness(Change(1, T0, -900), Ms);
    seam.Frame(Ms + 16);
    seam.Frame(Ms + 16 + BoardPurchaseAdapter.LineWaitMs);
    seam.Frame(Ms + 1_000);

    var b = Assert.Single(sink.Rows);
    Assert.Equal(("mb_purchase", "unknown item", 1, 900, "Market Board"), (b.Source, b.ItemName, b.Quantity, b.UnitPrice, b.Counterparty));
  }

  [Fact]
  public void A_drop_still_waiting_for_its_line_when_the_board_closes_books_as_unknown_item()
  {
    var (seam, sink, log) = Live();
    seam.Board.Open();
    seam.Witness(Change(1, T0, -900), Ms);
    seam.Board.Close();

    var b = Assert.Single(sink.Rows);
    Assert.Equal(("mb_purchase", "unknown item", 900L), (b.Source, b.ItemName, b.Amount));
  }

  [Fact]
  public void A_rise_inside_the_board_span_is_declined_and_falls_to_the_catchall()
  {
    var (seam, sink, log) = Live();
    seam.Board.Open();
    Assert.Null(seam.Board.Claim(Change(1, T0, 5_000)));
    seam.Witness(Change(1, T0, 5_000), Ms);
    seam.Frame(Ms + 1_000);

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.Catchall, "earned", 5_000L), (b.Source, b.Direction, b.Amount));
  }

  [Fact]
  public void A_line_still_waiting_when_the_board_closes_is_logged_and_dropped()
  {
    var (seam, sink, log) = Live();
    seam.Board.Open();
    seam.Board.OnPurchaseLine(44_001, "Ascendant Twine", 2, false);
    seam.Board.Close();

    Assert.Empty(sink.Rows);
    Assert.Equal(0, seam.Board.Waiting);
    Assert.Contains(log.Infos, m => m.Contains("Ascendant Twine x2"));
  }

  [Theory]
  [InlineData(GilSources.QuestReward, "The Wilds Call", "")]
  [InlineData(GilSources.FateReward, "Rude Awakening", "")]
  [InlineData(GilSources.Repair, "Repair", "Repair")]
  [InlineData(GilSources.FcChest, "FreeCompanyChest", "FreeCompanyChest")]
  [InlineData(GilSources.CustomDelivery, "SatisfactionSupply", "SatisfactionSupply")]
  [InlineData(GilSources.WondrousTails, "WeeklyBingoResult", "WeeklyBingoResult")]
  public void A_window_span_books_two_rows_under_its_class_and_none_after_close(string source, string name, string counterparty)
  {
    var (seam, sink, log) = Live();
    var span = Window(seam, source);
    span.Open(name, counterparty);
    seam.Witness(Change(1, T0, -171), Ms);
    seam.Witness(Change(2, T0 + 5, -74), Ms + 5_000);
    span.Close();
    seam.Witness(Change(3, T0 + 9, -40), Ms + 9_000);
    seam.Frame(Ms + 10_000);

    Assert.Equal([source, source, GilSources.Catchall], sink.Rows.Select(r => r.Source));
    var expected = new Booking(
      Timestamp: T0, Direction: "spent", Source: source, Amount: 171,
      ItemId: 0, ItemName: name, Category: "", Quantity: 1, UnitPrice: 171, IsHq: false,
      RetainerName: "", Counterparty: counterparty, IsPending: false, MarketCity: "",
      Context: Change(1, T0, -171).Context, WalletBacked: true);
    Assert.Equal(expected, sink.Rows[0]);
    Assert.Equal(74, sink.Rows[1].Amount);
  }

  [Fact]
  public void An_fc_chest_withdrawal_books_as_earned()
  {
    var (seam, sink, log) = Live();
    seam.FcChest.Open("FreeCompanyChest", "FreeCompanyChest");
    seam.Witness(Change(1, T0, 250_000, addons: "FreeCompanyChest"), Ms);
    seam.FcChest.Close();

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.FcChest, "earned", 250_000L), (b.Source, b.Direction, b.Amount));
  }

  [Fact]
  public void A_fate_reward_that_lands_after_the_window_set_up_books_under_the_name_read_at_post_setup()
  {
    // Witness #1056, real: +10,000 with FateReward open, after PreSetup and PostSetup had both run.
    var (seam, sink, log) = Live();
    seam.Fate.Open();
    seam.Fate.Rename("Rude Awakening");
    seam.Witness(new WalletChange(1056, 1792345939, 24_000_000, 24_010_000, 10_000, 1346,
      "NormalConditions|BoundByDuty|BoundByDuty56", "FateReward", ""), 1792345939L * 1000);
    seam.Fate.Close();

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.FateReward, "earned", 10_000L, "Rude Awakening"), (b.Source, b.Direction, b.Amount, b.ItemName));
  }

  [Fact]
  public void A_vendor_sale_inside_a_duty_books_as_a_vendor_sale_and_the_duty_is_no_contest()
  {
    var (seam, sink, log) = Live();
    seam.Duty.Open("the Clyteum");
    seam.VendorSale.Offer(new VendorSaleLine(3_000, 3), 5_000, "Clear Demimateria III", "Materia", false, T0, Ms);
    seam.Witness(Change(1, T0, 3_000, flags: "NormalConditions|BoundByDuty"), Ms + 10);

    var b = Assert.Single(sink.Rows);
    Assert.Equal(GilSources.VendorSale, b.Source);
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_quest_reward_inside_a_duty_books_once_as_the_quest()
  {
    // The old quest and duty diffs both booked these: rows 8257 and 8258, 200 gil each, one second apart.
    var (seam, sink, log) = Live();
    seam.Duty.Open("Interactive Training");
    seam.Quest.Open("Interact with the Battlefield");
    seam.Witness(Change(107, T0, 200, flags: "NormalConditions|BetweenAreas|BetweenAreas51|BoundByDuty56"), Ms);
    seam.Quest.Close();
    seam.Duty.Close();

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.QuestReward, "Interact with the Battlefield"), (b.Source, b.ItemName));
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void Two_window_spans_open_over_one_change_book_it_once_under_the_first_signed_in_and_log_a_contest()
  {
    // Neither window encloses the other: only the duty declares Encloses, so this overlap is a contest (ruling 4).
    var (seam, sink, log) = Live();
    seam.Quest.Open("The Wilds Call");
    seam.Fate.Open("Rude Awakening");
    seam.Witness(Change(1, T0, 500), Ms);
    seam.Quest.Close();
    seam.Fate.Close();

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.QuestReward, "The Wilds Call", 500L), (b.Source, b.ItemName, b.Amount));
    var warning = Assert.Single(log.Warnings);
    Assert.Contains("contest", warning);
    Assert.Contains(GilSources.QuestReward, warning);
    Assert.Contains(GilSources.FateReward, warning);
  }

  [Fact]
  public void Reset_forgets_held_changes_armed_lines_and_open_spans_so_a_later_frame_books_nothing_of_them()
  {
    var (seam, sink, log) = Live();
    seam.Witness(Change(1, T0, 777), Ms);
    Assert.Null(seam.VendorSale.Offer(new VendorSaleLine(20_000, 4), 0, "Clear Demimateria III", "", false, T0, Ms + 10));
    seam.Fare.Arm(614, "Travel to Vylbrand for 614 gil?", 129, Ms + 10);
    seam.Board.Open();
    Assert.Null(seam.Board.OnPurchaseLine(0, "Majestic Polish", 1, false));
    seam.Quest.Open("The Wilds Call");
    seam.Duty.Open("Windurst: The Third Walk");

    seam.Reset();

    Assert.Empty(seam.Arbiter.Unclaimed);
    Assert.Equal(0, seam.Board.Waiting);
    Assert.False(seam.Board.IsOpen);
    Assert.False(seam.Fare.IsArmed);
    Assert.False(seam.Quest.IsOpen);
    Assert.False(seam.Duty.IsOpen);

    // The armed sale line is gone: its amount, witnessed inside what was its leash, is nobody's.
    seam.Witness(Change(2, T0, 20_000), Ms + 200);
    Assert.Empty(sink.Rows);

    // A later frame books only that change: the 777 the door was holding is gone, never a late catchall.
    seam.Frame(Ms + 1_300);
    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.Catchall, 20_000L), (b.Source, b.Amount));
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_contest_counts_once_an_enclosing_span_never_counts_and_reset_leaves_the_count()
  {
    var (seam, _, _) = Live();
    seam.Duty.Open("Interactive Training");
    seam.Quest.Open("Interact with the Battlefield");
    // The quest owns it and the duty only encloses it: a finer name, not a contest.
    seam.Witness(Change(1, T0, 200), Ms);
    Assert.Equal(0, seam.Contests);

    // The quest and the FATE both claim it: one contest; the duty stays quiet.
    seam.Fate.Open("Rude Awakening");
    seam.Witness(Change(2, T0 + 5, 500), Ms + 5_000);
    Assert.Equal(1, seam.Contests);

    seam.Reset();
    Assert.Equal(1, seam.Contests);
    Assert.Equal(1, seam.Arbiter.Contests);
  }

  /// <summary>An adapter whose claim and expiry both throw: the seam's guards must hold around it.</summary>
  private sealed class Throwing : IClaimAdapter
  {
    public string Source => "test_throwing";

    public Booking? Claim(WalletChange change) => throw new InvalidOperationException("claim fault");

    public void Expire(long nowMs) => throw new InvalidOperationException("expiry fault");
  }

  [Fact]
  public void A_throwing_adapter_is_logged_with_its_stack_and_the_frame_still_runs_the_catchall()
  {
    var (seam, sink, log) = Live();
    seam.Witness(Change(1, T0, 777), Ms);
    Assert.True(seam.Registry.SignIn(new Throwing()));

    // The claim throws inside the door: logged, never out of the seam.
    seam.Witness(Change(2, T0, 5), Ms + 10);
    // The expiry throws: logged, and the door's tick still books the held change.
    seam.Frame(Ms + 1_000);

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.Catchall, 777L), (b.Source, b.Amount));
    Assert.Equal(2, log.Warnings.Count);
    Assert.Contains("witness #2 failed", log.Warnings[0]);
    Assert.Contains("test_throwing expiry failed", log.Warnings[1]);
    Assert.All(log.Warnings, w => Assert.Contains("InvalidOperationException", w));
    Assert.All(log.Warnings, w => Assert.Contains(" at ", w));
  }
}
