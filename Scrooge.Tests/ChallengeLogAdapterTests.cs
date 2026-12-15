using System.Collections.Generic;
using System.Linq;
using Scrooge.Capture;
using Scrooge.Capture.Adapters;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// What the Challenge Log adapter books, through the live composition root, now that the
/// completion line is the claim. The two witness rows are real: 2026-10-27's "Venture Capital"
/// 1,000 at the bell (booked then as a retainer transfer by the bell rule) and "My Big Break"
/// 2,000 after a desynth crystal line (booked then as unnamed). Measured 2026-11-01: the line
/// lands +8 ms after its reward, so the live order is wallet first; line first is pinned too.
/// Inside a reward span the span books the change on its frame, and past the catchall wait the
/// door books it as its fallback; either way the line reclaims that row.
/// </summary>
public class ChallengeLogAdapterTests
{
  private const long Ms = 1_793_143_145_000;

  /// <summary>The measured gap between a reward and its completion line.</summary>
  private const long LineLagMs = 8;

  private static readonly ChallengeLogEntry VentureCapitalEntry = new(33, "Venture Capital", 1_000);
  private static readonly ChallengeLogEntry MyBigBreakEntry = new(72, "My Big Break", 2_000);
  private static readonly ChallengeLogEntry OpenTheGates = new(39, "Open the Gates", 5_000);
  private static readonly ChallengeLogEntry InYourFate = new(70, "In Your FATE I", 1_000);

  /// <summary>Witness row 1223: +1,000 at the house bell, 2026-10-27.</summary>
  private static readonly WalletChange VentureCapital = new(1223, 1_793_143_145, 24_636_928, 24_637_928, 1_000, 649,
    "NormalConditions|OccupiedSummoningBell", "", "[62] You obtain a pair of imperial boots of scouting.");

  /// <summary>Witness row 1224: +2,000 in the house, mid-melt, 2026-10-27.</summary>
  private static readonly WalletChange MyBigBreak = new(1224, 1_793_144_418, 24_637_928, 24_639_928, 2_000, 649,
    "NormalConditions|Occupied39", "", "[57] You obtain an ice crystal.");

  /// <summary>Row 1223's rise off the bell, as a FATE's or a quest's reward would land.</summary>
  private static readonly WalletChange SpanReward = VentureCapital with { Flags = "NormalConditions" };

  [Fact]
  public void Wallet_first_at_the_bell_the_line_books_the_held_rise_named_for_the_entry_not_the_bell_rule()
  {
    var (seam, sink, _) = SpanAdapterTests.Live();
    seam.Witness(VentureCapital, Ms);
    var row = seam.ChallengeLog.Offer(VentureCapitalEntry, VentureCapital.Ts, Ms + LineLagMs);
    seam.Frame(Ms + 2_000);

    Assert.Equal(1L, row);
    var expected = new Booking(
      Timestamp: VentureCapital.Ts, Direction: "earned", Source: "challenge_log", Amount: 1_000,
      ItemId: 0, ItemName: "", Category: "", Quantity: 1, UnitPrice: 1_000, IsHq: false,
      RetainerName: "", Counterparty: "Venture Capital", IsPending: false, MarketCity: "",
      Context: "challenge log entry 33", WalletBacked: true);
    Assert.Equal(expected, Assert.Single(sink.Rows));
  }

  [Fact]
  public void Wallet_first_mid_melt_the_line_books_the_held_rise_before_the_catchall_takes_it()
  {
    var (seam, sink, _) = SpanAdapterTests.Live();
    seam.Witness(MyBigBreak, Ms);
    var row = seam.ChallengeLog.Offer(MyBigBreakEntry, MyBigBreak.Ts, Ms + LineLagMs);
    seam.Frame(Ms + 2_000);

    Assert.NotNull(row);
    var b = Assert.Single(sink.Rows);
    Assert.Equal(("challenge_log", "earned", 2_000L, "My Big Break"), (b.Source, b.Direction, b.Amount, b.Counterparty));
  }

