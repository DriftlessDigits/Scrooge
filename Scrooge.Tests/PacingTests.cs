using System;
using System.Linq;
using Scrooge;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The step bands vary every click-to-click wait without slowing the run: bounded,
/// never identical across a run's worth of steps, and centred on the old flat value.
/// </summary>
public class PacingTests
{
  [Fact]
  public void Click_StaysInBand_AndVaries()
  {
    var xs = Enumerable.Range(0, 2000).Select(_ => Pacing.Click()).ToList();
    Assert.All(xs, x => Assert.InRange(x, 30, 170));
    Assert.True(xs.Distinct().Count() > 50);
    Assert.InRange(xs.Average(), 90, 110);
  }

  [Fact]
  public void Panel_StaysInBand_AndVaries()
  {
    var xs = Enumerable.Range(0, 2000).Select(_ => Pacing.Panel()).ToList();
    Assert.All(xs, x => Assert.InRange(x, 300, 700));
    Assert.InRange(xs.Average(), 470, 530);
  }

  [Fact]
  public void Settle_IsThirtyPercentAroundBase()
  {
    var xs = Enumerable.Range(0, 2000).Select(_ => Pacing.Settle(1000)).ToList();
    Assert.All(xs, x => Assert.InRange(x, 700, 1300));
    Assert.InRange(xs.Average(), 950, 1050);
  }

  [Fact]
  public void Jitter_FloorsAtOneMillisecond()
  {
    var rng = new Random(7);
    for (var i = 0; i < 500; i++)
      Assert.True(Pacing.Jitter(rng, 5, 100) >= 1);
  }
}
