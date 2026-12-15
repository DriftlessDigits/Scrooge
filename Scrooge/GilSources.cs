using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge;

/// <summary>
/// Classification rules for <c>transactions</c> rows: gains and losses (Earned and Spent),
/// internal account moves (wallet &lt;-&gt; retainer transfers, booked for wallet audit
/// completeness but excluded from Earned/Spent), and phantom reads (kept in table but
/// excluded everywhere). FC chest deposits/withdrawals are treated as Spent/Earned because
/// the FC chest balance is not tracked in total worth. Pure and test-pinned.
/// </summary>
internal static class GilSources
{
  internal const string RetainerSale = "retainer_sale";
  internal const string VendorSale = "vendor_sale";
  internal const string NpcPurchase = "npc_purchase";
  internal const string MbPurchase = "mb_purchase";
  internal const string DutyReward = "duty_reward";
  internal const string QuestReward = "quest_reward";
  internal const string FateReward = "fate_reward";
  internal const string CustomDelivery = "custom_delivery";
  internal const string WondrousTails = "wondrous_tails";
  /// <summary>A Challenge Log entry's gil reward, booked on the game's completion line for the entry.</summary>
  internal const string ChallengeLog = "challenge_log";
  internal const string Teleport = "teleport";
  internal const string Fare = "fare";
  internal const string Repair = "repair";
  internal const string Housing = "housing";
  internal const string RetainerTransfer = "retainer_transfer";
  /// <summary>Fallback class for an unclaimed wallet change queued for later attribution.</summary>
  internal const string Catchall = "catchall";
  internal const string FcChest = "fc_chest";
  /// <summary>A row that was never gil moving: a zero read of the wallet diffed as a delta (V54). Kept, never counted.</summary>
  internal const string PhantomRead = "phantom_read";
  /// <summary>Unnamed history written before the V52 witness column (V55). On the books, off the queue.</summary>
  internal const string CatchallLegacy = "catchall_legacy";
  /// <summary>
  /// NPC buyback: labelled for display only, NOT in <see cref="Known"/> (no writer books it;
  /// the label remains so any legacy row remains readable).
  /// </summary>
  internal const string NpcBuyback = "npc_buyback";

  /// <summary>
  /// THE ONE TABLE of every source class a writer can produce, each with its on-screen name, in
  /// the order the coverage line reads them: gains and losses first, then the moves, then the
  /// net. <see cref="Known"/> and <see cref="Label"/> both read it, so a class cannot enter the
  /// registry without a name, and the window never spells its own.
  /// </summary>
  private static readonly (string Source, string Label)[] Classes =
  [
    (RetainerSale, "Retainer Sale"),
    (VendorSale, "Vendor Sale"),
    (NpcPurchase, "NPC Purchase"),
    (MbPurchase, "MB Purchase"),
    (DutyReward, "Duty Reward"),
    (QuestReward, "Quest Reward"),
    (FateReward, "FATE Reward"),
    (CustomDelivery, "Custom Delivery"),
    (WondrousTails, "Wondrous Tails"),
    (ChallengeLog, "Challenge Log"),
    (Teleport, "Teleport"),
    (Fare, "Transport Fare"),
    (Repair, "Repair"),
    (Housing, "Housing"),
    (RetainerTransfer, "Retainer Transfer"),
    (FcChest, "FC Chest"),
    (Catchall, "Unnamed"),
    (CatchallLegacy, "Unnamed (pre-witness)"),
    (PhantomRead, "Phantom Read"),
  ];

  /// <summary>The one labelled class outside the table: <see cref="NpcBuyback"/>, named so an old row still reads, never in <see cref="Known"/>.</summary>
  private static readonly (string Source, string Label) DisplayOnly = (NpcBuyback, "NPC Buyback");

  /// <summary>
  /// THE REGISTRY of every source class a writer can produce, in the order the
  /// coverage line reads them - the table's classes, in its order. A writer that books a
  /// source not listed here shows up on the sitrep with a question mark - the list is the
  /// contract, the code is checked against it.
  /// </summary>
  internal static readonly IReadOnlyList<string> Known = Array.ConvertAll(Classes, c => c.Source);

  /// <summary>Every label by its class: the table plus the display-only entry, built once from them.</summary>
  private static readonly Dictionary<string, string> LabelOf =
    Classes.Append(DisplayOnly).ToDictionary(c => c.Source, c => c.Label);

  /// <summary>The on-screen name of a source class; a class with no label shows its stored string.</summary>
  internal static string Label(string source) => LabelOf.TryGetValue(source, out var label) ? label : source;

  private static readonly HashSet<string> Moves = [RetainerTransfer];

  internal static bool IsMove(string source) => Moves.Contains(source);
  internal static bool IsPhantom(string source) => source == PhantomRead;

  internal readonly record struct Split(
    List<(string Direction, string Source, long Total, int Count)> Earned,
    List<(string Direction, string Source, long Total, int Count)> Spent);

  /// <summary>Earned and Spent keep only gains and losses; moves and phantom reads are left out.</summary>
  internal static Split SplitRows(IEnumerable<(string Direction, string Source, long Total, int Count)> rows)
  {
    var list = rows.ToList();
    bool onBook((string Direction, string Source, long Total, int Count) r) => !IsMove(r.Source) && !IsPhantom(r.Source);
    return new Split(
      list.Where(r => r.Direction == "earned" && onBook(r)).ToList(),
      list.Where(r => r.Direction == "spent" && onBook(r)).ToList());
  }
}
