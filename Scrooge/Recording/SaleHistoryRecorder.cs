using System.Collections.Generic;

namespace Scrooge.Recording;

/// <summary>
/// THE RETAINERS' SALE HISTORY, RECORDED: what the game handed Scrooge when a retainer's
/// Sale History opened - door <c>retainer</c>, kind <c>sale-history</c>, payload
/// <c>{retainer, sales}</c>, each sale a <see cref="SaleHistoryEntry"/>
/// (<c>{itemId, isHq, quantity, totalGil, soldAt, buyer, mannequin}</c>) and the retainer as the
/// hook resolved it ("" when it could resolve none). The hand-off comes through a hook on a game
/// function, not a door, so the hook hands it here before the sale history is processed: a
/// processing that throws still leaves its input, as a pricing pass does.
///
/// <para><b>Every hand-off records</b>, not only changes: each one is processed again (the book
/// dedupes the sales it already holds), so a replay must hand each one back at its place. In a
/// Round the pinch opens each retainer's Sale History after that retainer's passes and rider.</para>
///
/// <para>With no capsule open it is one check and nothing is built; a fault while recording goes
/// to the capsule's fault path (<see cref="CapsuleWrites"/>), never to the hook. Live it is
/// <c>Plugin.SaleHistoryRecorder</c>, over <c>Plugin.Recorder</c>. Dalamud-free and linked into
/// the tests.</para>
/// </summary>
internal sealed class SaleHistoryRecorder
{
  /// <summary>The door a retainer's hand-offs come through.</summary>
  internal const string Door = "retainer";

  /// <summary>One retainer's sale history as the game handed it over: <c>{retainer, sales}</c>.</summary>
  internal const string SaleHistoryKind = "sale-history";

  /// <summary>The record's name as a replay's lines say it.</summary>
  internal const string Label = Door + "/" + SaleHistoryKind;

  private readonly ICapsuleSink _sink;

  /// <summary>A recorder writing into whatever capsule <paramref name="sink"/> holds open.</summary>
  /// <exception cref="System.ArgumentNullException">No sink (see <see cref="CapsuleWrites.Require"/>).</exception>
  internal SaleHistoryRecorder(ICapsuleSink sink) => _sink = CapsuleWrites.Require(sink, nameof(SaleHistoryRecorder));

  /// <summary>
  /// The game handed over <paramref name="sales"/> from <paramref name="retainer"/>'s sale
  /// history. Recorded when a capsule is open. Never throws.
  /// </summary>
  internal void Handed(string retainer, IReadOnlyList<SaleHistoryEntry> sales)
  {
    if (!CapsuleWrites.IsOpen(_sink)) return;
    CapsuleWrites.Write(_sink, Door, SaleHistoryKind, () => new HandOff(retainer, sales));
  }

  /// <summary>One hand-off, as the stream holds it.</summary>
  /// <param name="Retainer">The retainer whose sale history the game handed over, as the hook resolved it.</param>
  /// <param name="Sales">The sales, in the order the game handed them over.</param>
  internal sealed record HandOff(string Retainer, IReadOnlyList<SaleHistoryEntry> Sales);
}
