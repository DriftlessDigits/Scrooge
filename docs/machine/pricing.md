# Scrooge machine - Pricing

Part of the machine doc: `CLAUDE.md` is the index and points here. Read this when a change touches how a price is decided or written, the floor, Board Pricing, the board read, or run pacing (an executor's click and wait timing: `Pacing`, `ApplyJitter`). Cross-references name headings (`The order rule > The clock rule`) in this file, a sibling in `docs/machine/`, or `CLAUDE.md`.

## Pricing

### The pass: decide and apply

`ItemPricingPipeline.SetNewPrice` reads the sell panel, snapshots inputs, delegates the pure decision to `PricingPass.Decide` (via `Plugin.PricingRecorder.Decide`), applies the returned `PricingVerdict` in `ItemPricingPipeline.ApplyVerdict`, and runs `PricingPassEnding.Run` unconditionally in `finally`.

- **The snapshot (`PricingSnapshot`)**: `SetNewPrice` reads the sell panel (`RetainerPanelActions.PopulateItemFromAddon`, asking price via `LiveGame.ReadAskingPrice`), populates 14-day history stats (`MarketBoardHandler.PopulateHistoryStats`), and builds one `PricingSnapshot`: `Mode` (`RunMode`: `Pinch`, `Hawk`, `Recon`, or `null` for runless `Post'n'Pinch`, which creates a transient `PricingItem` via `BeginHotkeyItem`), `RawName` / `CleanName`, `Panel` identity (`PanelIdentity`), `PanelAsk`, detached `PricingItem.Copy()`, `HotKeyPrice` (`null` live), `Settings` (`LivePricingSettings.Read`), `BannedItemIds`, `BoardTotal`, `RoundRunId`, `Clock` (`Plugin.Clock`), and `PassReads` (lazy/path-dependent lookups: `Tape`, `Board`, `Community`, `FallbackVelocity`, `OwnLastSale`, `Dice`, `FreshBoard`). Laziness matters because a `Community` miss queues a background fetch, so `LaneEvaluation.Evaluate` invokes it only when local history is too thin.
- **Unified settings read**: `LivePricingSettings.Read` feeds `PricingSnapshot`, `MarketBoardHandler` (`BoardSettings`), `ItemPricingPipeline.GuardsNow`, `ListedLaneService.EvaluateBanked` (via `BoardCache.EvaluateBanked`), and `ListedLaneService.ComputeHonestRelist`.
- **Decide (`PricingPass.Decide`)**: pure, Dalamud-free, and test-linked (`PricingSnapshot.cs`, `PricingVerdict.cs`, `ChatVoice.cs`, `RunMode.cs`). Operates on a detached copy of `PricingItem` and returns one `PricingVerdict`: `Outcome` (`PassOutcome`), `Close` (`PanelClose.Confirm` or `PanelClose.Cancel`), `CachedRefused`, `AdoptedReceiptId`, `Priced` and `Final` (`ItemLanding`), `Receipt` (`ReceiptWrite`, carrying the lane anchor before `PricingPassEnding` trues it up), and ordered `Effects` (`PassEffect`: `PluginLogLine`, `RunLogRow`, `ChatPrint`, `CounterBump`, `FlagRaise`, `PriceCacheEntry`, `AskWrite`, `LookBank`). Recon passes compose a `LookBank` (when a lane ran) and always close with `PanelClose.Cancel` and no `AskWrite`.
- **Undercuts and 1-gil anchor clamping**: live listing writes run `UndercutWrite.Apply` using snapshot settings and `Plugin.Dice`. Router evaluation (`LaneEvaluation.HonestAsk` / `LanePricing.StepUnder` / `LanePricing.StrictlyUnder`) and live writes (`UndercutWrite.Apply`) share the same 1-gil minimum clamp (`Math.Max(1, anchor - 1)`) and cross-quality strictly-under enforcement.
- **Capped-rise isolation**: when `EnableMaxPriceIncreaseCap` clamps an upward Pinch step to `cappedPrice`, `PricingPass.Decide` emits `AskWrite(cappedPrice)` while still emitting `PriceCacheEntry(s.RawName, newPrice)` with the **uncapped lane target** `newPrice` (keyed by `RawName`, which includes the HQ marker). Earlier retainers' clamped steps never distort later retainers' raise-cap evaluations in multi-retainer runs.
- **Own-sales fallback**: when no lane speaks and no foreign listings sit on the board (`laneForeignCount == 0`), `PricingPass.Decide` checks `OwnLastSale` against `StalePriceDays` and enforces `PriceFloor.Effective` (`s.Settings.Floor(it.VendorPrice).Refuses(salePrice)`) identically to board writes, returning `PricingResult.BelowFloor` / `PassOutcome.BelowFloor` with `RejectedPrice = salePrice` when refused.
- **Chat (`ChatVoice`)**: composes chat lines in pure code; `Communicator.Print` applies chat settings, item links, and printing.
- **Apply (`ItemPricingPipeline.ApplyVerdict`)**: decides nothing. It lands `Priced`, sets any adopted receipt id, writes `Receipt` (grading prior open receipts via `GradeReceiptsOnRecurrence` before insert), executes `Effects` in order, lands `Final`, and closes the panel through `Plugin.Actor.WriteAsk` and `Plugin.Actor.ClosePanel` (throwing into the pass catch block, which calls `CancelPanelAfterThrow`, if the panel is missing).
- **Gil on market and crashed passes**: `PricingPassEnding.Run` records `ListingAccounting.ListedUnitValue * ListingQuantity` (written ask or kept ask; zero on `Skipped`, `VendorSell`, `Recon`, and `CachedRefused`) and trues up `decision_receipts.decided_price` and `retainer_name`. A pass that throws closes no standing flags (`ListingAccounting.Evaluated` requires `!Crashed`) and writes no receipt.
- **Test coverage**: `PricingPassTests` drives `PricingPass.Decide` across all branches (write, kept ask, crasher seat, capped rise, thin-history hold, own-sale fallback and staleness/floor gates, vendor/Doman split, no data, cached post refused/adopted, banned, recon Look, hotkey path); `ItemLandingTests` pins every `PricingItem` field transition.
- **Timed-out market board (`MbTimedOut`)**: when the board fails to answer across every retry window, `PricingPass.Decide` short-circuits before lane/own-sale evaluation to `PassOutcome.LaneHeld` with a `lane_held` flag (`"Held (board didn't answer)"`), writing no receipt and banking no `decision_cache` row on recon.

### Undercut write styles

`UndercutMode` (`FixedAmount` = 0, `GentlemansMatch` = 2, `CleanNumbers` = 3, `Humanized` = 4; retired `Percentage` = 1 folds to `FixedAmount` via `LegacyUndercutMode.Fold`) is evaluated by `UndercutWrite.Apply` inside the seat picked by the lane. All modes clamp to min 1 gil; `FixedAmount` with `Amount >= listingPrice` and `CleanNumbers` with `listingPrice <= 50` fall back to `LanePricing.StepUnder(listingPrice)`; cross-quality anchors enforce `LanePricing.StrictlyUnder`. `Humanized` rolls `IDice.Next(3)` for style (0 random pinch, 1 Gentleman's Match, 2 Clean Numbers) and `IDice.Next(1, HumanizedMaxPinch + 1)` on random pinch; own listings are matched as-is without rolling.

### The one floor law

`PriceFloor.Effective(mode, vendorPrice, MinimumListingPrice)` is the single floor calculation: `max(MinimumListingPrice, PriceFloor.For(mode, vendorPrice))`, returning `EffectiveFloor(Floor, Binding)` (`FloorBinding`: `None`, `PlayerMinimum`, `Vendor`, `DomanEnclave`). An honest ask refused by `EffectiveFloor.Refuses` means no legal listing exists (`BelowFloor`): `List` sits out, remaining exits compete on score, and no price is ever clamped upward to a floor.

### The Doman destiny

Under `PriceFloorMode.DomanEnclave` (2x vendor), a floor-refused item never auto-vendors because the Enclave pays double the counter rate: Melt and GC compete, and otherwise the item stays in bags with its reason logged. Player-staged vendor pulls still execute through `VendorRiderExecutor`.

### Pricing edits invalidate the pinch price cache

Every pricing and Universalis knob across `ConfigWindow.Pricing.cs` (**Pricing & Routing**) and `ConfigWindow.Advanced.cs` (**General -> Advanced**) persists via `SavePricing()` (`Plugin.Configuration.Save()` + `Plugin.PinchHost.ClearCachedPrices()`), clearing any active run's cached prices immediately. Non-pricing controls call plain `Plugin.Configuration.Save()`. `ConfigPricingCacheTests` enforces by contract inspection that every exposed `LivePricingSettings` and Universalis pricing knob routes through `SavePricing()`.

### Recon marks its receipts

Recon writes `decision_receipts` with `arm_id = 'recon'` (cleared on Hawk adoption via `MarketMemorySchema.TrueUpReceipt`): unposted Looks are excluded from grading walks, On Market views, reconcilers, and sale confirmation.

### Seat is price rank

`SeatOf` counts strictly cheaper foreign listings plus one; a matched ask shares seat 1.

### The crasher-seat flag

A Pinch pass that keeps an existing ask runs `LanePricing.HeldAskReadsAsCrasher` (`ask * (1 + ClusterNearPct) < CompetitorFloor` across reachable competitors up to `DreamerMult`) and raises a `crasher_seat` flag when our standing ask reads as a lone crasher below the reachable line.

### BandTie is the verdict's own word

Only a genuine dead heat inside the review band carries `RoutingVerdict.BandTie = true`; UI and downstream readers inspect the flag rather than re-deriving ties.

### Ages floor

`Durations.Elapsed` floors decimal hour and day rungs to the tenth (`0.#`) so displayed evidence ages never overstate staleness.

## Board Pricing

`LaneListing.From` filters snapshot or board rows into a lane (`!hqOnly || isHq`), and `LanePricing.BuyerOrder(itemIsHq)` (`CompareBuyerOrder`) orders listings ascending by unit price with cross-quality HQ listings first on ties across router evaluation, `BoardMirror`, and writes.

### Dreamer line

`UpwardRepriceMultiplier` (`LaneConfig.DreamerMult`, default 3.0) marks listings above `3x` the going rate as dreamers rather than competitors.

- `LanePricing.Decide` still walks the full queue for pack tests, lone-lowball checks, and cluster spans; the dreamer line counts `LaneCensus.Dreamers` and bounds `LaneCensus.Competitors` for the crasher-seat test.
- `EmptyBoard` fires only when zero foreign rows stand in the queue (`Scrooge.Tests/EmptyBoardReplayTests` pins this behavior).
- A queue holding only convicted lone lowballs steps them and prices at `BandHigh` with outcome `CrazySkipped`; two or more contiguous below-band rows enter the pack path instead.

### Going rate and window

`LanePricing.Window` selects up to the newest 20 same-quality settled sales (`WindowSales = 20`); `LanePricing.BuildLane` computes the age-weighted median (going rate), weighted p25-p75 band (`BandLow` / `BandHigh`), and window-span velocity (`LanePricing.VelocityPerDay`, floored at 0.5 days), discounting votes by `HalfLifeDays` (default 30 d) without era cuts. Lanes below `MinHistorySamples` (except two tight sales within `TightSpreadPct`) hold (`HeldThinHistory`).

### Write as List operand

The router scores `List` from `ListWrite` (`ListWrite.cs`, `ListWriteTests`), built in `RoutingInputService.Collect` via `BoardCache.EvaluateBanked`:

- `BoardCache.EvaluateBanked` delegates directly to `ListedLaneService.EvaluateBanked`, which reads `LivePricingSettings.Read`, banked `sale_history`, and banked `market_board_snapshot` and runs `LaneEvaluation.EvaluateBanked` with `UniversalisHistory.TryGet` (backed by `UniversalisQueue<string, UniversalisHistoryResult>`) and `UniversalisStats.TryGet` (backed by `UniversalisQueue<uint, UniversalisStat>`). `ItemCatalog` supplies cached Lumina `Item` lookups and vendor prices.
- `ListWrite` feeds the router's `List` score, Review's `List` cell, and `ListedLaneService.ComputeHonestRelist` from one derivation; `RouteTagMap` reads `Pass` from the `List` score.
- A winning `List` exit carrying a `DoubtBranch` (`NoTape`, `DeadHeat`, `UnconvictableHq`) routes to **Needs Eye** in Review; own last sale and DC median serve as context and confidence narration.
- Fresh Recon Looks (`ReconFreshHours`) post from `decision_cache` at the bell via `CachedPostGate`.

## The board read and pacing

### The board read has one chain

`BoardReadLadder` implements the single whole-board read chain (`Delay -> ClickComparePrice -> AwaitMB 0..3`, completing against `IGame.BoardList` proxy total with escalating 3 s / 5 s / 10 s retry windows; `MarketBoardKeepOpenMS` = 3000 ms const, timing out to a held flag when unanswered). When an item has zero total listings on the board, the game omits the offerings packet while still sending `HistoryReceived`; after retry window 1 confirms a fresh history reply with zero listings in packets or proxy, `BoardFeed.TryConfirmEmptyBoard` resolves the wait as an empty board (`-1`) instead of timing out. Shared across Pinch, Recon, Hawk, `StandingOrchestrator` (each orchestrator binds its own `TaskManager` via `ItemPricingPipeline.BoardOn(taskManager)` so board reads serialize ahead of `SetNewPrice` on that queue), and runless `Post'n'Pinch` (`BeginHotkeyItem()` transient `PricingItem`).

### Pacing at the bell

Long waits (`GetMBPricesDelayMS`, `BellReach.ReachDelayMs`, retry windows) pass through `ApplyJitter` (`EnableJitter`, `+-JitterMS`, 1,000 ms floor). Per-action executor delays use `Pacing.Click` (30-170 ms around 100), `Pacing.Panel` (300-700 ms around 500), and `Pacing.Settle(base)` (base +-30%), independent of `EnableJitter`. Recon pays the pre-board delay once before opening Compare Prices.
