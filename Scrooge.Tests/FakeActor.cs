namespace Scrooge.Tests;

/// <summary>
/// An Actor the tests hold in their hands: every act is written down in the order it was
/// asked (<see cref="Asked"/>), nothing touches a game, and a stage completes only when
/// the test says so - by reporting a completion, as a replay's Actor reports the recorded
/// one. <see cref="Busy"/> is a plain settable answer.
///
/// <para>The panel acts answer <see cref="PanelReady"/> and remember the last ask written;
/// the coffer opening hands back <see cref="CofferGains"/>, and the occupancy clear runs
/// its proceed unless <see cref="OccupancyRefusal"/> names a refusal. One per test - xUnit
/// runs test classes in parallel, so nothing here is static. The tests' own, beside
/// <see cref="FakeGame"/>: nothing in the plugin builds one.</para>
/// </summary>
internal sealed class FakeActor : IActor
{
  /// <summary>Every act asked of this Actor, in order, in plain words ("pinch", "recon bypass", "write 1200").</summary>
  internal List<string> Asked { get; } = [];

  /// <inheritdoc/>
  public bool Busy { get; set; }

  /// <summary>Whether a sell panel is standing open and ready; the panel acts answer it.</summary>
  internal bool PanelReady { get; set; } = true;

  /// <summary>The last ask written into the panel, or null before any.</summary>
  internal int? WrittenAsk { get; private set; }

  /// <summary>What the coffer opening hands back.</summary>
  internal List<(uint ItemId, bool IsHq)> CofferGains { get; } = [];

  /// <summary>A refusal the occupancy clear answers with instead of proceeding, or null to proceed.</summary>
  internal string? OccupancyRefusal { get; set; }

  /// <summary>What the bell reach answers.</summary>
  internal bool BellReachable { get; set; } = true;

  /// <summary>What the standing batch answers (true = a run is in flight).</summary>
  internal bool StandingBatchHandedOff { get; set; } = true;

  /// <summary>What the most recent refused standing batch reports.</summary>
  internal string? LastStandingRefusalReason { get; set; }

  /// <inheritdoc/>
  public string? StandingBatchRefusalReason() => LastStandingRefusalReason;

  /// <summary>What travel answers.</summary>
  internal bool TravelCasts { get; set; } = true;

  /// <inheritdoc/>
  public void StartPinch() => Asked.Add("pinch");

  /// <inheritdoc/>
  public void StartRecon(bool bypassFreshness) => Asked.Add(bypassFreshness ? "recon bypass" : "recon");

  /// <inheritdoc/>
  public void ClearOccupancyThen(string action, Action proceed, Action<string> onRefused)
  {
    Asked.Add($"clear for {action}");
    if (OccupancyRefusal is { } refusal) onRefused(refusal);
    else proceed();
  }

  /// <inheritdoc/>
  public void OpenCoffers(Action<IReadOnlyList<(uint ItemId, bool IsHq)>> then)
  {
    Asked.Add("coffers");
    then(CofferGains);
  }

  /// <inheritdoc/>
  public void OpenSalvage() => Asked.Add("salvage");

  /// <inheritdoc/>
  public bool ReachForBell()
  {
    Asked.Add("reach for bell");
    return BellReachable;
  }

  /// <inheritdoc/>
  public void StopStage(RoundStage? stage, bool meltStaged, string reason)
    => Asked.Add($"stop {stage?.ToString() ?? "nothing"}{(meltStaged ? " and the melt" : "")}: {reason}");

  /// <inheritdoc/>
  public bool StartStandingBatch(Dictionary<PricingItem, StandingAction> batch)
  {
    Asked.Add($"standing {batch.Count}");
    return StandingBatchHandedOff;
  }

  /// <inheritdoc/>
  public void StartBellRun(List<ListableItem> items) => Asked.Add($"bell {items.Count}");

  /// <inheritdoc/>
  public void StartTurnIn(List<GcTurnInItem> items, int? plannedFits)
    => Asked.Add(plannedFits is int fits ? $"turn-in {items.Count} fits {fits}" : $"turn-in {items.Count}");

  /// <inheritdoc/>
  public void StartMelt(List<DesynthItem> items, bool allEligibleSelected) => Asked.Add($"melt {items.Count}");

  /// <inheritdoc/>
  public bool Travel(PortDestination destination)
  {
    Asked.Add($"travel {destination.Name}");
    return TravelCasts;
  }

  /// <inheritdoc/>
  public bool WriteAsk(int price)
  {
    Asked.Add($"write {price}");
    if (!PanelReady) return false;
    WrittenAsk = price;
    return true;
  }

  /// <inheritdoc/>
  public bool ClosePanel(bool confirm)
  {
    Asked.Add(confirm ? "confirm" : "cancel");
    return PanelReady;
  }

  /// <inheritdoc/>
  public void CancelPanelAfterThrow() => Asked.Add("cancel after throw");
}