  [Fact]
  public void Line_first_the_entry_arms_and_the_change_claims_it()
  {
    var (seam, sink, _) = SpanAdapterTests.Live();
    Assert.Null(seam.ChallengeLog.Offer(VentureCapitalEntry, VentureCapital.Ts, Ms));
    seam.Witness(VentureCapital, Ms + LineLagMs);
    seam.Frame(Ms + 2_000);

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.ChallengeLog, "Venture Capital"), (b.Source, b.Counterparty));
  }

  [Fact]
  public void An_mgp_entry_moves_no_gil_so_it_expires_unclaimed_and_books_nothing()
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    seam.ChallengeLog.Offer(OpenTheGates, VentureCapital.Ts, Ms);
    seam.Frame(Ms + ArmedClaim.LineLeashMs + 1);

    Assert.Empty(sink.Rows);
    Assert.Contains(log.Debugs, d => d.Contains("challenge_log armed earned 5,000 expired unclaimed"));
  }

  [Fact]
  public void An_entry_with_no_listed_reward_offers_nothing()
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    Assert.Null(seam.ChallengeLog.Offer(new ChallengeLogEntry(5, "Just Desserts", 0), VentureCapital.Ts, Ms));
    seam.Frame(Ms + ArmedClaim.LineLeashMs + 1);

    Assert.Empty(sink.Rows);
    Assert.DoesNotContain(log.Debugs, d => d.Contains("challenge_log armed"));
  }

  [Fact]
  public void A_rise_of_another_amount_is_not_the_entry_and_falls_to_the_catchall()
  {
    var (seam, sink, _) = SpanAdapterTests.Live();
    seam.ChallengeLog.Offer(OpenTheGates, MyBigBreak.Ts, Ms);
    seam.Witness(MyBigBreak, Ms);
    seam.Frame(Ms + 2_000);

    Assert.Equal(GilSources.Catchall, Assert.Single(sink.Rows).Source);
  }

  [Fact]
  public void Line_first_inside_a_fate_books_as_the_entry_and_the_fate_claim_is_a_logged_contest()
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    seam.Fate.Open("Fate", "Fate");
    seam.ChallengeLog.Offer(InYourFate, VentureCapital.Ts, Ms);
    seam.Witness(SpanReward, Ms);
    seam.Fate.Close();
    seam.Frame(Ms + 2_000);

    // The entry signed in first, so it books; the FATE span is not an enclosing span, so its claim is a contest (ruling 4).
    Assert.Equal(GilSources.ChallengeLog, Assert.Single(sink.Rows).Source);
    Assert.Contains(log.Warnings, w => w.Contains("contest:fate_reward"));
  }

  [Fact]
  public void Line_first_inside_a_duty_books_as_the_entry_and_the_duty_names_nothing_finer()
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    seam.Duty.Open("Sastasha");
    seam.ChallengeLog.Offer(new ChallengeLogEntry(1, "Feeling Lucky", 1_000), VentureCapital.Ts, Ms);
    seam.Witness(VentureCapital with { Flags = "NormalConditions|BoundByDuty" }, Ms);
    seam.Duty.Close();
    seam.Frame(Ms + 2_000);

    Assert.Equal(GilSources.ChallengeLog, Assert.Single(sink.Rows).Source);
    Assert.Empty(log.Warnings);   // the duty encloses: a finer name, not a contest
  }

  [Fact]
  public void The_line_8_ms_after_a_fate_booked_its_reward_reclaims_that_row_as_the_entry()
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    seam.Fate.Open("Fate", "Fate");
    seam.Fate.Rename("Steel Reign");
    seam.Witness(SpanReward, Ms);
    Assert.Equal(GilSources.FateReward, Assert.Single(sink.Rows).Source);
    var contests = seam.Contests;

    var row = seam.ChallengeLog.Offer(InYourFate, SpanReward.Ts, Ms + LineLagMs);
    seam.Fate.Close();
    seam.Frame(Ms + ArmedClaim.LineLeashMs + 1);

    Assert.Equal(1L, row);
    var expected = new Booking(
      Timestamp: SpanReward.Ts, Direction: "earned", Source: "challenge_log", Amount: 1_000,
      ItemId: 0, ItemName: "Steel Reign", Category: "", Quantity: 1, UnitPrice: 1_000, IsHq: false,
      RetainerName: "", Counterparty: "In Your FATE I", IsPending: false, MarketCity: "",
      Context: $"challenge log entry 70; reclaimed from fate_reward: {SpanReward.Context}", WalletBacked: true);
    Assert.Equal(expected, Assert.Single(sink.Rows));
    Assert.Equal(contests, seam.Contests);
    Assert.Contains(log.Infos, i => i == "[Capture] reclaimed row #1 from fate_reward to challenge_log \"In Your FATE I\" earned 1,000 "
      + "- the line 8 ms after the fate_reward row booked");
    Assert.Empty(log.Warnings);
    Assert.DoesNotContain(log.Debugs, d => d.Contains("challenge_log armed"));
  }

  [Fact]
  public void The_line_8_ms_after_the_duty_booked_its_reward_reclaims_that_row_as_the_entry()
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    seam.Duty.Open("Sastasha");
    seam.Witness(VentureCapital with { Flags = "NormalConditions|BoundByDuty" }, Ms);
    var contests = seam.Contests;
    seam.ChallengeLog.Offer(new ChallengeLogEntry(1, "Feeling Lucky", 1_000), VentureCapital.Ts, Ms + LineLagMs);
    seam.Duty.Close();
    seam.Frame(Ms + ArmedClaim.LineLeashMs + 1);

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.ChallengeLog, "Feeling Lucky", "Sastasha"), (b.Source, b.Counterparty, b.ItemName));
    Assert.StartsWith("challenge log entry 1; reclaimed from duty_reward: ", b.Context);
    Assert.Equal(contests, seam.Contests);
    Assert.Contains(log.Infos, i => i.StartsWith("[Capture] reclaimed row #1 from duty_reward to challenge_log"));
  }

  [Fact]
  public void The_line_1_5_s_after_the_span_row_reclaims_nothing_and_its_arm_expires()
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    seam.Fate.Open("Fate", "Fate");
    seam.Witness(SpanReward, Ms);
    seam.Frame(Ms + 1_000);
    Assert.Null(seam.ChallengeLog.Offer(InYourFate, SpanReward.Ts, Ms + 1_500));
    seam.Fate.Close();
    seam.Frame(Ms + 1_500 + ArmedClaim.LineLeashMs + 1);

    Assert.Equal(GilSources.FateReward, Assert.Single(sink.Rows).Source);
    Assert.Contains(log.Debugs, d => d.Contains("challenge_log armed earned 1,000 expired unclaimed"));
  }

  [Fact]
  public void The_line_1_5_s_after_the_span_row_reclaims_nothing_even_with_no_frame_between()
  {
    // The window is the door's rule, not the frame's trim: a row past it is never reclaimed.
    var (seam, sink, _) = SpanAdapterTests.Live();
    seam.Fate.Open("Fate", "Fate");
    seam.Witness(SpanReward, Ms);
    Assert.Null(seam.ChallengeLog.Offer(InYourFate, SpanReward.Ts, Ms + 1_500));
    seam.Fate.Close();

    Assert.Equal(GilSources.FateReward, Assert.Single(sink.Rows).Source);
  }

  [Fact]
  public void A_span_row_of_another_amount_is_not_touched()
  {
    var (seam, sink, _) = SpanAdapterTests.Live();
    seam.Fate.Open("Fate", "Fate");
    seam.Witness(MyBigBreak with { Flags = "NormalConditions" }, Ms);
    Assert.Null(seam.ChallengeLog.Offer(InYourFate, MyBigBreak.Ts, Ms + LineLagMs));
    seam.Fate.Close();
    seam.Frame(Ms + ArmedClaim.LineLeashMs + 1);

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.FateReward, 2_000L), (b.Source, b.Amount));
  }

  [Fact]
  public void A_vendor_sale_row_of_the_same_amount_is_that_sale_and_is_not_touched()
  {
    var (seam, sink, _) = SpanAdapterTests.Live();
    seam.VendorSale.Offer(new VendorSaleLine(1_000, 1), 5_000, "Clear Demimateria III", "Materia", false, SpanReward.Ts, Ms);
    seam.Witness(SpanReward, Ms);
    Assert.Null(seam.ChallengeLog.Offer(VentureCapitalEntry, SpanReward.Ts, Ms + LineLagMs));
    seam.Frame(Ms + ArmedClaim.LineLeashMs + 1);

    Assert.Equal(GilSources.VendorSale, Assert.Single(sink.Rows).Source);
  }

  [Fact]
  public void A_bell_held_change_is_booked_by_the_held_path_even_beside_a_quest_row_of_the_amount()
  {
    // A quest row of the same amount booked a moment before; the bell's change, held unclaimed,
    // is the line's own, and the held path wins first - the quest row keeps its name.
    var (seam, sink, log) = SpanAdapterTests.Live();
    seam.Quest.Open("Quest");
    seam.Witness(SpanReward with { Id = 1222 }, Ms);
    seam.Quest.Close();
    seam.Witness(VentureCapital, Ms + 100);
    seam.ChallengeLog.Offer(VentureCapitalEntry, VentureCapital.Ts, Ms + 100 + LineLagMs);
    seam.Frame(Ms + 2_000);

    Assert.Equal([GilSources.QuestReward, GilSources.ChallengeLog], sink.Rows.Select(r => r.Source));
    Assert.DoesNotContain(log.Infos, i => i.Contains("reclaimed"));
  }

  [Fact]
  public void A_row_is_reclaimed_once()
  {
    var (seam, sink, _) = SpanAdapterTests.Live();
    seam.Fate.Open("Fate", "Fate");
    seam.Witness(SpanReward, Ms);
    Assert.Equal(1L, seam.ChallengeLog.Offer(InYourFate, SpanReward.Ts, Ms + LineLagMs));
    Assert.Null(seam.ChallengeLog.Offer(InYourFate, SpanReward.Ts, Ms + 2 * LineLagMs));
    seam.Fate.Close();

    Assert.Equal(GilSources.ChallengeLog, Assert.Single(sink.Rows).Source);
  }

  [Fact]
  public void Reset_forgets_the_rows_the_reclaim_could_rename()
  {
    var (seam, sink, _) = SpanAdapterTests.Live();
    seam.Fate.Open("Fate", "Fate");
    seam.Witness(SpanReward, Ms);
    seam.Reset();
    Assert.Null(seam.ChallengeLog.Offer(InYourFate, SpanReward.Ts, Ms + LineLagMs));

    Assert.Equal(GilSources.FateReward, Assert.Single(sink.Rows).Source);
  }

  [Fact]
  public void The_line_1_2_s_after_a_bell_held_change_reclaims_the_bell_transfer_as_the_entry()
  {
    // The line lagged past the catchall wait: the bell rule booked the held change as a
    // transfer at 1 s, and the line 200 ms later reclaims that one row.
    var (seam, sink, log) = SpanAdapterTests.Live();
    seam.Witness(VentureCapital, Ms);
    seam.Frame(Ms + 1_000);
    Assert.Equal(GilSources.RetainerTransfer, Assert.Single(sink.Rows).Source);

    Assert.Equal(1L, seam.ChallengeLog.Offer(VentureCapitalEntry, VentureCapital.Ts, Ms + 1_200));
    seam.Frame(Ms + 1_200 + ArmedClaim.LineLeashMs + 1);

    var expected = new Booking(
      Timestamp: VentureCapital.Ts, Direction: "earned", Source: "challenge_log", Amount: 1_000,
      ItemId: 0, ItemName: "", Category: "", Quantity: 1, UnitPrice: 1_000, IsHq: false,
      RetainerName: "", Counterparty: "Venture Capital", IsPending: false, MarketCity: "",
      Context: $"challenge log entry 33; reclaimed from retainer_transfer: {VentureCapital.Context}", WalletBacked: true);
    Assert.Equal(expected, Assert.Single(sink.Rows));
    Assert.Contains(log.Infos, i => i.EndsWith("- the line 200 ms after the retainer_transfer row booked"));
  }

  [Fact]
  public void A_reclaimed_bell_transfer_drops_its_retainer()
  {
    var (seam, sink, _) = SpanAdapterTests.Live();
    seam.Witness(VentureCapital with { RetainerAtBell = "Ledger" }, Ms);
    seam.Frame(Ms + 1_000);
    seam.ChallengeLog.Offer(VentureCapitalEntry, VentureCapital.Ts, Ms + 1_200);

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.ChallengeLog, "", "Venture Capital"), (b.Source, b.RetainerName, b.Counterparty));
  }

  [Fact]
  public void An_fc_chest_withdrawal_of_the_same_amount_stays_a_chest_row()
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    seam.FcChest.Open("Free Company Chest", "Free Company Chest");
    seam.Witness(SpanReward, Ms);
    Assert.Null(seam.ChallengeLog.Offer(VentureCapitalEntry, SpanReward.Ts, Ms + LineLagMs));
    seam.FcChest.Close();
    seam.Frame(Ms + LineLagMs + ArmedClaim.LineLeashMs + 1);

    Assert.Equal(GilSources.FcChest, Assert.Single(sink.Rows).Source);
    Assert.Contains(log.Debugs, d => d.Contains("challenge_log armed earned 1,000 expired unclaimed"));
  }

  [Fact]
  public void A_repair_row_of_the_same_amount_is_not_touched()
  {
    var (seam, sink, _) = SpanAdapterTests.Live();
    seam.Repair.Open();
    seam.Witness(SpanReward, Ms);
    Assert.Null(seam.ChallengeLog.Offer(VentureCapitalEntry, SpanReward.Ts, Ms + LineLagMs));
    seam.Repair.Close();
    seam.Frame(Ms + ArmedClaim.LineLeashMs + 1);

    Assert.Equal(GilSources.Repair, Assert.Single(sink.Rows).Source);
  }

  /// <summary>A book that takes every booking and refuses every reclaim.</summary>
  private sealed class RefusingSink : IBookingSink
  {
    internal List<Booking> Rows { get; } = [];

    public long Book(Booking booking)
    {
      Rows.Add(booking);
      return Rows.Count;
    }

    public bool Reclaim(RowReclaim reclaim) => false;
  }

  [Fact]
  public void A_reclaim_the_book_refuses_is_loud_and_arms_nothing_so_a_later_rise_stays_unnamed()
  {
    var sink = new RefusingSink();
    var log = new ArmedClaimTests.LogRecorder();
    var seam = new CaptureSeam(sink, log);
    seam.Fate.Open("Fate", "Fate");
    seam.Witness(SpanReward, Ms);
    seam.Fate.Close();

    Assert.Null(seam.ChallengeLog.Offer(InYourFate, SpanReward.Ts, Ms + LineLagMs));
    seam.Witness(SpanReward with { Id = 1300 }, Ms + 500);
    seam.Frame(Ms + 2_000);

    Assert.Equal([GilSources.FateReward, GilSources.Catchall], sink.Rows.Select(r => r.Source));
    Assert.Contains(log.Warnings, w => w.StartsWith("[Capture] reclaim refused: the book took no fate_reward row #1"));
    Assert.DoesNotContain(log.Debugs, d => d.Contains("challenge_log armed"));
  }

  [Fact]
  public void The_adapter_signs_in_after_the_line_adapters_and_ahead_of_every_span()
  {
    var (seam, _, _) = SpanAdapterTests.Live();
    var order = seam.Registry.Adapters.Select(a => a.Source).ToList();
    Assert.Equal(order.IndexOf(GilSources.MbPurchase) + 1, order.IndexOf(GilSources.ChallengeLog));
    Assert.True(order.IndexOf(GilSources.ChallengeLog) < order.IndexOf(GilSources.QuestReward));
  }
}

