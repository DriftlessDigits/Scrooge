using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Scrooge.Board;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// Worked exclusions for <see cref="RoundScope"/>: variant-keyed skips exclude
/// bag items across both bag routing and listable inventory scans (all four exits,
/// zero board Looks), while pull intents stay included, skips survive pause+reload,
/// and clearing resets scope for the next Round.
/// </summary>
public sealed class RoundScopeTests
{
  private const uint MothPupaId = 5511u;
  private const uint BronzeHaubergeonId = 3200u;

  [Fact]
  public void SkippingMothPupaNq_LeavesHqInScope_AndFiltersBothBagRoutingAndListableScansAcrossAllExits()
  {
    var scope = new RoundScope();
    scope.Skip(MothPupaId, isHq: false);

    Assert.True(scope.IsSkipped(MothPupaId, isHq: false));
    Assert.False(scope.IsIncluded(MothPupaId, isHq: false));
    Assert.True(scope.IsIncluded(MothPupaId, isHq: true));

    // Confirm Moth Pupa NQ is excluded before entering bag routing or listable scans.
    var slots = new[]
    {
      new BagSlot(0, 0, MothPupaId, 12, false, 0, false),
      new BagSlot(0, 1, MothPupaId, 3, true, 0, false),
      new BagSlot(0, 2, BronzeHaubergeonId, 1, false, 0, false),
    };
    var game = new FakeGame { Bag = new BagState(0b1111u, slots) };

    var bagBatch = BagRouting.Variants(
      game,
      id => id == MothPupaId ? new ItemShape(false, true) : new ItemShape(true, true),
      scope);

    Assert.NotNull(bagBatch);
    Assert.Equal(
      new[] { (MothPupaId, true), (BronzeHaubergeonId, false) },
      bagBatch!.Routable.Select(r => (r.Slot.ItemId, r.Slot.IsHq)).ToArray());

    // Listable scan / Recon work set excludes Moth Pupa (NQ) -> zero board Looks spent on it.
    var listableFiltered = RoundScope.FilterSlots(slots, s => s.ItemId, s => s.IsHq, scope);
    var reconWork = ReconFreshness.WorkSet(
      listableFiltered,
      s => (s.ItemId, s.IsHq),
      new Dictionary<(uint, bool), long>(),
      nowUnix: 1_800_000_000,
      freshHours: 24);
    Assert.DoesNotContain(reconWork, w => w.ItemId == MothPupaId && !w.IsHq);
    Assert.Contains(reconWork, w => w.ItemId == MothPupaId && w.IsHq);

    // Confirm all 4 exit shapes (List, Desynth, GC, Vendor) produce zero entries once filtered by RoundScope.
    var batch = T.Batch(sealRate: 25);
    var allFourExitCandidates = new[]
    {
      (MothPupaId, false, T.Gear(write: T.Write(5_000, sales: 5))),
      (MothPupaId, false, T.Gear(melt: 5_000)),
      (MothPupaId, false, T.Gear(seals: 400)),
      (MothPupaId, false, T.Gear(vendor: 5_000)),
    };
    var routedExits = RoundScope.FilterSlots(allFourExitCandidates, c => c.MothPupaId, c => c.Item2, scope)
      .Select(c => RoutingRules.Evaluate(c.Item3, batch).Exit)
      .ToList();
    Assert.Empty(routedExits);
  }

  [Fact]
  public void PullIntent_StaysInScope_EvenWhenVariantIsSkipped()
  {
    var scope = new RoundScope();
    scope.Skip(MothPupaId, isHq: false);

    Assert.True(scope.IsIncluded(MothPupaId, isHq: false, isPullIntent: true));

    var slots = new[] { new BagSlot(0, 0, MothPupaId, 5, false, 0, false) };
    var game = new FakeGame { Bag = new BagState(0b1111u, slots) };
    var pulls = new HashSet<(uint, bool)> { (MothPupaId, false) };

    var batch = BagRouting.Variants(
      game,
      _ => new ItemShape(false, true),
      scope,
      (id, hq) => pulls.Contains((id, hq)));

    var only = Assert.Single(batch!.Routable);
    Assert.Equal(MothPupaId, only.Slot.ItemId);

    var listable = RoundScope.FilterSlots(slots, s => s.ItemId, s => s.IsHq, scope, pullIntents: pulls);
    Assert.Single(listable);
  }

  [Fact]
  public void Skipping_SurvivesReloadWhilePaused_AndClearsForNextRound()
  {
    var settings = new JsonSerializerSettings
    {
      TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
      TypeNameHandling = TypeNameHandling.Objects,
    };

    var plan = new RoundPlan();
    plan.Start(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), runId: 91, RoundMode.FullRound);
    plan.MarkDone(RoundStage.Pinch);

    var scope = new RoundScope();
    scope.Skip(MothPupaId, isHq: false);
    scope.Skip(BronzeHaubergeonId, isHq: true);

    var exported = plan.Export();
    exported.SkippedBagVariants = scope.Export();
    var json = JsonConvert.SerializeObject(exported, settings);

    // Simulated reload while paused.
    var reloaded = JsonConvert.DeserializeObject<RoundState>(json, settings)!;
    var restoredPlan = new RoundPlan();
    restoredPlan.Restore(reloaded);
    var restoredScope = new RoundScope();
    restoredScope.Restore(reloaded.SkippedBagVariants);

    Assert.True(restoredPlan.Active);
    Assert.False(restoredScope.IsIncluded(MothPupaId, isHq: false));
    Assert.False(restoredScope.IsIncluded(BronzeHaubergeonId, isHq: true));
    Assert.True(restoredScope.IsIncluded(MothPupaId, isHq: true));

    // Next Round clears all skips.
    restoredScope.Clear();
    Assert.Equal(0, restoredScope.SkippedCount);
    Assert.True(restoredScope.IsIncluded(MothPupaId, isHq: false));
    Assert.True(restoredScope.IsIncluded(BronzeHaubergeonId, isHq: true));
  }

  [Fact]
  public void Version_BumpsOnlyWhenScopeChanges()
  {
    var scope = new RoundScope();
    var v0 = scope.Version;

    scope.Skip(MothPupaId, isHq: false);
    Assert.True(scope.Version > v0);
    var v1 = scope.Version;

    scope.Skip(MothPupaId, isHq: false);
    Assert.Equal(v1, scope.Version);

    scope.Include(MothPupaId, isHq: false);
    Assert.True(scope.Version > v1);
    var v2 = scope.Version;

    scope.Clear();
    Assert.Equal(v2, scope.Version);

    scope.Skip(BronzeHaubergeonId, isHq: true);
    var v3 = scope.Version;
    scope.Clear();
    Assert.True(scope.Version > v3);
    var v4 = scope.Version;

    scope.Restore([BellCommit.Encode(new BellVariant(MothPupaId, false))]);
    Assert.True(scope.Version > v4);
  }
}
