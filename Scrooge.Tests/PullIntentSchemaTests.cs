using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using Scrooge.Board;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// V31: the pull-for-X ruling that survives the retainer->bag crossing (walk
/// ruling 2, 08-02). The receipts here are the lifecycle rules: intents are
/// banked on pull COMPLETION only, consumed one-shot by the bag scan, and a
/// re-stage overwrites - the newest verb is the standing answer.
/// </summary>
public class PullIntentSchemaTests
{
  private static SqliteConnection Open()
  {
    var conn = new SqliteConnection("Data Source=:memory:");
    conn.Open();
    Scrooge.PullIntentSchema.ApplyV31(conn);
    return conn;
  }

  [Fact]
  public void ApplyV31_IsIdempotent()
  {
    using var conn = Open();
    var ex = Record.Exception(() => Scrooge.PullIntentSchema.ApplyV31(conn));
    Assert.Null(ex);
  }

  [Fact]
  public void Upsert_KeysOnTheVariant_AndTheNewestVerbWins()
  {
    using var conn = Open();
    Exec(conn, "INSERT INTO pull_intents VALUES (100, 0, 'Melt', 1, NULL)");
    // A re-stage to Gc must overwrite AND re-open a consumed intent - the
    // player answered again, so the crossing is owed again.
    Exec(conn, "UPDATE pull_intents SET consumed_at = 5 WHERE item_id = 100");
    Exec(conn, @"INSERT INTO pull_intents (item_id, is_hq, destination, staged_at, consumed_at)
                 VALUES (100, 0, 'Gc', 9, NULL)
                 ON CONFLICT(item_id, is_hq) DO UPDATE SET
                   destination = 'Gc', staged_at = 9, consumed_at = NULL");

    using var read = new SqliteCommand(
      "SELECT destination, consumed_at FROM pull_intents WHERE item_id = 100", conn);
    using var reader = read.ExecuteReader();
    Assert.True(reader.Read());
    Assert.Equal("Gc", reader.GetString(0));
    Assert.True(reader.IsDBNull(1));
    Assert.False(reader.Read()); // one row per variant, never two
  }

  [Fact]
  public void TheTwoQualities_AreTwoIntents()
  {
    using var conn = Open();
    Exec(conn, "INSERT INTO pull_intents VALUES (100, 0, 'Melt', 1, NULL)");
    Exec(conn, "INSERT INTO pull_intents VALUES (100, 1, 'Gc', 1, NULL)");
    using var count = new SqliteCommand("SELECT COUNT(*) FROM pull_intents", conn);
    Assert.Equal(2L, count.ExecuteScalar());
  }

  [Fact]
  public void Upsert_And_GetOpen_RoundTripsOpenIntentsAndReopensConsumedRows()
  {
    using var conn = Open();
    Scrooge.PullIntentSchema.Upsert(conn, itemId: 100, isHq: false, destination: "Melt", now: 10);
    Scrooge.PullIntentSchema.Upsert(conn, itemId: 100, isHq: true, destination: "Gc", now: 11);

    var open = Scrooge.PullIntentSchema.GetOpen(conn);
    Assert.Equal(2, open.Count);
    Assert.Equal("Melt", open[(100u, false)]);
    Assert.Equal("Gc", open[(100u, true)]);

    Scrooge.PullIntentSchema.Consume(conn, itemId: 100, isHq: false, now: 12);
    Assert.Single(Scrooge.PullIntentSchema.GetOpen(conn));

    Scrooge.PullIntentSchema.Upsert(conn, itemId: 100, isHq: false, destination: "Gc", now: 15);
    var reopened = Scrooge.PullIntentSchema.GetOpen(conn);
    Assert.Equal(2, reopened.Count);
    Assert.Equal("Gc", reopened[(100u, false)]);
  }

  [Fact]
  public void Consume_RespectsExpectedDestinationFilter()
  {
    using var conn = Open();
    Scrooge.PullIntentSchema.Upsert(conn, itemId: 200, isHq: false, destination: "Gc", now: 10);

    Scrooge.PullIntentSchema.Consume(conn, itemId: 200, isHq: false, now: 20, expectedDestination: "Melt");
    var stillOpen = Scrooge.PullIntentSchema.GetOpen(conn);
    Assert.True(stillOpen.TryGetValue((200u, false), out var dest));
    Assert.Equal("Gc", dest);

    Scrooge.PullIntentSchema.Consume(conn, itemId: 200, isHq: false, now: 21, expectedDestination: "Gc");
    Assert.Empty(Scrooge.PullIntentSchema.GetOpen(conn));
  }

  [Theory]
  [InlineData("Melt", true, "Desynth")]
  [InlineData("Gc", true, "Gc")]
  [InlineData("Vendor", false, "List")]
  [InlineData("", false, "List")]
  [InlineData("melt", false, "List")]
  public void TryParseDestination_MapsMeltAndGcOnly(string destination, bool expectedOk, string expectedExitName)
  {
    var expectedExit = System.Enum.Parse<RoutingExit>(expectedExitName);
    var ok = Scrooge.PullIntentSchema.TryParseDestination(destination, out var exit);
    Assert.Equal(expectedOk, ok);
    Assert.Equal(expectedExit, exit);
  }

  [Fact]
  public void ApplyRowRouting_DuplicateUnstackedCopies_BothRouteToDesynthWhileIntentRemainsOpen()
  {
    using var conn = Open();
    Scrooge.PullIntentSchema.Upsert(conn, itemId: 500, isHq: false, destination: "Melt", now: 10);
    var openIntents = Scrooge.PullIntentSchema.GetOpen(conn);
    var priorOverrides = new Dictionary<string, RoutingExit>();
    var verdict = new RoutingVerdict(RoutingExit.List, "Market pays more");

    var copy1 = MakeRoutedItem(itemId: 500, isHq: false, slotIndex: 0, verdict, RoutingExit.List);
    var copy2 = MakeRoutedItem(itemId: 500, isHq: false, slotIndex: 1, verdict, RoutingExit.List);

    var applied1 = Scrooge.PullIntentSchema.ApplyRowRouting(
      copy1, RoutingExit.List, inScope: true, openIntents, priorOverrides, BoardKeys.Bag("Inventory1", 0, 500, false));
    var applied2 = Scrooge.PullIntentSchema.ApplyRowRouting(
      copy2, RoutingExit.List, inScope: true, openIntents, priorOverrides, BoardKeys.Bag("Inventory1", 1, 500, false));

    Assert.True(applied1);
    Assert.True(applied2);

    Assert.Equal(RoutingExit.Desynth, copy1.Pile);
    Assert.True(copy1.FromPullIntent);
    Assert.True(copy1.PlayerOverrode);

    Assert.Equal(RoutingExit.Desynth, copy2.Pile);
    Assert.True(copy2.FromPullIntent);
    Assert.True(copy2.PlayerOverrode);

    Assert.Single(openIntents);
    Assert.Equal("Melt", Scrooge.PullIntentSchema.GetOpen(conn)[(500u, false)]);
  }

  [Fact]
  public void ApplyRowRouting_RespectsPrePickMatchAndPriorReviewOverrideFallback()
  {
    var verdictDesynth = new RoutingVerdict(RoutingExit.Desynth, "Desynth wins");
    var matchingPrePick = MakeRoutedItem(itemId: 600, isHq: false, slotIndex: 0, verdictDesynth, RoutingExit.Desynth);
    var openIntents = new Dictionary<(uint ItemId, bool IsHq), string>
    {
      [(600u, false)] = "Melt",
    };

    var fromIntent = Scrooge.PullIntentSchema.ApplyRowRouting(
      matchingPrePick, RoutingExit.Desynth, inScope: true, openIntents,
      new Dictionary<string, RoutingExit>(), "bag:Inventory1:0:600:False");

    Assert.True(fromIntent);
    Assert.Equal(RoutingExit.Desynth, matchingPrePick.Pile);
    Assert.True(matchingPrePick.FromPullIntent);
    Assert.False(matchingPrePick.PlayerOverrode);

    var verdictList = new RoutingVerdict(RoutingExit.List, "List wins");
    var reviewRow = MakeRoutedItem(itemId: 601, isHq: false, slotIndex: 2, verdictList, RoutingExit.List);
    reviewRow.FromPullIntent = true;
    var priorOverrides = new Dictionary<string, RoutingExit>
    {
      ["bag:Inventory1:2:601:False"] = RoutingExit.Vendor,
    };

    var appliedPull = Scrooge.PullIntentSchema.ApplyRowRouting(
      reviewRow, RoutingExit.List, inScope: true, openIntents, priorOverrides, "bag:Inventory1:2:601:False");

    Assert.False(appliedPull);
    Assert.Equal(RoutingExit.Vendor, reviewRow.Pile);
    Assert.True(reviewRow.PlayerOverrode);
    Assert.False(reviewRow.FromPullIntent);
  }

  [Fact]
  public void ClearReviewOverrides_PreservesPullIntentsAcrossRefreshes_WhileResettingReviewOverrides()
  {
    using var conn = Open();
    Scrooge.PullIntentSchema.Upsert(conn, itemId: 700, isHq: false, destination: "Gc", now: 10);

    var verdictList = new RoutingVerdict(RoutingExit.List, "List wins");
    var rowKeyX = BoardKeys.Bag("Inventory1", 0, 700, false);
    var rowKeyY = BoardKeys.Bag("Inventory1", 1, 701, false);

    // First refresh
    var itemX = MakeRoutedItem(itemId: 700, isHq: false, slotIndex: 0, verdictList, RoutingExit.List);
    Scrooge.PullIntentSchema.ApplyRowRouting(
      itemX, RoutingExit.List, inScope: true, Scrooge.PullIntentSchema.GetOpen(conn),
      new Dictionary<string, RoutingExit>(), rowKeyX);

    // Second refresh (still open in SQLite; simulates reload / second board refresh)
    var itemXSecondRefresh = MakeRoutedItem(itemId: 700, isHq: false, slotIndex: 0, verdictList, RoutingExit.List);
    Scrooge.PullIntentSchema.ApplyRowRouting(
      itemXSecondRefresh, RoutingExit.List, inScope: true, Scrooge.PullIntentSchema.GetOpen(conn),
      new Dictionary<string, RoutingExit>(), rowKeyX);

    // Non-pull Review override
    var itemY = MakeRoutedItem(itemId: 701, isHq: false, slotIndex: 1, verdictList, RoutingExit.List);
    var reviewOverrides = new Dictionary<string, RoutingExit> { [rowKeyY] = RoutingExit.Vendor };
    Scrooge.PullIntentSchema.ApplyRowRouting(
      itemY, RoutingExit.List, inScope: true, Scrooge.PullIntentSchema.GetOpen(conn),
      reviewOverrides, rowKeyY);

    Assert.Equal(RoutingExit.Gc, itemXSecondRefresh.Pile);
    Assert.True(itemXSecondRefresh.FromPullIntent);
    Assert.Equal(RoutingExit.Vendor, itemY.Pile);
    Assert.False(itemY.FromPullIntent);
    Assert.True(itemY.PlayerOverrode);

    Scrooge.PullIntentSchema.ClearReviewOverrides([itemXSecondRefresh, itemY]);

    Assert.Equal(RoutingExit.Gc, itemXSecondRefresh.Pile);
    Assert.True(itemXSecondRefresh.FromPullIntent);
    Assert.True(itemXSecondRefresh.PlayerOverrode);

    Assert.Equal(RoutingExit.List, itemY.Pile);
    Assert.False(itemY.PlayerOverrode);
    Assert.False(itemY.FromPullIntent);

    // Melt execution never consumes a Gc intent; matching Gc execution closes it.
    Scrooge.PullIntentSchema.Consume(conn, itemId: 700, isHq: false, now: 30, expectedDestination: "Melt");
    Assert.Equal("Gc", Scrooge.PullIntentSchema.GetOpen(conn)[(700u, false)]);

    Scrooge.PullIntentSchema.Consume(conn, itemId: 700, isHq: false, now: 31, expectedDestination: "Gc");
    Assert.Empty(Scrooge.PullIntentSchema.GetOpen(conn));
  }

  [Fact]
  public void Consume_WithNullExpectedDestination_ClosesIntentOnExplicitReviewOverride()
  {
    using var conn = Open();
    Scrooge.PullIntentSchema.Upsert(conn, itemId: 702, isHq: true, destination: "Gc", now: 10);

    Scrooge.PullIntentSchema.Consume(conn, itemId: 702, isHq: true, now: 40, expectedDestination: null);
    Assert.Empty(Scrooge.PullIntentSchema.GetOpen(conn));
  }

  [Fact]
  public void ClearPullIntentFlag_ClearsSiblingCopies_SoClearReviewOverridesResetsThem()
  {
    var verdict = new RoutingVerdict(RoutingExit.List, "List wins", false);
    var copy1 = MakeRoutedItem(703, isHq: false, slotIndex: 0, verdict, RoutingExit.List);
    var copy2 = MakeRoutedItem(703, isHq: false, slotIndex: 1, verdict, RoutingExit.List);
    var open = new Dictionary<(uint, bool), string> { [(703u, false)] = "Melt" };
    var emptyOverrides = new Dictionary<string, RoutingExit>();

    Assert.True(Scrooge.PullIntentSchema.ApplyRowRouting(copy1, RoutingExit.List, true, open, emptyOverrides, "0:0"));
    Assert.True(Scrooge.PullIntentSchema.ApplyRowRouting(copy2, RoutingExit.List, true, open, emptyOverrides, "0:1"));

    // Overriding Copy 1 consumes the shared variant intent and clears FromPullIntent on both copies.
    Scrooge.PullIntentSchema.ClearPullIntentFlag([copy1, copy2], 703u, isHq: false);
    copy1.Pile = RoutingExit.Vendor;

    Assert.False(copy1.FromPullIntent);
    Assert.False(copy2.FromPullIntent);

    Scrooge.PullIntentSchema.ClearReviewOverrides([copy1, copy2]);
    Assert.Equal(RoutingExit.List, copy1.Pile);
    Assert.Equal(RoutingExit.List, copy2.Pile);
    Assert.False(copy1.PlayerOverrode);
    Assert.False(copy2.PlayerOverrode);
  }

  private static RoutedItem MakeRoutedItem(
    uint itemId, bool isHq, int slotIndex, RoutingVerdict verdict, RoutingExit pile) => new()
  {
    ItemId = itemId,
    Name = $"Item {itemId}",
    IsHq = isHq,
    Ilvl = 600,
    Quantity = 1,
    Container = 0,
    SlotIndex = slotIndex,
    Verdict = verdict,
    Pile = pile,
    Doors = ExitDoors.AllOpen,
  };

  private static void Exec(SqliteConnection conn, string sql)
  {
    using var cmd = new SqliteCommand(sql, conn);
    cmd.ExecuteNonQuery();
  }
}
