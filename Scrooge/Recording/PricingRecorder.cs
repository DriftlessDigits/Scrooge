using System;

namespace Scrooge.Recording;

/// <summary>
/// THE PRICING DECISION'S DOOR: every pricing pass decides through here.
/// While a capsule is open it records the snapshot the pass decides on - door <c>pricing</c>,
/// kind <c>pass</c> - then decides it with <see cref="PricingPass.Decide"/> and hands the verdict
/// back unchanged. A replay never runs an executor, but the decision an executor calls must
/// replay, and its inputs are live-only window reads (the sell panel's name and asking price,
/// the retainer, the sell-list row) no other door records.
///
/// <para><b>The payload</b>: <c>{mode, rawName, cleanName, panel, panelAsk, item, hotKeyPrice,
/// boardTotal, roundRunId}</c> - <c>mode</c> by name, <c>panel</c> <c>{itemId, isHq}</c> or null,
/// <c>item</c> the snapshot's detached <see cref="PricingItem"/> whole (plain data throughout:
/// its banked Look, lane decision and evidence are records of values), null on the runless
/// hotkey door. Not recorded here: the settings and the ban list (they ride <c>settings.json</c>
/// and the <c>settings</c> records), the clock (every envelope carries both its readings), and
/// the reads (their sources record at their own doors - the board feed, the network, the dice;
/// the tape and the player's own last sale read the book).</para>
///
/// <para><b>Recorded before deciding</b>, so a decision that throws still leaves its input.
/// With no capsule open it is one check and the decision runs; a sink that throws or a payload
/// that will not serialize goes to the capsule's fault path (<see cref="CapsuleWrites"/>), and
/// the decision still runs on the same snapshot. Live it is <c>Plugin.PricingRecorder</c>, over
/// <c>Plugin.Recorder</c>. Dalamud-free and linked into the tests.</para>
/// </summary>
internal sealed class PricingRecorder
{
  /// <summary>The door the pricing decision's records come through.</summary>
  internal const string Door = "pricing";

  /// <summary>One pass's snapshot, recorded before it is decided.</summary>
  internal const string PassKind = "pass";

  private readonly ICapsuleSink _sink;

  /// <summary>A door recording into whatever capsule <paramref name="sink"/> holds open.</summary>
  /// <exception cref="ArgumentNullException">No sink (see <see cref="CapsuleWrites.Require"/>).</exception>
  internal PricingRecorder(ICapsuleSink sink) => _sink = CapsuleWrites.Require(sink, nameof(PricingRecorder));

  /// <summary>
  /// Records <paramref name="snapshot"/> when a capsule is open, then decides it and answers
  /// <see cref="PricingPass.Decide"/>'s verdict unchanged. Recording never throws into the pass;
  /// the decision's own exceptions reach the caller as they always did.
  /// </summary>
  internal PricingVerdict Decide(PricingSnapshot snapshot)
  {
    if (CapsuleWrites.IsOpen(_sink)) CapsuleWrites.Write(_sink, Door, PassKind, () => Payload(snapshot));
    return PricingPass.Decide(snapshot);
  }

  /// <summary>The snapshot as the stream holds it (see the class summary for what is left out, and why).</summary>
  private static object Payload(PricingSnapshot snapshot) => new
  {
    mode = snapshot.Mode,
    rawName = snapshot.RawName,
    cleanName = snapshot.CleanName,
    panel = snapshot.Panel,
    panelAsk = snapshot.PanelAsk,
    item = snapshot.Item,
    hotKeyPrice = snapshot.HotKeyPrice,
    boardTotal = snapshot.BoardTotal,
    roundRunId = snapshot.RoundRunId,
  };
}
