using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Scrooge.Capture;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Real <c>gil_witness</c> rows through the seam, with each chat line landing on the side of
/// its wallet change the witness measured: vendor lines before the wallet (374 of 400), a
/// teleport line on either side, the NPC purchase line after. Every row books exactly once,
/// under the capture class that owns it, in row order. Where a row's own line was not in the
/// witness (it landed after the frame), the line driven here is modelled on the row's amount.
/// The <c>catchall</c> row is the contract's catchall proof: a real witness row nobody names,
/// driven the way the frame witness drives the door (witness, then a tick a second later),
/// books once as <c>catchall</c> with its witness context - the rule that retired the
/// chat-debounced catchall tracker and its block counter.
/// </summary>
public class CaptureReplayTests
{
  private sealed record WitnessRow(
    long Id, long Ts, long OldGil, long NewGil, long Delta, uint Territory, string Flags, string Addons, string LastLine)
  {
    internal WalletChange Change => new(Id, Ts, OldGil, NewGil, Delta, Territory, Flags, Addons, LastLine);

    /// <summary>The chat line without its "[57] " channel tag, as the listener's parsers see it.</summary>
    internal string Text => LastLine.Length > 0 && LastLine[0] == '[' ? LastLine[(LastLine.IndexOf(']') + 2)..] : LastLine;
  }

  /// <summary>One witness row and the chat that lands before or after its wallet change.</summary>
  private sealed record Step(WitnessRow Row, Action<ChatLineAdapterTests.Seam, long>? Before = null,
    Action<ChatLineAdapterTests.Seam, long>? After = null);

  private static readonly Dictionary<string, List<WitnessRow>> Rows = JsonSerializer.Deserialize<Dictionary<string, List<WitnessRow>>>(
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "seam3-witness-rows.json")),
    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;

  private static Step VendorLineFirst(WitnessRow row) => new(row, Before: (seam, ms) =>
  {
    Assert.True(VendorSaleLine.TryParse(row.Text, out var sale));
    Assert.Null(seam.Vendor.Offer(sale, 0, row.Text, "", false, row.Ts, ms));
  });

  private static Step TeleportLineFirst(WitnessRow row) => new(row, Before: (seam, ms) =>
    Assert.Null(seam.Teleport.Offer(TeleportLine.TryParse(row.Text)!.Value, row.Ts, ms)));

  private static Step TeleportLineAfter(WitnessRow row) => new(row, After: (seam, ms) =>
    Assert.NotNull(seam.Teleport.Offer(TeleportLine.TryParse($"You spent {-row.Delta:N0} gil.")!.Value, row.Ts, ms)));

  private static Step NpcLineAfter(WitnessRow row) => new(row, After: (seam, ms) =>
    Assert.NotNull(seam.Npc.Offer(NpcPurchaseLine.TryParse($"You purchase an apartment deed for {-row.Delta:N0} gil.")!.Value,
      0, "apartment deed", "", 1, false, row.Ts, ms)));

  private static Step FarePromptFirst(WitnessRow row) => new(row, Before: (seam, ms) =>
  {
    Assert.True(FarePrompt.TryParse($"Travel to Vylbrand for {-row.Delta:N0} gil?", out var fare));
    seam.Fare.Arm(fare, $"Travel to Vylbrand for {fare:N0} gil?", row.Territory, ms);
  });

  private static Step Unclaimed(WitnessRow row) => new(row);

  /// <summary>The replay loop with chat in it: line-first chat, the witness, line-after chat, then the catchall wait.</summary>
  private static (List<Booking> Booked, ArmedClaimTests.LogRecorder Log) Drive(IEnumerable<Step> steps)
  {
    var seam = new ChatLineAdapterTests.Seam();
    foreach (var step in steps)
    {
      var ms = step.Row.Ts * 1000;
      step.Before?.Invoke(seam, ms - 100);
      seam.Door.Witness(step.Row.Change, ms);
      step.After?.Invoke(seam, ms + 200);
      seam.Door.Tick(ms + 1_000);
    }
    return (seam.Sink.Rows, seam.Log);
  }

  [Fact]
  public void Vendor_sales_at_the_bell_book_as_vendor_sales_not_retainer_transfers()
  {
    var rows = Rows["vendor_at_bell"].OrderBy(r => r.Ts).ToList();
    Assert.All(rows, r => Assert.Contains("OccupiedSummoningBell", r.Flags));

    var (booked, log) = Drive(rows.Select(VendorLineFirst));

    Assert.Equal([GilSources.VendorSale, GilSources.VendorSale], booked.Select(b => b.Source));
    Assert.Equal([3_000L, 20_000], booked.Select(b => b.Amount));
    Assert.Equal([3, 4], booked.Select(b => b.Quantity));
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_teleport_whose_line_came_first_books_once_through_the_armed_claim()
  {
    var row = Assert.Single(Rows["teleport_line_before"]);

    var (booked, log) = Drive([TeleportLineFirst(row)]);

    var b = Assert.Single(booked);
    Assert.Equal((GilSources.Teleport, "spent", 1_016L), (b.Source, b.Direction, b.Amount));
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_teleport_whose_wallet_moved_first_books_once_through_the_door()
  {
    var row = Assert.Single(Rows["teleport_line_after"]);

    var (booked, log) = Drive([TeleportLineAfter(row)]);

    var b = Assert.Single(booked);
    Assert.Equal((GilSources.Teleport, "spent", 508L), (b.Source, b.Direction, b.Amount));
    Assert.Empty(log.Warnings);
  }

  [Fact]
  public void A_change_no_line_names_books_once_as_catchall()
  {
    var row = Assert.Single(Rows["catchall"]);

    var (booked, _) = Drive([Unclaimed(row)]);

    var b = Assert.Single(booked);
    Assert.Equal((GilSources.Catchall, "earned", 1_000L), (b.Source, b.Direction, b.Amount));
    Assert.Equal("chat [57] Thank you for the elixir! Take care, and good luck!; territory 1346; flags NormalConditions|BoundByDuty|BoundByDuty56", b.Context);
  }

  [Fact]
  public void The_mixed_list_books_one_row_per_witness_row_in_row_order()
  {
    var steps = new List<Step>();
    steps.AddRange(Rows["vendor_at_bell"].Select(VendorLineFirst));
    steps.AddRange(Rows["teleport_line_before"].Select(TeleportLineFirst));
    steps.AddRange(Rows["teleport_line_after"].Select(TeleportLineAfter));
    steps.AddRange(Rows["npc_purchase"].Select(NpcLineAfter));
    steps.AddRange(Rows["fare"].Select(FarePromptFirst));
    steps.AddRange(Rows["catchall"].Select(Unclaimed));
    var ordered = steps.OrderBy(s => s.Row.Ts).ToList();

    var (booked, log) = Drive(ordered);

    Assert.Equal(
      [GilSources.Fare, GilSources.NpcPurchase, GilSources.Catchall, GilSources.Teleport,
        GilSources.VendorSale, GilSources.VendorSale, GilSources.Teleport],
      booked.Select(b => b.Source));
    Assert.Equal(ordered.Select(s => Math.Abs(s.Row.Delta)), booked.Select(b => b.Amount));
    Assert.Equal(ordered.Select(s => s.Row.Ts), booked.Select(b => b.Timestamp));
    Assert.Empty(log.Warnings);
  }
}
