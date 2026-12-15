# Scrooge machine - The Round engine

Part of the machine doc: `CLAUDE.md` is the index and points here. Read this when a change touches how a bell or recon stage ends, what a full fleet does, staged Desynth recovery, Re-Look gating, standing refusals, or Round transcript chapters. Cross-references name headings (`The order rule > The clock rule`) in this file, a sibling in `docs/machine/`, or `CLAUDE.md`.

## A full fleet is an outcome, never a death

A 20/20 full retainer fleet lets the Round advance cleanly to turn-in instead of halting, while recon omits cleanly without stamping a Look. Real bell or recon failures (task-queue wedge, `SellViewRoad.NoRoster`, unreadable roster) still abort and halt the Round.

- **At the bell**, `HawkRunOrchestrator` completes normally on either `BellEnding` (`BellPlan.cs`, test-linked): queue drained (`BellEnding.Drained`) or every sell list reached 20/20 (`BellEnding.FleetFull`).
  - A full fleet keeps placed listings, summarizes leftover bag items in one sentence (`BellEnding.FleetFull(unlisted, unvendored)`), and reports `RunFlow.ReportDone(RunKind.Bell, bell)`. `RoundConductor` marks `RoundStage.BellRun` done and advances toward `RoundStage.TurnIn`, which needs no sell slot.
  - The summary sentence separates items that needed a sell slot (`"3 items left unlisted, every sell list is full (20/20): A, B, C"`) from vendor-routed items left queued only because the bell run stopped (`"; 1 vendor-routed item left unsold, the bell ended before vendoring it: D"`).
  - Because a full fleet exits early (`FullyObserved = false`), `RunLifecycle.HawkRoundInputs` returns null and inventory-scope stale-flag cleanup (`HawkZombieRound`) closes no `lane_held` flags.
  - When all sell lists are already 20/20 at the roster door (`BellRoad.Ending(SellViewRoad.AllFull, fleetFullNote)`), `RunCompletion.Done(RunKind.Bell, RunFacts.None, note)` completes with no backing run and writes the summary note once into the Round transcript via `RunLogWindow.AddRoundNote`.
  - `HawkFinish` handles both in-queue endings, `HawkDie` is the wedge/cancel abort path, and `EndBellRun` is their shared teardown.
- **At recon**, a full fleet cannot open any retainer sell panel, so `ReconOmission.Ending(SellViewRoad.AllFull)` returns `ReconOmission.FullFleet` (`RunOutcome.Omitted`).
  - `FlowPlan.MarksStageDone` marks `RoundStage.Recon` done without halting, while `FlowPlan.MayStampLook` skips Look-gated consequences (`round_runs.look_done_at`, step tallies, board reads, `decision_receipts` / `decision_cache` writes, and Re-Look latch consumption).
  - `RoundFlow` appends `ReconOmission.FullFleetNote` (`"price check omitted, every sell list is full (20/20)"`) once via `RunLogWindow.AddRoundNote`.
- **The road decides it**: `RetainerSellNav.EnqueueToSellView` returns `SellViewRoad` (`Enqueued`, `NoRoster`, `AllFull`). `ReconOmission.Ending(road)` and `BellRoad.Ending(road, note)` map all-full rosters cleanly and abort unreadable rosters (`NoRosterReason`).
- **Cached posts before the bell**: free slots post from `decision_cache` only through `CachedPostGate.Decide` (banked within `ReconFreshHours`, valid positive price, clearing `ItemPricingPipeline.GuardsNow(itemId).EffectiveFloor`); anything else falls back to `CachedPostRoute.FullChain`.
- **Pinned contracts**: `FlowPlanTests` pins stage hand-offs, `SellViewRoad` outcomes, `MayStampLook`, and the full-fleet chain; `BellPlanTests` pins `BellEnding.FullyObserved` and its leftover summary sentence.

## Stage lifecycle guards, Re-Look, and transcripts

