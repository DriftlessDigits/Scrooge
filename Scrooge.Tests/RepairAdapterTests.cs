using System.Collections.Generic;
using System.Linq;
using Scrooge.Capture;
using Scrooge.Capture.Adapters;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The repair count: the mender's "N items repaired." lines ride each repair row as its
/// quantity, in either order against the wallet drop. Line first, the tally books with the
/// next repair change; line after, within the leash, the line completes the booked row through
/// the completion callback the live side wires to a <c>transactions</c> update - closing the
/// window ends the span, not the leash, and an unheard row is named when its leash ends. The 245-gil
/// shape is the hand-set 2026-09-05 row: one Repair All confirm, "1 item repaired." +
/// "3 items repaired.", quantity 4, unit 61. Driven through the live seam over a list.
/// </summary>
public class RepairAdapterTests
{
  private const long T0 = 1_800_000_000;
  private const long Ms = T0 * 1000;

  private static WalletChange Drop(long id, long ts, long amount) =>
    new(id, ts, 100_000, 100_000 - amount, -amount, 129, "NormalConditions|OccupiedInQuestEvent", "Repair", "");

  /// <summary>The live seam with the Repairs window open and the completion callback recording into a list.</summary>
  private static (CaptureSeam Seam, ListSink Sink, ArmedClaimTests.LogRecorder Log, List<(long RowId, int Quantity, int Unit)> Completed) Open()
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    var completed = new List<(long, int, int)>();
    seam.Repair.OnCountCompleted = c =>
    {
      completed.Add((c.RowId, c.Quantity, c.UnitPrice));
      return true;
    };
    seam.Repair.Open("Repair", "Repair");
    return (seam, sink, log, completed);
  }

  [Fact]
  public void A_line_before_the_change_books_the_row_with_the_tally_as_its_quantity()
  {
    var (seam, sink, log, completed) = Open();
    seam.Repair.OnCountLine(1, Ms - 80);
    seam.Repair.OnCountLine(3, Ms - 50);
    Assert.Equal(4, seam.Repair.Tally);
    seam.Witness(Drop(1, T0, 245), Ms);
    seam.Repair.Close();

    var b = Assert.Single(sink.Rows);
    Assert.Equal((GilSources.Repair, "spent", 245L, 4, 61), (b.Source, b.Direction, b.Amount, b.Quantity, b.UnitPrice));
    Assert.Empty(completed);
    Assert.Equal(0, seam.Repair.Tally);
    Assert.Empty(log.Warnings);
    Assert.Equal(
      ["[Capture] repair count 1 went to the tally, booked on row #1 at quantity 4 - line -80 ms from row #1's wallet change",
        "[Capture] repair count 3 went to the tally, booked on row #1 at quantity 4 - line -50 ms from row #1's wallet change"],
      log.Infos);
  }

  [Fact]
  public void Two_lines_after_one_change_complete_the_row_to_quantity_four_unit_61()
  {
    var (seam, sink, log, completed) = Open();
    seam.Witness(Drop(1, T0, 245), Ms);
    seam.Repair.OnCountLine(1, Ms + 40);
    seam.Repair.OnCountLine(3, Ms + 60);
    seam.Repair.Close();

    var b = Assert.Single(sink.Rows);
    Assert.Equal((1, 245), (b.Quantity, b.UnitPrice));
    // The first line replaces the default quantity one; the second adds.
    Assert.Equal([(1L, 1, 245), (1L, 4, 61)], completed);
    Assert.Empty(log.Warnings);
    Assert.Equal(
      ["[Capture] repair count 1 completed row #1: quantity 1, unit 245 - line +40 ms from its wallet change",
        "[Capture] repair count 3 completed row #1: quantity 4, unit 61 - line +60 ms from its wallet change"],
      log.Infos);
  }

  [Fact]
  public void A_line_past_the_leash_goes_to_the_tally_not_the_old_row()
  {
    var (seam, sink, log, completed) = Open();
    seam.Witness(Drop(1, T0, 245), Ms);
    seam.Repair.OnCountLine(2, Ms + RepairAdapter.CountLeashMs + 1);
    Assert.Empty(completed);
    Assert.Equal(2, seam.Repair.Tally);
    seam.Witness(Drop(2, T0 + 5, 100), Ms + 5_000);
    seam.Repair.Close();

    Assert.Equal([1, 2], sink.Rows.Select(r => r.Quantity));
    Assert.Equal(50, sink.Rows[1].UnitPrice);
    Assert.Empty(completed);
    // The nearest change to the line was row 1's (2,001 ms after it, 2,999 before row 2's).
    Assert.Contains("[Capture] repair count 2 went to the tally, booked on row #2 at quantity 2 - line +2,001 ms from row #1's wallet change", log.Infos);
    Assert.Equal(["[Capture] repair row #1 count not heard - booked at quantity 1, left as is"], log.Warnings);
  }

  [Fact]
  public void A_line_inside_the_leash_but_after_the_next_change_completes_the_next_row()
  {
    var (seam, sink, _, completed) = Open();
    seam.Witness(Drop(1, T0, 61), Ms);
    seam.Witness(Drop(2, T0 + 1, 55), Ms + 500);
    seam.Repair.OnCountLine(1, Ms + 700);

    Assert.Equal([(2L, 1, 55)], completed);
  }

  [Fact]
  public void Two_separate_deductions_each_get_their_own_line()
  {
    var (seam, sink, log, completed) = Open();
    seam.Witness(Drop(1, T0, 61), Ms);
    seam.Repair.OnCountLine(1, Ms + 30);
    seam.Witness(Drop(2, T0 + 1, 55), Ms + 1_000);
    seam.Repair.OnCountLine(1, Ms + 1_030);
    seam.Repair.Close();

    Assert.Equal([61L, 55], sink.Rows.Select(r => r.Amount));
    Assert.Equal([(1L, 1, 61), (2L, 1, 55)], completed);
    Assert.Empty(log.Warnings);
    Assert.Equal(2, log.Infos.Count(m => m.StartsWith("[Capture] repair count 1 completed row #")));
  }

  [Fact]
  public void A_change_with_no_line_keeps_quantity_one_and_is_named_when_its_leash_ends_not_at_close()
  {
    var (seam, sink, log, completed) = Open();
    seam.Witness(Drop(1, T0, 171), Ms);
    seam.Repair.Close();
    Assert.Empty(log.Warnings);
    seam.Frame(Ms + RepairAdapter.CountLeashMs);
    Assert.Empty(log.Warnings);
    seam.Frame(Ms + RepairAdapter.CountLeashMs + 1);

    var b = Assert.Single(sink.Rows);
    Assert.Equal((1, 171), (b.Quantity, b.UnitPrice));
    Assert.Empty(completed);
    Assert.Equal(["[Capture] repair row #1 count not heard - booked at quantity 1, left as is"], log.Warnings);
    // The leash ended once: later frames name the row no more.
    seam.Frame(Ms + 10_000);
    Assert.Single(log.Warnings);
  }

  [Fact]
  public void A_line_after_close_but_inside_the_leash_completes_the_row()
  {
    var (seam, sink, log, completed) = Open();
    seam.Witness(Drop(1, T0, 245), Ms);
    seam.Repair.Close();
    seam.Frame(Ms + 16);
    seam.Repair.OnCountLine(4, Ms + 300);
    seam.Frame(Ms + RepairAdapter.CountLeashMs + 1);

    Assert.Single(sink.Rows);
    Assert.Equal([(1L, 4, 61)], completed);
    Assert.Empty(log.Warnings);
    Assert.Equal(["[Capture] repair count 4 completed row #1: quantity 4, unit 61 - line +300 ms from its wallet change"], log.Infos);
  }

  [Fact]
  public void A_line_with_no_span_and_no_live_row_is_dropped_with_a_debug_line()
  {
    var (seam, _, log, completed) = Open();
    seam.Repair.Close();
    seam.Repair.OnCountLine(2, Ms);

    Assert.Empty(completed);
    Assert.Equal(0, seam.Repair.Tally);
    Assert.Contains("[Capture] repair count 2 with no Repairs window open and no repair row inside its leash - dropped", log.Debugs);
  }

  [Fact]
  public void A_count_the_book_refuses_is_a_warning_not_a_completion()
  {
    var (seam, _, log) = SpanAdapterTests.Live();
    var offered = new List<RepairCount>();
    seam.Repair.OnCountCompleted = c =>
    {
      offered.Add(c);
      return false;
    };
    seam.Repair.Open("Repair", "Repair");
    seam.Witness(Drop(1, T0, 245), Ms);
    seam.Repair.OnCountLine(4, Ms + 40);

    Assert.Equal([new RepairCount(1, 4, 61)], offered);
    Assert.DoesNotContain(log.Infos, m => m.Contains("completed row"));
    Assert.Equal(["[Capture] repair count 4 for row #1 not written - the book took no row (quantity 4, unit 61) - line +40 ms from its wallet change"],
      log.Warnings);

    // The row stays unheard, so its leash end names it too.
    seam.Frame(Ms + RepairAdapter.CountLeashMs + 1);
    Assert.Equal("[Capture] repair row #1 count not heard - booked at quantity 1, left as is", log.Warnings[^1]);
  }

  [Fact]
  public void A_count_with_no_writer_wired_is_a_warning_not_a_completion()
  {
    var (seam, _, log) = SpanAdapterTests.Live();
    seam.Repair.Open("Repair", "Repair");
    seam.Witness(Drop(1, T0, 245), Ms);
    seam.Repair.OnCountLine(4, Ms + 40);

    Assert.DoesNotContain(log.Infos, m => m.Contains("completed row"));
    Assert.Contains(log.Warnings, m => m.StartsWith("[Capture] repair count 4 for row #1 not written"));
  }

  [Fact]
  public void A_tally_pending_at_close_is_dropped_and_books_nothing()
  {
    var (seam, sink, log, completed) = Open();
    seam.Repair.OnCountLine(3, Ms);
    seam.Repair.Close();

    Assert.Empty(sink.Rows);
    Assert.Empty(completed);
    Assert.Empty(log.Warnings);
    Assert.Contains(log.Debugs, m => m.Contains("repair tally of 3 dropped at close"));
    Assert.Equal(["[Capture] repair count 3 went to the tally, dropped at close - no repair wallet change in the span"], log.Infos);

    // The next window starts clean: its drop books at quantity one, not three.
    seam.Repair.Open("Repair", "Repair");
    seam.Witness(Drop(1, T0 + 60, 90), Ms + 60_000);
    Assert.Equal(1, Assert.Single(sink.Rows).Quantity);
  }

  [Fact]
  public void A_line_with_the_span_closed_past_the_leash_is_dropped()
  {
    var (seam, sink, log, completed) = Open();
    seam.Witness(Drop(1, T0, 245), Ms);
    seam.Repair.OnCountLine(4, Ms + 20);
    seam.Repair.Close();
    seam.Repair.OnCountLine(9, Ms + RepairAdapter.CountLeashMs + 1);
    Assert.Equal([(1L, 4, 61)], completed);

    seam.Repair.Open("Repair", "Repair");
    seam.Witness(Drop(2, T0 + 60, 100), Ms + 60_000);
    seam.Repair.Close();
    seam.Frame(Ms + 60_000 + RepairAdapter.CountLeashMs + 1);

    // The late line reached neither row 1 nor the next window's row.
    Assert.Equal([(1L, 4, 61)], completed);
    Assert.Equal(1, sink.Rows[1].Quantity);
    Assert.Contains("[Capture] repair count 9 with no Repairs window open and no repair row inside its leash - dropped", log.Debugs);
    Assert.Equal(["[Capture] repair row #2 count not heard - booked at quantity 1, left as is"], log.Warnings);
  }

  [Fact]
  public void Reset_forgets_the_live_row()
  {
    var (seam, sink, log, completed) = Open();
    seam.Witness(Drop(1, T0, 245), Ms);
    seam.Repair.OnCountLine(1, Ms + 1_000);
    seam.Reset();
    Assert.False(seam.Repair.IsOpen);

    // Reopened inside the old row's leash: the line must not reach row 1; it waits for the next window's row.
    seam.Repair.Open("Repair", "Repair");
    seam.Repair.OnCountLine(2, Ms + 1_500);
    Assert.Equal([(1L, 1, 245)], completed);
    seam.Witness(Drop(2, T0 + 2, 100), Ms + 1_600);
    Assert.Equal(2, sink.Rows[1].Quantity);
    // Row 1 was heard: the reset named nothing.
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void Reset_forgets_the_tally()
  {
    var (seam, sink, log, _) = Open();
    seam.Repair.OnCountLine(3, Ms);
    seam.Reset();
    Assert.Equal(0, seam.Repair.Tally);
    Assert.Contains("[Capture] repair tally of 3 dropped at reset", log.Debugs);

    seam.Repair.Open("Repair", "Repair");
    seam.Witness(Drop(1, T0 + 1, 100), Ms + 1_000);
    Assert.Equal(1, Assert.Single(sink.Rows).Quantity);
  }

  [Fact]
  public void Reset_names_an_unheard_row_at_warning_before_forgetting_it()
  {
    var (seam, _, log, completed) = Open();
    seam.Witness(Drop(1, T0, 171), Ms);
    seam.Reset();
    Assert.Equal(["[Capture] repair row #1 count not heard - booked at quantity 1, forgotten at reset"], log.Warnings);

    // Forgotten: a line inside the old leash and the old leash's end both pass it by.
    seam.Repair.OnCountLine(1, Ms + 500);
    seam.Frame(Ms + RepairAdapter.CountLeashMs + 1);
    Assert.Empty(completed);
    Assert.Single(log.Warnings);
  }

  [Fact]
  public void A_rise_inside_the_window_books_as_a_plain_span_row_and_leaves_the_tally_waiting()
  {
    var (seam, sink, _, _) = Open();
    seam.Repair.OnCountLine(2, Ms - 50);
    seam.Witness(new WalletChange(1, T0, 100_000, 100_500, 500, 129, "NormalConditions", "Repair", ""), Ms);

    var b = Assert.Single(sink.Rows);
    Assert.Equal(("earned", 1, 500), (b.Direction, b.Quantity, b.UnitPrice));
    Assert.Equal(2, seam.Repair.Tally);
  }

  [Theory]
  [InlineData(245, 4, 61)]
  [InlineData(212, 2, 106)]
  [InlineData(399, 9, 44)]
  [InlineData(171, 0, 171)]
  public void The_unit_price_is_the_amount_over_the_count_floored(long amount, int quantity, int unit)
  {
    Assert.Equal(unit, RepairAdapter.UnitPrice(amount, quantity));
  }
}
