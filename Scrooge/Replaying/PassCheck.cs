#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// One recorded pricing pass, read back from its <c>pricing pass</c> record:
/// everything the pass decided on that no other door records - the sell panel's read,
/// the item as the decision received it, the hotkey's carried price, the board total, the Round.
/// Debug-only.
/// </summary>
internal sealed record RecordedPass(
  long Seq,
  RunMode? Mode,
  string RawName,
  string CleanName,
  PanelIdentity? Panel,
  int PanelAsk,
  PricingItem? Item,
  int? HotKeyPrice,
  int? BoardTotal,
  long RoundRunId)
{
  /// <summary>Reads a <c>pricing pass</c> record; any other record is refused.</summary>
  internal static RecordedPass Read(CapsuleRecord record)
  {
    if (record.Door != PricingRecorder.Door || record.Kind != PricingRecorder.PassKind)
      throw new ArgumentException($"record {record.Seq} is {record.Door} {record.Kind}, not a pricing pass", nameof(record));
    var p = record.Payload;
    var json = CapsuleWrites.Json;
    PricingItem? item = null;
    if (p.GetProperty("item") is { ValueKind: JsonValueKind.Object } recordedItem)
    {
      item = recordedItem.Deserialize<PricingItem>(json)!;
      // A get-only set: the serializer writes it but cannot read it back into the property.
      if (recordedItem.TryGetProperty("raisedFlagReasons", out var reasons))
        foreach (var reason in reasons.EnumerateArray()) item.RaisedFlagReasons.Add(reason.GetString()!);
    }
    return new RecordedPass(
      record.Seq,
      p.GetProperty("mode").Deserialize<RunMode?>(json),
      p.GetProperty("rawName").GetString()!,
      p.GetProperty("cleanName").GetString()!,
      p.GetProperty("panel").Deserialize<PanelIdentity?>(json),
      p.GetProperty("panelAsk").GetInt32(),
      item,
      p.GetProperty("hotKeyPrice").Deserialize<int?>(json),
      p.GetProperty("boardTotal").Deserialize<int?>(json),
      p.GetProperty("roundRunId").GetInt64());
  }
}