/// <summary>The completion line's grammar, and the sheet's entries found by the name it carries.</summary>
public class ChallengeLogLineTests
{
  [Fact]
  public void The_completion_line_names_its_entry()
  {
    Assert.True(ChallengeLogLine.TryParse("", "Challenge log entry \"Venture Capital\" complete!", out var name));
    Assert.Equal("Venture Capital", name);
  }

  [Fact]
  public void The_progress_line_is_not_a_completion()
  {
    Assert.False(ChallengeLogLine.TryParse("", "Challenge log entry \"Size Doesn't Matter\" is almost complete!", out var name));
    Assert.Equal("", name);
  }

  [Theory]
  [InlineData("Challenge log entry \"Size Doesn't Matter\" complete!", "Size Doesn't Matter")]
  [InlineData("Challenge log entry “Size Doesn’t Matter” complete!", "Size Doesn’t Matter")]
  [InlineData("Challenge log entry \"Feeling Lucky? Punk!\" complete!", "Feeling Lucky? Punk!")]
  [InlineData("Challenge log entry \"The \"Big\" One\" complete!", "The \"Big\" One")]
  public void A_name_keeps_its_own_punctuation(string line, string expected)
  {
    Assert.True(ChallengeLogLine.TryParse("", line, out var name));
    Assert.Equal(expected, name);
  }

