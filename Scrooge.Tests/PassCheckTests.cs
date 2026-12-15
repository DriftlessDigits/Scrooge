using Scrooge.Replaying;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The pricing check's receipt half (round capsule 8b): replayed passes held against the
/// receipts a Round's book holds after every pass ending ran, adoptions included.
/// </summary>
public sealed class PassCheckTests
{
  private const long T = 1_800_000_000;

  private static PassCheck Check(long seq) => new(seq, "item", 95, PanelClose.Confirm, 95, true, null);

  private static ReceiptWrite Receipt(uint item, string retainer, string outcome, long price)
    => new(item, false, retainer, null, default, outcome, "", price, "", [], []);

  [Fact]
  public void AnEndingTruesItsOwnReceiptUpToTheStandingAsk()
  {
    var passes = new[] { new PassReceipt(Check(1), T * 1000, Receipt(5057, "Seller", "Undercut", 100), null, 95, "Seller") };
    var rows = new[] { new BookReceipt(10, T, 5057, false, "Seller", "Undercut", 95) };

    var checks = PassCheck.AgainstReceipts(passes, rows, out var unclaimed);

    Assert.True(checks.Single().Matched);
    Assert.Empty(unclaimed);
  }

  [Fact]
  public void ACachedPostTruesUpTheReconReceiptItAdopted_UnderItsOwnRetainer()
  {
    // Recon inserts at the anchor under the retainer it borrowed a panel from, and books nothing;
    // the bell's cached post adopts that receipt and its ending trues it up to its own ask and retainer.
    var passes = new[]
    {
      new PassReceipt(Check(1), T * 1000, Receipt(5057, "Borrowed", "Undercut", 100), null, 0, "Borrowed"),
      new PassReceipt(Check(2), (T + 600) * 1000, null, 10, 98, "Bell"),
    };
    var ended = new[] { new BookReceipt(10, T, 5057, false, "Bell", "Undercut", 98) };

    Assert.All(PassCheck.AgainstReceipts(passes, ended, out var unclaimed), c => Assert.True(c.Matched));
    Assert.Empty(unclaimed);

    var otherwise = new[] { new BookReceipt(10, T, 5057, false, "Bell", "Undercut", 97) };
    var recon = PassCheck.AgainstReceipts(passes, otherwise, out _)[0];
    Assert.Equal(
      "its receipt would end as Undercut at 98 under Bell; the Round's ended Undercut at 97 under Bell (receipt 10)",
      recon.ReceiptReason);
  }

  [Fact]
  public void AReceiptTheRoundNeverWrote_AnAdoptionOfNone_AndARowNoPassWrites_AreAllNamed()
  {
    var passes = new[]
    {
      new PassReceipt(Check(1), T * 1000, Receipt(5057, "Seller", "Undercut", 100), null, 100, "Seller"),
      new PassReceipt(Check(2), T * 1000, null, 77, 90, "Bell"),
    };
    var rows = new[] { new BookReceipt(11, T, 9999, false, "Seller", "EmptyBoard", 50) };

    var checks = PassCheck.AgainstReceipts(passes, rows, out var unclaimed);

    Assert.Equal("would write a Undercut receipt at 100; the Round wrote none", checks[0].ReceiptReason);
    Assert.Equal("adopts receipt 77, which no replayed pass wrote", checks[1].ReceiptReason);
    Assert.Equal(11, unclaimed.Single().Id);
  }

  [Fact]
  public void APassIsHeldAgainstTheRoundsPanelActs()
  {
    var pass = new RecordedPass(28, RunMode.Pinch, "raw", "Brush", null, 0, null, null, null, 127);
    var noActs = Array.Empty<Recording.CapsuleRecord>();

    var check = PassCheck.Of(pass, verdict: null, threw: new InvalidOperationException("boom"), noActs);

    Assert.False(check.Matched);
    Assert.Equal("deciding threw: InvalidOperationException: boom", check.Reason);
  }
}
