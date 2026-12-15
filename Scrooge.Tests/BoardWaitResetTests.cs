using System;
using Scrooge;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// A reused PricingItem must start every board read from "never asked" - a deadline
/// left over from an earlier read made the standing reprice double-click the board
/// (2026-10-17).
/// </summary>
public class BoardWaitResetTests
{
  [Fact]
  public void ResetBoardWait_ClearsEveryAwaitField()
  {
    var item = new PricingItem
    {
      MbAwaitDeadline = new DateTime(2026, 10, 17, 8, 16, 50),
      MbDepthAtArm = 10,
      MbAttempts = 2,
      MbTimedOut = true,
    };

    item.ResetBoardWait();

    Assert.Equal(DateTime.MinValue, item.MbAwaitDeadline);
    Assert.Equal(-1, item.MbDepthAtArm);
    Assert.Equal(0, item.MbAttempts);
    Assert.False(item.MbTimedOut);
  }
}
