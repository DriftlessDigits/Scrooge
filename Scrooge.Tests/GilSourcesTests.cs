using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scrooge.Tests;

/// <summary>Moves are account changes, not gains or losses (ruled 2026-09-05); the FC chest is spending and earning (re-cut 2026-11-01).</summary>
public class GilSourcesTests
{
  [Theory]
  [InlineData("retainer_transfer", true)]
  [InlineData("fc_chest", false)]   // a deposit leaves the tracked total (re-cut 2026-11-01)
  [InlineData("retainer_sale", false)]
  [InlineData("catchall", false)]
  [InlineData("teleport", false)]
  public void Only_transfers_are_moves(string source, bool isMove)
  {
    Assert.Equal(isMove, GilSources.IsMove(source));
  }

  [Fact]
  public void Moves_leave_both_totals_and_the_fc_chest_is_spent_and_earned()
  {
    var rows = new List<(string, string, long, int)>
    {
      ("earned", "retainer_sale", 1_000, 3),
      ("earned", "retainer_transfer", 13_440_176, 1),
      ("spent", "retainer_transfer", 13_440_176, 1),
      ("spent", "teleport", 752, 2),
      ("spent", "fc_chest", 500_000, 1),
      ("earned", "fc_chest", 100, 1),
      ("spent", "phantom_read", 13_374_460, 1),
    };

    var split = GilSources.SplitRows(rows);

    Assert.Equal(["retainer_sale", "fc_chest"], split.Earned.Select(e => e.Source));
    Assert.Equal(["teleport", "fc_chest"], split.Spent.Select(s => s.Source));
    Assert.DoesNotContain(split.Earned.Concat(split.Spent), r => r.Source == "retainer_transfer" || r.Source == "phantom_read");
  }

  [Fact]
  public void Known_keeps_its_order_and_its_stored_strings()
  {
    Assert.Equal(
      ["retainer_sale", "vendor_sale", "npc_purchase", "mb_purchase",
        "duty_reward", "quest_reward", "fate_reward", "custom_delivery", "wondrous_tails", "challenge_log",
        "teleport", "fare", "repair", "housing",
        "retainer_transfer", "fc_chest",
        "catchall", "catchall_legacy", "phantom_read"],
      GilSources.Known);
  }

  [Fact]
  public void Every_known_source_reads_a_name_of_its_own()
  {
    // Each class and its label are one table entry; a label that fell back to the stored string means an entry lost its name.
    Assert.All(GilSources.Known, s => Assert.NotEqual(s, GilSources.Label(s)));
    Assert.Equal(GilSources.Known.Count, GilSources.Known.Select(GilSources.Label).Distinct().Count());
  }

  [Fact]
  public void Npc_buyback_is_labelled_and_outside_known()
  {
    Assert.DoesNotContain(GilSources.NpcBuyback, GilSources.Known);
    Assert.Equal("NPC Buyback", GilSources.Label(GilSources.NpcBuyback));
  }

  [Theory]
  [InlineData("retainer_sale", "Retainer Sale")]
  [InlineData("fare", "Transport Fare")]
  [InlineData("fc_chest", "FC Chest")]
  [InlineData("catchall_legacy", "Unnamed (pre-witness)")]
  [InlineData("phantom_read", "Phantom Read")]
  [InlineData("housing", "Housing")]
  public void A_source_reads_its_label(string source, string label)
  {
    Assert.Equal(label, GilSources.Label(source));
  }

  [Fact]
  public void An_unknown_source_falls_back_to_its_stored_string()
  {
    Assert.Equal("some_new_class", GilSources.Label("some_new_class"));
  }
}
