using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Scrooge.Capture;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE CONTRACT, END TO END: every real <c>gil_witness</c> row the chat-line and span fixtures
/// hold, through one seam signed in in the live claim order (the five chat-line adapters, the
/// board, quest, FATE, repair, FC chest, custom delivery, Wondrous Tails, then the duty), driven
/// the way the frame witness drives it - the line or hook before, the witness, the line or hook
/// after, then frames past the one-second catchall wait. What this proves: no adapter steals a
/// row from another - every row books exactly once, under the class that owns it, with no
/// refusal and no contest. What it cannot prove is the live firing; that proof is the sitrep
/// audits reading zero on the same day's play before and after the build - the <c>wallet</c>
/// line (every wallet move backed by a book row, every wallet-backed row by a move), the
/// <c>witness</c> line (the sale feed against the book), and the catchall queue.
/// </summary>
public class SeamReplayTests
{
  private sealed record Seam3Row(
    long Id, long Ts, long OldGil, long NewGil, long Delta, uint Territory, string Flags, string Addons, string LastLine)
  {
    internal WalletChange Change => new(Id, Ts, OldGil, NewGil, Delta, Territory, Flags, Addons, LastLine);

    /// <summary>The chat line without its "[57] " channel tag, as the listener's parsers see it.</summary>
    internal string Text => LastLine.Length > 0 && LastLine[0] == '[' ? LastLine[(LastLine.IndexOf(']') + 2)..] : LastLine;
  }

