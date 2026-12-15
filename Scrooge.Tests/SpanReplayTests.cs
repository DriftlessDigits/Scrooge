using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Scrooge.Capture;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Real <c>gil_witness</c> rows through the span adapters, each span opened and closed around
/// its rows at the hook the live plugin uses: four changes inside one duty, two board drops
/// with fee (the wallet moved before the "You purchase" line on both - the witness's last line
/// was empty at the drop), quest and duty rewards. Every row books exactly once, one row per
/// change, under the class that owns it, in row order. Repair has no witness row (the window
/// has not fired since the witness existed), so its row is synthetic and says so.
/// </summary>
public class SpanReplayTests
{
  internal sealed record WitnessRow(
    long Id, long Ts, long OldGil, long NewGil, long Delta, uint Territory, string Flags, string Addons, string LastLine,
    long? BookAmount = null, string? BookItem = null, int? BookQty = null)
  {
    internal WalletChange Change => new(Id, Ts, OldGil, NewGil, Delta, Territory, Flags, Addons, LastLine);
  }

  internal sealed record NetBook(long Timestamp, long Amount, string ItemName);

  internal sealed record Fixture(
    List<WitnessRow> MbPurchase, List<WitnessRow> QuestReward, List<WitnessRow> DutyReward,
    List<WitnessRow> DutySpanRows, NetBook DutySpanBook);

