using System;
using System.Collections.Generic;

namespace Scrooge.Recording;

/// <summary>
/// THE PINCH'S SELL LIST, RECORDED: what the listing snapshot
/// (<c>GilTracker.SnapshotListings</c>, once per retainer after the sell list opens) read off
/// the open retainer's sell list - door <c>window</c>, kind <c>sell-list</c>, payload
/// <c>{retainer, rows}</c>, each row a <see cref="SellListEntry"/> raw as the window shows it:
/// <c>{iconId, rawName, quantity, priceText, slotIndex}</c>. The sell list is a live-only window
/// read, not on the Viewer (a replay never runs an executor), so the pinch hands its read here.
///
/// <para><b>Only changes</b>, through one <see cref="AnswerWatch{T}"/> like a Viewer domain: the
/// same rows for the same retainer read again record nothing; a changed list, or another
/// retainer, records; a new capsule (its generation moves) records its first read again. A null
/// read (the list not open and ready) records nothing.</para>
///
/// <para>With no capsule open it is one check and nothing is built; a fault while recording goes
/// to the capsule's fault path (<see cref="CapsuleWrites"/>), never to the pinch. Live it is
/// <c>Plugin.SellListRecorder</c>, over <c>Plugin.Recorder</c>. Dalamud-free and linked into the
/// tests.</para>
/// </summary>
internal sealed class SellListRecorder
{
  /// <summary>The door the live-only window reads' records come through.</summary>
  internal const string Door = "window";

  /// <summary>One retainer's sell list as the pinch's listing snapshot read it: <c>{retainer, rows}</c>.</summary>
  internal const string SellListKind = "sell-list";

  private readonly ICapsuleSink _sink;
  private readonly AnswerWatch<SellListRead> _watch = AnswerWatch<SellListRead>.ByContent(Door, SellListKind);

  /// <summary>A recorder writing into whatever capsule <paramref name="sink"/> holds open.</summary>
  /// <exception cref="ArgumentNullException">No sink (see <see cref="CapsuleWrites.Require"/>).</exception>
  internal SellListRecorder(ICapsuleSink sink) => _sink = CapsuleWrites.Require(sink, nameof(SellListRecorder));

  /// <summary>
  /// The listing snapshot read <paramref name="rows"/> off <paramref name="retainer"/>'s sell list
  /// (null: the list was not open and ready). Recorded when a capsule is open and the read
  /// changed. Never throws.
  /// </summary>
  internal void Seen(string retainer, IReadOnlyList<SellListEntry>? rows)
  {
    if (rows is null || !CapsuleWrites.IsOpen(_sink)) return;
    _watch.Seen(new SellListRead(retainer, rows), _sink);
  }

  /// <summary>One sell-list read, as the stream holds it.</summary>
  /// <param name="Retainer">The retainer whose sell list was open.</param>
  /// <param name="Rows">Its rows, raw and in display order.</param>
  private sealed record SellListRead(string Retainer, IReadOnlyList<SellListEntry> Rows);
}