/// <summary>
/// A replayed pricing pass against what the Round did with its panel: the
/// ask the replayed decision would write and how it would close the panel, beside the Round's
/// own recorded acts after that pass - the ask it wrote and the close it made. Matched when
/// both agree; otherwise <see cref="Reason"/> says how they differ, in one sentence.
/// Debug-only.
/// </summary>
internal sealed record PassCheck(
  long Seq,
  string Item,
  int? DecidedAsk,
  PanelClose? DecidedClose,
  int? RoundAsk,
  bool? RoundConfirm,
  string? Reason)
{
  internal bool Matched => Reason is null && ReceiptReason is null;

  /// <summary>What the replay held when it decided (its board, the verdict's outcome word), for a pass that did not match.</summary>
  internal string? Detail { get; init; }

  /// <summary>How the receipt the replayed decision would write differs from the one the Round wrote; null when they agree.</summary>
  internal string? ReceiptReason { get; init; }

  /// <summary>
  /// Holds the replayed passes' receipts against the receipts the Round wrote (<paramref name="rows"/>,
  /// the book after, in write order), as the book holds them once every pass ending has run: a
  /// pass's receipt claims the first unclaimed row for the same item and quality written from the
  /// pass's moment on, under the same retainer (or any, for a row a later pass adopts). Each ending
  /// trues the receipt it holds up to the ask standing after it (<see cref="PassReceipt.Standing"/>,
  /// under the pass's retainer): its own new receipt, or the one it adopted (a cached post adopts
  /// recon's). A claimed row must then carry the outcome word, the price and the retainer that
  /// leaves. A receipt the Round never wrote, an adoption of a receipt no replayed pass wrote, and a
  /// row that ends otherwise all read as receipt differences on the pass that owns them; rows no
  /// pass claims come back in <paramref name="unclaimed"/>.
  /// </summary>
  internal static IReadOnlyList<PassCheck> AgainstReceipts(
    IReadOnlyList<PassReceipt> passes,
    IReadOnlyList<BookReceipt> rows,
    out IReadOnlyList<BookReceipt> unclaimed)
  {
    var adopted = passes.Where(p => p.AdoptedId is not null).Select(p => p.AdoptedId!.Value).ToHashSet();
    var owner = new int[rows.Count];
    Array.Fill(owner, -1);
    var expected = new (string Outcome, long? Price, string Retainer)[rows.Count];
    var reasons = new string?[passes.Count];

    for (var p = 0; p < passes.Count; p++)
    {
      if (passes[p].Receipt is not { } receipt) continue;
      var from = passes[p].UtcMs / 1000 - 1;
      var at = -1;
      for (var i = 0; i < rows.Count && at < 0; i++)
        if (owner[i] < 0 && rows[i].CreatedAt >= from && rows[i].ItemId == receipt.ItemId && rows[i].IsHq == receipt.IsHq
            && (rows[i].RetainerName == receipt.RetainerName || adopted.Contains(rows[i].Id)))
          at = i;
      if (at < 0)
      {
        reasons[p] = $"would write a {receipt.Outcome} receipt at {receipt.DecidedPrice:N0}; the Round wrote none";
        continue;
      }
      owner[at] = p;
      expected[at] = (receipt.Outcome, receipt.DecidedPrice, receipt.RetainerName);
      if (passes[p].Standing > 0) expected[at] = expected[at] with { Price = passes[p].Standing, Retainer = passes[p].Retainer };
    }

    // The adoptions, in pass order: an adopting pass's ending trues up the receipt it adopted.
    for (var p = 0; p < passes.Count; p++)
    {
      if (passes[p].AdoptedId is not { } id) continue;
      var at = -1;
      for (var i = 0; i < rows.Count && at < 0; i++)
        if (rows[i].Id == id) at = i;
      if (at < 0 || owner[at] < 0)
      {
        reasons[p] = $"adopts receipt {id}, which no replayed pass wrote";
        continue;
      }
      if (passes[p].Standing > 0) expected[at] = expected[at] with { Price = passes[p].Standing, Retainer = passes[p].Retainer };
    }

    for (var i = 0; i < rows.Count; i++)
    {
      if (owner[i] < 0) continue;
      var (outcome, price, retainer) = expected[i];
      var row = rows[i];
      if (row.Outcome != outcome || row.DecidedPrice != price || row.RetainerName != retainer)
        reasons[owner[i]] ??= $"its receipt would end as {outcome} at {price?.ToString("N0") ?? "no price"} under {retainer}; the Round's ended {row.Outcome} at {row.DecidedPrice?.ToString("N0") ?? "no price"} under {row.RetainerName} (receipt {row.Id})";
    }

    unclaimed = rows.Where((_, i) => owner[i] < 0).ToArray();
    var checks = new List<PassCheck>(passes.Count);
    for (var p = 0; p < passes.Count; p++)
      checks.Add(reasons[p] is null ? passes[p].Check : passes[p].Check with { ReceiptReason = reasons[p] });
    return checks;
  }

  /// <summary>
  /// Compares a pass's replayed decision (<paramref name="verdict"/>, or <paramref name="threw"/>
  /// when deciding threw) with <paramref name="roundActs"/>: the Round's recorded Actor records
  /// between this pass and the next one.
  /// </summary>
  internal static PassCheck Of(RecordedPass pass, PricingVerdict? verdict, Exception? threw, IReadOnlyList<CapsuleRecord> roundActs)
  {
    int? roundAsk = null;
    bool? roundConfirm = null;
    var roundThrew = false;
    foreach (var act in roundActs)
    {
      if (act.Door != RecordingActor.Door) continue;
      if (act.Kind == RecordingActor.WriteAskKind && roundAsk is null)
        roundAsk = act.Payload.GetProperty("price").GetInt32();
      else if (act.Kind == RecordingActor.ClosePanelKind && roundConfirm is null)
        roundConfirm = act.Payload.GetProperty("confirm").GetBoolean();
      else if (act.Kind == RecordingActor.CancelPanelAfterThrowKind)
        roundThrew = true;
    }

    var item = pass.Item is { } i ? $"{i.ItemName}{(i.IsHq ? " HQ" : "")} ({i.RetainerName})" : pass.CleanName;
    var decidedAsk = verdict?.Ask;
    var decidedClose = verdict?.Close;
    string? reason = null;
    if (threw is not null)
      reason = $"deciding threw: {threw.GetType().Name}: {threw.Message}";
    else if (roundThrew)
      reason = "the Round's pass threw and cancelled the panel, so it wrote nothing to compare";
    else if (decidedAsk != roundAsk)
      reason = $"decided {Ask(decidedAsk)}; the Round wrote {Ask(roundAsk)}";
    else if (roundConfirm is null)
      reason = "the Round recorded no panel close after this pass";
    else if ((decidedClose == PanelClose.Confirm) != roundConfirm)
      reason = $"decided to {Close(decidedClose == PanelClose.Confirm)} the panel; the Round chose to {Close(roundConfirm.Value)} it";
    return new PassCheck(pass.Seq, item, decidedAsk, decidedClose, roundAsk, roundConfirm, reason);
  }

  private static string Ask(int? ask) => ask is { } a ? $"the ask {a:N0}" : "no new ask";

  private static string Close(bool confirm) => confirm ? "confirm" : "cancel";
}

/// <summary>
/// A replayed pass, for the receipt check: its check, its moment, the receipt its verdict inserts
/// (null for none), the receipt it adopts (a cached post adopts recon's), and what its ending trues
/// the receipt it holds up to - the ask standing after it (0: no true-up) under its retainer. Debug-only.
/// </summary>
internal sealed record PassReceipt(PassCheck Check, long UtcMs, ReceiptWrite? Receipt, long? AdoptedId, long Standing, string Retainer);

/// <summary>A decision receipt the Round wrote, as the book after it holds it. Debug-only.</summary>
internal sealed record BookReceipt(long Id, long CreatedAt, uint ItemId, bool IsHq, string RetainerName, string Outcome, long? DecidedPrice);
#endif
