using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// The Actor's Round window listeners, one copy each (round capsule slice 6a, ruling 10):
/// pinned through the book that says when a listener goes on and off. Each test plays the
/// executors' own sequence - the roster hop, a run start, a queue gone idle - and reads
/// only the on/off answers, which LiveActor turns into Dalamud's register and unregister.
/// </summary>
public class ListenerHoldsTests
{
  [Fact]
  public void ARepeatHold_NeverSwitchesTheListenerOnTwice()
  {
    var holds = new ListenerHolds();

    Assert.True(holds.Hold("pinch host", () => true));
    // Dalamud keeps a second entry for a repeat register (AddonLifecycle 15.0.3.9), so
    // the book is what stops a doubled click: a second hold by the same queue is no "on".
    Assert.False(holds.Hold("pinch host", () => true));
    Assert.True(holds.IsHeld);
  }

  [Fact]
  public void TheRosterHopThenTheRunStart_IsOffThenOnAgain_OneCopyAtATime()
  {
    var holds = new ListenerHolds();
    var switches = new List<string>();

    // The hop switches the skip on, offs on arrival, and the run start ons it again
    // (RetainerSellNav.EnqueueToSellView, then StartReconRunCore / StartHawkRunCore).
    if (holds.Hold("pinch host", () => true)) switches.Add("on");
    if (holds.Release("pinch host")) switches.Add("off");
    if (holds.Hold("pinch host", () => true)) switches.Add("on");
    // The run's close-up offs it once, at the end.
    if (holds.Release("pinch host")) switches.Add("off");

    Assert.Equal(["on", "off", "on", "off"], switches);
    Assert.False(holds.IsHeld);
  }

  [Fact]
  public void TwoQueuesHoldingIt_StayOnUntilTheLastLetsGo()
  {
    var holds = new ListenerHolds();

    Assert.True(holds.Hold("pinch host", () => true));
    Assert.False(holds.Hold("standing", () => true));

    Assert.False(holds.Release("pinch host"));
    Assert.True(holds.IsHeld);
    Assert.Equal("standing", holds.Names);

    Assert.True(holds.Release("standing"));
    Assert.False(holds.IsHeld);
  }

  [Fact]
  public void ReleasingANameThatHoldsNothing_ChangesNothing()
  {
    var holds = new ListenerHolds();
    Assert.False(holds.Release("standing"));

    holds.Hold("pinch host", () => true);
    Assert.False(holds.Release("standing"));
    Assert.True(holds.IsHeld);
  }

  [Fact]
  public void AQueueGoneIdle_LapsesAtTheNextGreeting_AndTheLastLapseSwitchesOff()
  {
    var holds = new ListenerHolds();
    var pinchBusy = true;
    var standingBusy = true;
    holds.Hold("pinch host", () => pinchBusy);
    holds.Hold("standing", () => standingBusy);

    // Nothing idle: nothing lapses, still on.
    Assert.False(holds.ReleaseIdle());
    Assert.Equal("pinch host/standing", holds.Names);

    // The pinch host's queue drained without saying stop: its hold lapses, the other stays.
    pinchBusy = false;
    Assert.False(holds.ReleaseIdle());
    Assert.Equal("standing", holds.Names);

    // The last one goes idle: that lapse is the "off".
    standingBusy = false;
    Assert.True(holds.ReleaseIdle());
    Assert.False(holds.IsHeld);
  }

  [Fact]
  public void AHoldWithoutAProbe_NeverLapses()
  {
    // The vendor-dismiss confirm is held by a log tag with no queue behind it.
    var holds = new ListenerHolds();
    holds.Hold("HawkRun", null);

    Assert.False(holds.ReleaseIdle());
    Assert.True(holds.IsHeld);
    Assert.True(holds.Release("HawkRun"));
  }
}
