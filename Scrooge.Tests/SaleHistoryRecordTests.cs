using Scrooge.Recording;
using Scrooge.Replaying;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The retainers' sale history in the capsule (the Draw and Drive chart's ticket 2): the recorder
/// writes each hand-off whole with its retainer, a replay reads it back exactly as written, and the
/// replay's lines (the decision log's, and the findings' one about the capsule) are literals.
/// </summary>
public sealed class SaleHistoryRecordTests : IDisposable
{
  private readonly TestCapsule _capsule = new();

  public void Dispose() => _capsule.Dispose();

  /// <summary>Two sales off one retainer's history: two HQ ingots in one stack, and an ore stack from a mannequin.</summary>
  private static List<SaleHistoryEntry> Sales() =>
  [
    new(5057, true, 2, 2_198, 1_794_160_949, "Rich Buyer", false),
    new(5114, false, 99, 3_960, 1_794_160_000, "Ore Buyer", true),
  ];

  private List<CapsuleRecord> Records() => _capsule.Records(SaleHistoryRecorder.Door);

  [Fact]
  public void AHandOff_IsRecordedWhole_WithItsRetainer()
  {
    var recorder = new SaleHistoryRecorder(_capsule.Slot);
    _capsule.Begin(42);

    recorder.Handed("Retainer A", Sales());

    var record = Assert.Single(Records());
    Assert.Equal(SaleHistoryRecorder.SaleHistoryKind, record.Kind);
    Assert.Equal(
      "{\"retainer\":\"Retainer A\",\"sales\":["
      + "{\"itemId\":5057,\"isHq\":true,\"quantity\":2,\"totalGil\":2198,\"soldAt\":1794160949,\"buyer\":\"Rich Buyer\",\"mannequin\":false},"
      + "{\"itemId\":5114,\"isHq\":false,\"quantity\":99,\"totalGil\":3960,\"soldAt\":1794160000,\"buyer\":\"Ore Buyer\",\"mannequin\":true}]}",
      record.Payload.GetRawText());
    Assert.Empty(_capsule.Errors);
  }

  [Fact]
  public void EveryHandOff_Records_TheSameOneTwiceIncluded()
  {
    // Each hand-off is processed again live, so a replay must hand each one back: not change-only.
    var recorder = new SaleHistoryRecorder(_capsule.Slot);
    _capsule.Begin(42);

    recorder.Handed("Retainer A", Sales());
    recorder.Handed("Retainer A", Sales());
    recorder.Handed("", Sales());

    Assert.Equal(["Retainer A", "Retainer A", ""], Records().Select(r => r.Payload.GetProperty("retainer").GetString()));
  }

  [Fact]
  public void Off_WritesNothing()
  {
    var sink = new RecordingDoorsTests.SpySink { Open = false };

    new SaleHistoryRecorder(sink).Handed("Retainer A", Sales());

    Assert.Equal((0, 0), (sink.Appends, sink.GenerationReads));
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void AThrowingSink_NeverThrowsIntoTheHook(bool faultPathThrowsToo)
  {
    var sink = new RecordingDoorsTests.ThrowingSink(faultPathThrowsToo);

    var thrown = Record.Exception(() => new SaleHistoryRecorder(sink).Handed("Retainer A", Sales()));

    Assert.Null(thrown);
    Assert.Equal(["retainer/sale-history"], sink.Faults);
  }

  [Fact]
  public void ARecordedHandOff_ReadsBack_AsItWasHanded()
  {
    var recorder = new SaleHistoryRecorder(_capsule.Slot);
    _capsule.Begin(42);
    recorder.Handed("Retainer A", Sales());

    var handOff = ReplaySaleHistory.Read(Assert.Single(Records()));

    Assert.Equal("Retainer A", handOff.Retainer);
    Assert.Equal(Sales(), handOff.Sales);
  }

  [Fact]
  public void TheDecisionLine_NamesTheRetainer_AndCountsTheSales()
  {
    Assert.Equal("sale history: Retainer A, 2 sales handed over",
      ReplaySaleHistory.Said(new SaleHistoryRecorder.HandOff("Retainer A", Sales())));
    Assert.Equal("sale history: no retainer named, 1 sale handed over",
      ReplaySaleHistory.Said(new SaleHistoryRecorder.HandOff("", [Sales()[0]])));
  }

  [Fact]
  public void ACapsuleWithNoHandOff_IsSaidOnce_AsTheFactAlone()
  {
    _capsule.Begin(42);
    _capsule.Slot.End();

    Assert.Equal(
      "[Replay] this capsule holds no retainer/sale-history record (recorded before that record existed, or the Round opened no retainer's sale history): last-sale prices stay as the Round's book began",
      ReplaySaleHistory.Line(_capsule.All()));
  }

  [Fact]
  public void ACapsuleWithHandOffs_CountsThem_AndNamesTheSitTimeTheyCannotCarry()
  {
    var recorder = new SaleHistoryRecorder(_capsule.Slot);
    _capsule.Begin(42);
    recorder.Handed("Retainer A", Sales());
    recorder.Handed("Retainer B", Sales());
    _capsule.Slot.End();

    Assert.Equal(
      "[Replay] this capsule holds 2 retainer/sale-history records, handed to the sale history's processing at their places; a sale they book keeps the item's earlier sit time (the replay runs no listing snapshot)",
      ReplaySaleHistory.Line(_capsule.All()));
  }
}