### Staged Desynth close detection

`RoundFlow.FireRoundStage(RoundStage.Desynth, ...)` sets `_meltStaged = true` and clears `_meltWindowSeen`, clears closeable occupancy, opens Venture Coffers (recording gains on `HingeCommit` and refreshing bags), and calls `IActor.OpenSalvage()` if `MeltPileVariants` is non-empty (if coffers-only leaves zero melt rows, `RoundFlow` clears melt staging and marks `RoundStage.Desynth` done immediately). During `RoundFlow.FlowTick`, once `_game.Windows.SalvageItemSelector.Open` latches `_meltWindowSeen = true`, closing `SalvageItemSelector` while `!_actor.Busy` clears `_meltWindowSeen` and `_meltStaged` (`ClearMeltStaged()`) and halts `RoundStage.Desynth` cleanly (`"the desynthesis window closed"`).

### Re-Look gating

`RoundFlow.CanReLook` is true only when `!_actor.Busy && !_meltStaged && _stageInFlight == null` (`RoundConductor.CanReLook()` also checks `!AnyRunBusy()`). `RoundFlow.TryBeginReLook()` refuses while any run is busy, a stage is in flight, or melt is staged; when allowed, it clears melt staging (`ClearMeltStaged()`) and arms `_round.ArmReLook()`. `RoundConductor.ReLook()` then clears the Look timestamp, unmarks `Recon` and `Triage`, calls `Hinge.DiscardTheCommit()`, resumes the cursor, recomputes the deck, and persists.

### Standing-batch refusals

When dispatching the bell stage's standing leg fails in `AccountantWindow.StandingState.ExecuteStandingBatch`, it reads `Plugin.Actor.StandingBatchRefusalReason()` (backed by `StandingOrchestrator.LastRefusalReason`) and returns `StandingLegResult.Refused`. `RoundFlow.FireBellStage` sets `_stageInFlight = RoundStage.BellRun` and calls `RunFlow.ReportDied(RunKind.Standing, ...)` (`RunCompletion.Died`, `RunOutcome.Aborted`), so `FlowPlan.Reaction` halts `RoundStage.BellRun` loudly.

### Transcript chapters

`RunCoordinator` (`Begin`, `Complete`, `Cancel`) owns non-UI run lifecycle transitions, `RunLifecycle` timing, `PaceBank` updates, and `StandingReAsk` handoffs, delegating transcript chapter state to `RunLogSession`. `RunLogWindow` delegates `BeginRun`, `CompleteRun`, `CancelRun`, and `AddRoundNote` (for run-less stage notes and omissions) to `RunLogSession`. Start-only cancelled chapters with zero body rows are neither adopted nor rendered as empty stage sections, and active-Round seal-wallet pauses render an amber `Paused` header badge (`RunLogStatus.Resolve`).

### GC Turn-in packing and wallet-halt anchor

`GcTurnInOrchestrator.ProcessNext` scans displayed Expert Delivery rows via `GcTurnInSelection.PickNextFitting`, walking past heavier overflowing rows to pack smaller approved items up to `seals.Max` before halting with `WalletHalt.Marker`. `AnswerHqConfirm` re-checks the approved HQ reward against remaining seal room (`GcTurnInSelection.FitsHqConfirm`) before confirming an HQ delivery prompt. When `RoundFlow` halts on `WalletHalt`, it anchors `(Current, Max)` on `_lastWalletAnchor` so `TryClearWalletHalt` (`WalletHalt.ShouldReoffer`) waits for either the seal balance or the seal cap to move before auto-resuming.

### Venture Coffer drop-plus-yield wait

`CofferOrchestrator.WaitForOpen` settles through `CofferLogic.WaitSettled` once both the Venture Coffer stack drops and a positive bag gain appears (handling split remove/add inventory packets), bounded by `CofferLogic.YieldGraceAfterDropMs` (1,500 ms after drop) and `ServerRoundTripCeilingMs`.