  internal static readonly Fixture Rows = JsonSerializer.Deserialize<Fixture>(
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "seam4-witness-rows.json")),
    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;

  /// <summary>A synthetic Repairs-window drop: no repair has moved the wallet since the witness existed.</summary>
  internal static readonly WitnessRow SyntheticRepair =
    new(-1, 1792360000, 24_480_630, 24_480_459, -171, 129, "NormalConditions|OccupiedInQuestEvent", "Repair", "[57] 1 item repaired.");

  /// <summary>One witness row and what the plugin does around it: span hooks before, lines after.</summary>
  private sealed record Step(WitnessRow Row, Action<CaptureSeam>? Before = null, Action<CaptureSeam>? After = null);

  private static Step InDuty(WitnessRow row, string duty) => new(row,
    Before: seam => seam.Duty.Open(duty), After: seam => seam.Duty.Close());

  /// <summary>A board drop, wallet first as the witness measured: the line lands after the drop.</summary>
  private static Step BoardDrop(WitnessRow row) => new(row,
    Before: seam => seam.Board.Open(),
    After: seam =>
    {
      Assert.NotNull(seam.Board.OnPurchaseLine(0, row.BookItem!, row.BookQty!.Value, false));
      seam.Board.Close();
    });

  private static Step QuestWindow(WitnessRow row) => new(row,
    Before: seam => seam.Quest.Open(row.BookItem!), After: seam => seam.Quest.Close());

  /// <summary>
  /// The Repairs window around its drop, the count line first as the synthetic row's trigger
  /// line says (the witness saw "1 item repaired." as the last line at the drop).
  /// </summary>
  private static Step RepairWindow(WitnessRow row) => new(row,
    Before: seam =>
    {
      seam.Repair.Open("Repair", "Repair");
      seam.Repair.OnCountLine(RepairCountOf(row), row.Ts * 1000 - 50);
    },
    After: seam => seam.Repair.Close());

  /// <summary>The count a witness row's trigger line names: its "[57] N items repaired." with the LogKind prefix cut off.</summary>
  internal static int RepairCountOf(WitnessRow row)
  {
    Assert.True(RepairLine.TryParse(row.LastLine[(row.LastLine.IndexOf(']') + 2)..], out var count));
    return count;
  }

  /// <summary>The replay loop with the spans in it: hooks before, the witness, hooks after, frames past the catchall wait.</summary>
  private static (List<Booking> Booked, ArmedClaimTests.LogRecorder Log) Drive(IEnumerable<Step> steps)
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    foreach (var step in steps)
    {
      var ms = step.Row.Ts * 1000;
      step.Before?.Invoke(seam);
      seam.Witness(step.Row.Change, ms);
      step.After?.Invoke(seam);
      seam.Frame(ms + 16);
      seam.Frame(ms + 1_000);
    }
    return (sink.Rows, log);
  }

  [Fact]
  public void The_four_changes_inside_one_duty_book_four_duty_rows_that_sum_to_the_old_net_row()
  {
    var rows = Rows.DutySpanRows.OrderBy(r => r.Ts).ToList();
    var duty = Rows.DutySpanBook.ItemName;
    var steps = rows.Select((r, i) => new Step(r,
      Before: i == 0 ? seam => seam.Duty.Open(duty) : null,
      After: i == rows.Count - 1 ? seam => seam.Duty.Close() : null));

    var (booked, log) = Drive(steps);

    Assert.Equal(4, booked.Count);
    Assert.All(booked, b => Assert.Equal((GilSources.DutyReward, duty, "earned"), (b.Source, b.ItemName, b.Direction)));
    Assert.Equal([1_250L, 1_250, 1_250, 1_800], booked.Select(b => b.Amount));
    Assert.Equal(5_550, booked.Sum(b => b.Amount));
    Assert.Equal(rows.Select(r => r.Ts), booked.Select(b => b.Timestamp));
    // The pin: the per-change rows sum to the old net row exactly - same gil, joinable to the wallet.
    Assert.Equal(Rows.DutySpanBook.Amount, booked.Sum(b => b.Amount));
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void The_two_board_drops_book_two_mb_purchase_rows_with_fee_included_amounts()
  {
    var rows = Rows.MbPurchase.OrderBy(r => r.Ts).ToList();
    Assert.All(rows, r => Assert.Equal("", r.LastLine));

    var (booked, log) = Drive(rows.Select(BoardDrop));

    Assert.Equal([GilSources.MbPurchase, GilSources.MbPurchase], booked.Select(b => b.Source));
    Assert.Equal(["Ascendant Twine", "Majestic Polish"], booked.Select(b => b.ItemName));
    Assert.Equal(rows.Select(r => r.BookAmount!.Value), booked.Select(b => b.Amount));
    Assert.Equal([46_091L, 31_496], booked.Select(b => b.Amount));
    Assert.All(booked, b => Assert.Equal(("spent", "Market Board"), (b.Direction, b.Counterparty)));
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_repair_span_with_a_synthetic_row_books_once_as_repair()
  {
    var (booked, _) = Drive([RepairWindow(SyntheticRepair)]);

    var b = Assert.Single(booked);
    Assert.Equal((GilSources.Repair, "spent", 171L, "Repair", "Repair"), (b.Source, b.Direction, b.Amount, b.ItemName, b.Counterparty));
    Assert.Equal((1, 171), (b.Quantity, b.UnitPrice));
  }

  [Fact]
  public void The_mixed_list_books_one_row_per_witness_row_in_row_order()
  {
    // Row 107 is in both the quest and the duty export: the old quest and duty diffs each booked it.
    // Here it is the quest window inside the duty, and books once, as the quest.
    var quest107 = Rows.QuestReward.Single(r => r.Id == 107);
    var steps = new List<Step>();
    steps.AddRange(Rows.MbPurchase.Select(BoardDrop));
    steps.AddRange(Rows.QuestReward.Where(r => r.Id != 107).Select(QuestWindow));
    steps.Add(new Step(quest107,
      Before: seam => { seam.Duty.Open("Interactive Training"); seam.Quest.Open(quest107.BookItem!); },
      After: seam => { seam.Quest.Close(); seam.Duty.Close(); }));
    steps.AddRange(Rows.DutyReward.Where(r => r.Id != 107).Select(r => InDuty(r, "Interactive Training")));
    steps.AddRange(Rows.DutySpanRows.Select(r => InDuty(r, Rows.DutySpanBook.ItemName)));
    steps.Add(RepairWindow(SyntheticRepair));
    var ordered = steps.OrderBy(s => s.Row.Ts).ToList();

    var (booked, log) = Drive(ordered);

    Assert.Equal(
      [GilSources.QuestReward, GilSources.DutyReward, GilSources.QuestReward,
        GilSources.MbPurchase, GilSources.MbPurchase,
        GilSources.DutyReward, GilSources.DutyReward, GilSources.DutyReward, GilSources.DutyReward, GilSources.Repair],
      booked.Select(b => b.Source));
    Assert.Equal(ordered.Select(s => Math.Abs(s.Row.Delta)), booked.Select(b => b.Amount));
    Assert.Equal(ordered.Select(s => s.Row.Ts), booked.Select(b => b.Timestamp));
    Assert.Empty(log.Warnings);
  }
}