  private static readonly Dictionary<string, List<Seam3Row>> Seam3 = JsonSerializer.Deserialize<Dictionary<string, List<Seam3Row>>>(
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "seam3-witness-rows.json")),
    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;

  private static SpanReplayTests.Fixture Seam4 => SpanReplayTests.Rows;

  /// <summary>One witness row, what the plugin does around it, and the class it must book under.</summary>
  private sealed record Step(long Id, long Ts, WalletChange Change, string Expected,
    Action<CaptureSeam, long>? Before = null, Action<CaptureSeam, long>? After = null);

  private static Step VendorLineFirst(Seam3Row row) => new(row.Id, row.Ts, row.Change, GilSources.VendorSale, Before: (seam, ms) =>
  {
    Assert.True(VendorSaleLine.TryParse(row.Text, out var sale));
    Assert.Null(seam.VendorSale.Offer(sale, 0, row.Text, "", false, row.Ts, ms));
  });

  private static Step TeleportLineFirst(Seam3Row row) => new(row.Id, row.Ts, row.Change, GilSources.Teleport, Before: (seam, ms) =>
    Assert.Null(seam.Teleport.Offer(TeleportLine.TryParse(row.Text)!.Value, row.Ts, ms)));

  private static Step TeleportLineAfter(Seam3Row row) => new(row.Id, row.Ts, row.Change, GilSources.Teleport, After: (seam, ms) =>
    Assert.NotNull(seam.Teleport.Offer(TeleportLine.TryParse($"You spent {-row.Delta:N0} gil.")!.Value, row.Ts, ms)));

  private static Step NpcLineAfter(Seam3Row row) => new(row.Id, row.Ts, row.Change, GilSources.NpcPurchase, After: (seam, ms) =>
    Assert.NotNull(seam.NpcPurchase.Offer(NpcPurchaseLine.TryParse($"You purchase an apartment deed for {-row.Delta:N0} gil.")!.Value,
      0, "apartment deed", "", 1, false, row.Ts, ms)));

  private static Step FarePromptFirst(Seam3Row row) => new(row.Id, row.Ts, row.Change, GilSources.Fare, Before: (seam, ms) =>
  {
    Assert.True(FarePrompt.TryParse($"Travel to Vylbrand for {-row.Delta:N0} gil?", out var fare));
    seam.Fare.Arm(fare, $"Travel to Vylbrand for {fare:N0} gil?", row.Territory, ms);
  });

  /// <summary>
  /// The real catchall row: an NPC's thank-you for an elixir, in a duty the fixture does not
  /// open. Nothing names it, so it waits out the second and books as <c>catchall</c>.
  /// </summary>
  private static Step Unclaimed(Seam3Row row) => new(row.Id, row.Ts, row.Change, GilSources.Catchall);

  /// <summary>A board drop, wallet first as the witness measured: the line lands after the drop, then the board closes.</summary>
  private static Step BoardDrop(SpanReplayTests.WitnessRow row) => new(row.Id, row.Ts, row.Change, GilSources.MbPurchase,
    Before: (seam, _) => seam.Board.Open(),
    After: (seam, _) =>
    {
      Assert.NotNull(seam.Board.OnPurchaseLine(0, row.BookItem!, row.BookQty!.Value, false));
      seam.Board.Close();
    });

  private static Step QuestWindow(SpanReplayTests.WitnessRow row) => new(row.Id, row.Ts, row.Change, GilSources.QuestReward,
    Before: (seam, _) => seam.Quest.Open(row.BookItem!), After: (seam, _) => seam.Quest.Close());

  /// <summary>Row 107: the quest window inside the duty - the old quest and duty diffs each booked it; here it is the quest's.</summary>
  private static Step QuestInsideDuty(SpanReplayTests.WitnessRow row) => new(row.Id, row.Ts, row.Change, GilSources.QuestReward,
    Before: (seam, _) => { seam.Duty.Open("Interactive Training"); seam.Quest.Open(row.BookItem!); },
    After: (seam, _) => { seam.Quest.Close(); seam.Duty.Close(); });

  /// <summary>
  /// The synthetic repair drop (no repair has moved the wallet since the witness existed) inside
  /// its Repairs window, its "1 item repaired." line before the drop as the row's trigger line says.
  /// </summary>
  private static Step RepairWindow(SpanReplayTests.WitnessRow row) => new(row.Id, row.Ts, row.Change, GilSources.Repair,
    Before: (seam, ms) =>
    {
      seam.Repair.Open("Repair", "Repair");
      seam.Repair.OnCountLine(SpanReplayTests.RepairCountOf(row), ms);
    },
    After: (seam, _) => seam.Repair.Close());

  private static Step InDuty(SpanReplayTests.WitnessRow row, string duty) => new(row.Id, row.Ts, row.Change, GilSources.DutyReward,
    Before: (seam, _) => seam.Duty.Open(duty), After: (seam, _) => seam.Duty.Close());

  /// <summary>The union of both fixtures and the synthetic repair, each row once, in witness order.</summary>
  private static List<Step> Union()
  {
    var steps = new List<Step>();
    steps.AddRange(Seam3["vendor_at_bell"].Select(VendorLineFirst));
    steps.AddRange(Seam3["teleport_line_before"].Select(TeleportLineFirst));
    steps.AddRange(Seam3["teleport_line_after"].Select(TeleportLineAfter));
    steps.AddRange(Seam3["npc_purchase"].Select(NpcLineAfter));
    steps.AddRange(Seam3["fare"].Select(FarePromptFirst));
    steps.AddRange(Seam3["catchall"].Select(Unclaimed));
    steps.AddRange(Seam4.MbPurchase.Select(BoardDrop));
    steps.AddRange(Seam4.QuestReward.Select(r => r.Id == 107 ? QuestInsideDuty(r) : QuestWindow(r)));
    steps.AddRange(Seam4.DutyReward.Where(r => r.Id != 107).Select(r => InDuty(r, "Interactive Training")));
    steps.AddRange(Seam4.DutySpanRows.Select(r => InDuty(r, Seam4.DutySpanBook.ItemName)));
    steps.Add(RepairWindow(SpanReplayTests.SyntheticRepair));
    return steps.OrderBy(s => s.Ts).ToList();
  }

  /// <summary>
  /// The frame witness's drive: chat or hook before, the witness on its frame, chat or hook
  /// after, then the next frame and one past the catchall wait - each frame every adapter's
  /// expiry, then the door's tick.
  /// </summary>
  private static (List<Booking> Booked, ArmedClaimTests.LogRecorder Log) Drive(IEnumerable<Step> steps)
  {
    var (seam, sink, log) = SpanAdapterTests.Live();
    foreach (var step in steps)
    {
      var ms = step.Ts * 1000;
      step.Before?.Invoke(seam, ms - 100);
      seam.Witness(step.Change, ms);
      step.After?.Invoke(seam, ms + 200);
      seam.Frame(ms + 16);
      seam.Frame(ms + 1_016);
    }
    return (sink.Rows, log);
  }

  [Fact]
  public void Every_fixture_row_books_once_under_its_own_class_and_no_adapter_steals_another_ones_row()
  {
    var steps = Union();
    // Seven chat-line rows, two board drops, two quest rows, one more duty reward, four duty-span rows, the synthetic repair.
    Assert.Equal(17, steps.Count);
    Assert.Equal(steps.Count, steps.Select(s => s.Id).Distinct().Count());

    var (booked, log) = Drive(steps);

    Assert.Equal(steps.Select(s => s.Expected), booked.Select(b => b.Source));
    Assert.Equal(steps.Select(s => s.Change.Amount), booked.Select(b => b.Amount));
    Assert.Equal(steps.Select(s => s.Change.Direction), booked.Select(b => b.Direction));
    Assert.Equal(steps.Select(s => s.Ts), booked.Select(b => b.Timestamp));
    // No refusal (a wallet-backed booking no held change matched) and no contest (two claimants on one change).
    Assert.Empty(log.Warnings);
    // The five named fixture classes, each booked once in this one run: a vendor sale at the
    // bell, a teleport, a repair, a board purchase with fee, and the catchall.
    Assert.Equal(Seam3["vendor_at_bell"].Count, booked.Count(b => b.Source == GilSources.VendorSale));
    Assert.Equal(Seam3["teleport_line_before"].Count + Seam3["teleport_line_after"].Count,
      booked.Count(b => b.Source == GilSources.Teleport));
    Assert.Single(booked, b => b.Source == GilSources.Repair && b.Amount == 171 && b.Quantity == 1);
    // The repair's count line went to the tally and booked on its row, one information line, no "count not heard".
    Assert.Single(log.Infos, m => m.StartsWith("[Capture] repair count 1 went to the tally, booked on row #"));
    Assert.Equal(Seam4.MbPurchase.Select(r => r.BookAmount!.Value).Order(),
      booked.Where(b => b.Source == GilSources.MbPurchase).Select(b => b.Amount).Order());
    Assert.Single(booked, b => b.Source == GilSources.Catchall);
  }

  [Fact]
  public void The_real_catchall_row_books_once_as_catchall_through_the_full_registry()
  {
    var row = Assert.Single(Seam3["catchall"]);

    var (booked, log) = Drive([Unclaimed(row)]);

    var b = Assert.Single(booked);
    Assert.Equal((GilSources.Catchall, "earned", 1_000L), (b.Source, b.Direction, b.Amount));
    Assert.Equal(row.Change.Context, b.Context);
    Assert.Empty(log.Warnings);
  }
}