  [Theory]
  [InlineData("You obtain 1,000 MGP.")]
  [InlineData("You obtain 1,000 gil.")]
  [InlineData("Challenge log entry \"\" complete!")]
  [InlineData("The challenge log entry \"Venture Capital\" complete!")]
  public void Any_other_line_is_not_a_completion(string line) =>
    Assert.False(ChallengeLogLine.TryParse("", line, out _));

  [Theory]
  [InlineData("Some Player")]
  [InlineData("Some Player@Gilgamesh")]
  public void A_line_a_player_sent_is_not_a_completion(string sender) =>
    Assert.False(ChallengeLogLine.TryParse(sender, "Challenge log entry \"Venture Capital\" complete!", out _));

  [Fact]
  public void The_index_finds_an_entry_by_name_whichever_apostrophe_either_side_spells()
  {
    var index = new ChallengeLogIndex([new(12, "Size Doesn’t Matter", 0), new(33, "Venture Capital", 1_000)]);
    Assert.Equal(12u, index.Find("Size Doesn't Matter")?.Id);
    Assert.Equal(33u, index.Find("Venture Capital")?.Id);
    Assert.Null(index.Find("Open the Gates"));
    Assert.Equal(2, index.Count);
  }

  [Fact]
  public void A_name_two_entries_share_finds_neither_and_is_named_once()
  {
    var index = new ChallengeLogIndex([new(1, "Twins", 1_000), new(2, "Twins", 2_000), new(3, "Solo", 500)]);
    Assert.Null(index.Find("Twins"));
    Assert.True(index.IsShared("Twins"));
    Assert.False(index.IsShared("Solo"));
    Assert.Equal(["Twins"], index.Shared);
    Assert.Equal(1, index.Count);
  }
}
