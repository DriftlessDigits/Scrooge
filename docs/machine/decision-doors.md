# Scrooge machine - The decision doors

Part of the machine doc: `CLAUDE.md` is the index and points here. Read this when a change reads time, game state, the market board, a random roll or the web, acts on the game, records a Round, replays a Round, or the order test fails. Cross-references name headings (`The order rule > The clock rule`) in this file, a sibling in `docs/machine/`, or `CLAUDE.md`.

## The one clock

`Clock.cs` (Dalamud-free, test-linked): `IClock` answers "what time is it" in two ways: `UtcNow` (wall time; `ClockReads.UnixSeconds()` and `ClockReads.UtcDateTime()` derive from it so no two views of wall time can disagree) and `NowMs` (a steady millisecond count for leashes, grace windows, and bell reach).

- Live, `Plugin.Clock` is a single read-only `SystemClock` (`DateTimeOffset.UtcNow` + `Environment.TickCount64`), so nothing swaps it mid-session; tests supply a per-test `FakeClock`; replay installs `ReplayClock`.
- **Test-linked code never touches `Plugin.Clock` or any swappable static clock** (xUnit runs classes in parallel): it takes `IClock` or a timestamp as an argument.
- A Round's recorded inputs replay out of game against current code, and a replay agrees with the live Round only when nothing on the decision path reads the system clock behind the door's back.
- Enforced by `The order rule > The clock rule`.
- **Waits (`IClock.Delay`)**: `IClock.Delay(delay, token)` is the single wait primitive. Live, it delegates to `Task.Delay`; on deterministic clocks (`FakeClock`, `ReplayClock`), pending waits register in `ClockWaits` and complete earliest-first inline on the thread that moves the clock (`FakeClock.Advance`, `ReplaySession.Step`). `UniversalisQueue<TScope, TResult>` waits on `_clock.Delay` for its 1.5 s debounce and 300 s failure backoff, and starts its worker (`WorkAsync`) on the asking thread outside `_lock` so debounce begins at the moment of the ask without batching differently across replays.

### The decision paths

- The pricing, routing, and Round paths read time exclusively through `IClock`: `RoundConductor` (`RoundConductor.cs`, `RoundConductor.Persistence.cs`), `BagRouterService`, `ListedLaneService`, `RoutingInputService`, `ItemPricingPipeline`, `MarketBoardHandler` (and the `BoardFeed` it supplies), `BoardReadLadder`, `SpineGrace`, `PricingPassEnding`, `PinchRunExecutor`, `RunData`, `RunCoordinator`, `RunLogWindow` (`RunLogSession`), the hawk/recon/standing/coffer/desynth/turn-in orchestrators and helpers (`RunTeardown`, `RetainerSellNav`, `SellListRowSteps`, `ListableInventoryScanner`, `GilTracker`), and the capture seam (`The gil capture seam > The feed, the frame and reset`).
- The banked composition's pure half is `LaneEvaluation.EvaluateBanked(clock, ...)`: `BoardCache.EvaluateBanked` delegates to `ListedLaneService.EvaluateBanked`, which reads storage and live pricing settings (`LivePricingSettings.Read`) and passes `Plugin.Clock`; `OneClockTests` drives `LaneEvaluation.EvaluateBanked` across distinct `FakeClock` timestamps to produce distinct asks.
- `RoundPlan.Start(startedAt, runId, mode)` stamps the Round's start directly from `Plugin.Clock.UtcNow` inside `RoundConductor.StartRound`.

### Everything else

- Every window ("read N hours ago", countdowns, Run Log timestamps), orchestrator, storage partial, Universalis cache, and watcher reads `Plugin.Clock`; local-time displays convert `UtcNow` via `.ToLocalTime()` or `.LocalDateTime`.
- Test-linked collaborators accept `IClock` directly:
  - `GilStorageBootstrap.Run(connection, clock)` passes the clock into its schema ladder (`LadderOn(clock)`), so archive-cutoff migrations (V17, V60) stamp using the caller's clock.
  - `TabCache<T>` (`Windows/TabCache.cs`) requires `IClock` with no default (`ConfigWindow` and `GilWindow` pass `Plugin.Clock`).
  - `RunTimer` (`RunTimer.cs`, held behind `RunData.RunStopwatch`) tracks elapsed run milliseconds on `IClock.NowMs`, started and stopped by `RunCoordinator` (`RunCoordinator.cs`) alongside `RunLogSession.StageForRate` pace banking.
  - `RunLogSession` (`RunLogSession.cs`, hosted by `RunLogWindow`) and `RunLogRun` stamp log entries (`WrittenAt` is `required`) and format run headers from `IClock`.
- `RoutingInputService.Collect` throws `InvalidOperationException` on an unstamped batch (`NowUnix <= 0`) rather than reading the clock a second time.

## The Viewer

`Game.cs` (Dalamud-free, test-linked; `LiveGame.cs` on the live side): **every read of game state goes through `IGame`**.

- **Recorded**: `Plugin.Game` wraps a single `LiveGame` in `Recording/RecordingGame.cs`; while a capsule is open, each domain records its whole answer when it changes and session events record when raised (`The capsule > The recording doors`).
- Live, `Plugin.Game` is read-only over one `LiveGame`; tests construct `Scrooge.Tests/FakeGame.cs` (settable whole states, `RaiseLogout`, `RaiseTerritoryChanged`, `BagOf(...)`); replay installs `ReplayGame`.
- **Live-only window reads**: per-step window reads live in partials by game window domain on `LiveGame`:
  - `LiveGame.Windows.cs`: `IsOpen`, `IsVisible`, `IsReady`, `TryGetReadyWindow`.
  - `LiveGame.Retainer.cs`: `RetainerListEntries`, `TryReadRetainerListNames`, `GetRetainerListingCount`, `ReadSellList` (banked by `GilTracker.SnapshotListings`), `SellListRow`, `RetainerSellListLength`, `TryGetReadySellPanel`, `ReadAskingPrice`, `SellPanelItemName`, `SellPanelQuantity`, `ContextMenu`.
  - `LiveGame.TurnIn.cs`: `TryReadSupplyList`, `RewardDialogShows`, `AddonStrings`.
  These are not on `IGame` because replay never runs executors. Pricing pass inputs read from these windows record at the pricing door, and the pinch's sell list records at the window door (`The capsule > The recording doors`). Broad Round location checks read `IGame.Windows`.
- Enforced by `The order rule > The game rule` and `The order rule > The window rule`.

### Whole states, by domain

`IGame` returns whole domain states so callers read only the domain they ask about:

- `Gil`, `VentureTokens`, `Seals` (`SealWallet`)
- `Bag` (`BagState`: every slot across the four main pages, plus the `ReadablePages` bitmask)
- `GearsetItemIds`
- `Retainers` (`RetainerState`: sorted roster + active retainer)
- `Salvage` (`SalvageState`: selected category and desynthesis list joined to its slots, armoury rows included)
- `BoardList` (`BoardListState`: search proxy rows)
- `GcSupplyTab`, `Territory`
- `Conditions` (`ConditionState`, false past the array end)
- `Windows` (`WindowState`: open and ready flags for `RetainerList`, `RetainerSellList`, `RetainerSell`, `SelectString`, `RetainerHistory`, `GrandCompanySupplyList`, and `SalvageItemSelector`; `Rounds/RoundLocation.cs` answers player location from it, `Conditions`, and `GcSupplyTab`)
- `TeleportStatus`, `TeleportList`, `EventObjects`, `PlayerAvailable`
- `Player` (`PlayerFacts`: home world ID + position)
- `Character` (`CharacterState`: Grand Company + eight desynth levels)
- `Logout` and `TerritoryChanged` events, which `LiveGame` relays from `Svc.ClientState` (lazy hook on first subscriber, unhook on last subscriber, invoked in subscription order).

### The per-item helpers

Per-item lookups are pure functions over those domain answers in `Game.cs` (`GameReads`) and `Bags.cs` (`Bags`):

- `GameReads`: `PlayerGil()` (null on zero read to satisfy the phantom rule), `CompanySeals()`, `ActiveRetainerName()`, `RetainerVentures()`, `SoonestVentureReturnSeconds(now)`, `RetainerBalances()`, `IsOwnRetainer`, `DesynthLevel` (returns 0 outside CRP..CUL matching `PlayerState.GetDesynthesisLevel`; range defined once via `CharacterState.FirstDesynthJob` / `DesynthJobCount`), `NearestBell`, `SalvageIndexOf`.
- `Bags`: `FreeSlots`, `QuantityOf`, `WholeQuantityOf` (null unless `AllMainPagesRead` so a partial read never triggers a phantom coffer pull), `TotalQuantityWhere`, `Totals`, `ItemIds` (null unless `AllMainPagesRead` so a partial read never closes inventory-scope held flags, verified in `ViewerTests.APartReadBag_IsNoObservation_SoItClosesNoHeldFlag`), `At`, `FirstOf`.
- `ItemCatalog` (`ItemCatalog.cs`) provides cached Lumina `Item` sheet lookups (`TryResolveItemId` backed by a lazily built `ItemNameIndex` prioritizing marketable rows, `GetItemName`, `VendorPrice` from `Item.PriceLow`). `GameSafe` (`GameSafe.cs`) handles the remaining Lumina sheet reads (`MaxDesynthLevel`, `ChallengeLogRows`, localized `BellName`) and summoning bell sightings (`NearestSummoningBell`, `NearestReachableSummoningBell` over `Plugin.Game`). Bell interaction lives on the Actor (`LiveActor.InteractWith`).

### What a read costs

- Per-frame domains (`Bag`, `Retainers`, `Salvage`, `Conditions`, `EventObjects`, `Character`) reuse read buffers under `LiveGame._gate` and return the previous immutable snapshot object when every field matches (retainers compare raw name bytes without decoding strings; `EventObjects` still reads each targetable object's name on every call to detect renames).
- `Windows` is a value struct (`WindowState`) built per call from six addon lookups.
- On-demand domains (`GearsetItemIds`, `BoardList`, `TeleportList`) build a new collection per call and are queried per batch or board capture.

### The router's bag batch

The router's bag batch is pure and takes `IGame`: `BagRouting.Variants(game, shapeOf, scope, isPullIntent)` (`Bags.cs`) reads `game.Bag` and `game.GearsetItemIds` and selects routable equipment and desynthable slots in walk order with their `ItemProtections` (`InGearset`, `Spiritbond100`, `HasMateria`). It returns `null` when the bag is unreadable, and sets `BagBatch.GearsetsRead` to `false` (empty-set fallback) when `GearsetItemIds` is null so the caller can warn.

- Live, `BagRouterService.ScanAndRoute` (`Board/BagRouterService.cs`, invoked by `BoardCache.Refresh`) passes `Plugin.Game` and the `Item` sheet shape mapper (`EquipSlotCategory.RowId != 0`, `Desynth != 0`) to `BagRouting.Variants`, warns when `!bagBatch.GearsetsRead`, and feeds each slot into `RoutingInputService.Collect` and `RoutingRules.Evaluate`.
- `BagRoutingTests` passes `FakeGame` to `BagRouting.Variants` and chains each variant onto `RoutingRules.Evaluate` with hand-built `RoutingItemInputs`. Because `RoutingInputService.Collect` reads `GilStorage`, `UniversalisStats`, `UniversalisHistory`, and `Svc.Data`, it is not test-linked, so `BagRoutingTests` pins bag-to-verdict rather than `Collect`'s evidence gathering.

## The Actor

`Actor.cs` (Dalamud-free, test-linked; `LiveActor.cs` on the live side): **everything Scrooge drives in the game goes through `IActor`** - the Viewer's mutating partner.

- **Stage-level**: `StartPinch`, `StartRecon`, `ClearOccupancyThen`, `OpenCoffers` (returns gained `(ItemId, IsHq)` rows), `OpenSalvage`, `ReachForBell`, `StopStage` (scoped abort), `StartStandingBatch`, `StandingBatchRefusalReason`, `StartBellRun`, `StartTurnIn`, `StartMelt`, and `Travel`, plus `Busy` (read by `RoundFlow` and `RoundConductor.AnyRunBusy`). Live executors report completion through `RunFlow`; replay fulfills stages by reporting recorded completions there (`RoundFlowTests` drives `RoundFlow` with `FakeActor`, `FakeRoundHost`, `FakeRoundBoard`, and `RunFlow`).
- **Pricing panel writes**: `WriteAsk`, `ClosePanel`, and `CancelPanelAfterThrow`. Each locates the ready sell panel inside `LiveActor` via `LiveGame.TryGetReadySellPanel` so native addon pointers never leave the live side. `RetainerPanelActions` keeps the surrounding item/panel reads.
- **Live-only raw acts and window clicks**: `LiveActor.cs` holds raw agent acts (`UseItem`, `OpenItemMenu`, `InteractWith`, `SwitchSalvageCategory`, `ShowSalvage`, `OpenInventoryWindow`), and domain partials hold window clicks and watches:
  - `LiveActor.Retainer.cs`: `ClickRetainerRow`, `ClickSellItems`, `CloseRetainerSellList`, `CloseRetainer`, `ClickSaleHistory`, `CloseSaleHistory`, `OpenItemContextMenu`, `ClickReturnToInventory`, `ClickVendorSellItem`, `ClickContextMenuRow`, `CloseWindow`, `CloseItemSearchResult`, `OpenComparePrices`, `WatchSellPanel`, `StopWatchingSellPanel`.
  - `LiveActor.TurnIn.cs`: `SelectSupplyRow`, `AnswerYesno`, `Deliver`, `CloseRewardDialog`.
  - `LiveActor.Salvage.cs`: `FireSelectorCallback`, `TryConfirmSelectYesno`, `FireSalvageDialogConfirm`, `FireRetryCallback`, `DismissSalvageResult`.
  - `LiveActor.Windows.cs`: `CloseFirstOpenWindow` (over `RoundLocation.SessionWindows`, innermost first) and `EnsureInventoryOpen`.
  These are live-only statics outside `IActor` because replay never runs executors.
- **Reference-counted window listeners**: `SkipChatter` / `StopSkippingChatter` (keyed by task queue `PinchHostQueue` or `StandingQueue`, with idle-queue lapse at the next greeting) and `ConfirmVendorDismiss` / `StopConfirmingVendorDismiss` (keyed by log tag, English text match) share `ListenerHolds` (`ListenerHolds.cs`, pure and test-linked in `ListenerHoldsTests`). Each registers on `AddonLifecycle` on the first hold and unregisters on the last, preventing repeat registration stacking.
- **Wiring and recording**: Live, `Plugin.Actor` wraps `LiveActor` in `Recording/RecordingActor.cs`; tests use `FakeActor.cs`; replay uses `ReplayActor`. `RecordingActor` records every interface act with its arguments and answer after the inner Actor responds (or when callbacks invoke for `ClearOccupancyThen` and `OpenCoffers`, before running the caller's callback), and records `Busy` on change (`The capsule > The recording doors`).
- **Test-linked stage payloads**: `ListableItem` and `DesynthItem` carry numeric `Container` ordinals matching `IGame.Bag`, and `GcTurnInItem` and `PortDestination` live in `GcTurnInItem.cs` and `PortPlan.cs`.
- Enforced by `The order rule > The game rule` and `The order rule > The window rule`.

## The board feed, the dice and the network

Each of the remaining external inputs a Round decides on - market board packets, Humanized undercut rolls, and Universalis HTTP replies - enters through a single test-linked door (`BoardFeed.cs`, `Dice.cs`, `Network.cs`) wrapped by a recording decorator live and served from recorded streams on replay.

### The board feed

- **`BoardFeed.cs`** holds market-board packet and proxy state, fed plain records: `OfferingsBatch` (`RequestId` + `BoardOffering` rows), `SaleHistory` (`BoardSale` rows), and proxy completion through `IGame.BoardList`. Window events arrive via `SellWindowOpened(itemIsHq, expectedItemId)` and `SearchWindowOpened()`; `ExpectItem(itemId)` updates expected item guard; `ReceiveOfferings` captures batches (dropping orphans and mismatched items, deduplicating by request ID and listing ID, and reading proxy total) and emits the first-pass answer; `TryCompleteFromProxy`, board getters, and `PopulateHistoryStats` feed the pricing pass.
- Takes `IGame` (own-ness and proxy), `IClock` (14-day history cutoff), `IDice`, `IItemFacts` (`CanBeHq`, `VendorPrice`), `Func<BoardSettings>` (live via `LivePricingSettings.Read(0).Board`), `answer`, `debug`, `warning` (catches and logs exceptions thrown by `IGame.BoardList`), and optional `ICapsuleSink` recorder (`Plugin.Recorder` live; null in tests and replay).
- **First-pass answer order**: `ReceiveOfferings` sets `LastCheckedPrice` before invoking `answer`, then updates `_lastRequestId` and disarms `_newRequest` afterward (`BoardFeedTests` pins this ordering).
- **Recording**: when handed an open `ICapsuleSink`, each input (`SellWindowOpened`, `SearchWindowOpened`, `ReceiveOfferings`, `ReceiveHistory`) writes its record under door `board` before acting (`The capsule > The recording doors`).
- **`MarketBoardHandler`** (`MarketBoardHandler.cs`): non-linked live adapter subscribing `Plugin.MarketBoard` events and `RetainerSell` / `ItemSearchResult` `AddonLifecycle` hooks (`The order rule > The board rule`, `The order rule > The window rule`), converting packets to `BoardFeed` records, banking history to storage (best-effort, logged at Warning), and firing `NewPriceReceived`.
- **Sale timestamps**: `BoardSale.PurchasedAt` stores UTC unix seconds (`DateTimeOffset.FromUnixTimeSeconds`), matching `IClock.UtcDateTime()` comparisons (`PurchaseTime >= clock.UtcDateTime() - 14d`).
- **Shared lane composition**: `LaneListing.From` (`LanePricing.cs`) projects and filters listing rows by `LaneListing.InLane(isHq, hqOnly)` (`!hqOnly || isHq`). `LaneEvaluation.Config(LaneSettings)` and `LaneEvaluation.WriteAnchor(decision, undercutListing, floor)` (`LaneEvaluation.cs`) are shared by `PricingPass.Decide` and `ListedLaneService.EvaluateBanked` (delegated from `BoardCache.EvaluateBanked`). `PricingPass.Decide` calls both and applies the verdict onto `PricingItem` (`Pricing > The pass: decide and apply`).
- **`BoardFeedTests`** drives a banked 22-row board and 20-sale fixture through `BoardFeed` (orphan drops, duplicate requests, paged batches, history, proxy completion) and prices it through `LaneEvaluation.Config`, `LaneEvaluation.Evaluate`, and `LaneEvaluation.WriteAnchor`.

### The dice

- **`Dice.cs`**: `IDice` (`Next(maxExclusive)`, `Next(minInclusive, maxExclusive)`) with `RandomDice` over unseeded `System.Random` live (`Plugin.Dice`, wrapped in `Recording/RecordingDice.cs`), `FakeDice` in tests, and `ReplayDice` in replay.
- **`UndercutWrite.cs`**: `UndercutWrite.Apply(listingPrice, isOwnListing, crossQuality, style, dice)` computes undercut asks; `Humanized` rolls `Next(3)` for style (`0` pinch, `1` match, `2` clean numbers) and `Next(1, maxPinch + 1)` on pinch; other styles and own listings roll nothing. Both `BoardFeed` and `PricingPass.Decide` share it.

### The network

- **`Network.cs`**: `INetwork.GetAsync(url, token)` returns `NetworkReply(StatusCode, ReasonPhrase, Body)` (`Body` is empty on non-success status codes). Live, `Plugin.Network` wraps `HttpNetwork` (one `HttpClient`, 20 s timeout, user-agent `"Scrooge-DalamudPlugin"`) in `Recording/RecordingNetwork.cs`. Tests use `FakeNetwork`; replay uses `ReplayNetwork`.
- **`UniversalisClient.cs`** (Dalamud-free, test-linked): `FetchAsync(network, ...)` and `FetchHistoryAsync(network, ...)` build URLs, call `INetwork.GetAsync`, treat single-item 404 as empty result, throw `HttpRequestException` via `NetworkReply.EnsureSuccess` on other failures, and parse JSON (`ParseStats`, `ParseHistoryReply`).
- **`UniversalisQueue<TScope, TResult>`** (`UniversalisQueue.cs`, test-linked in `UniversalisQueueTests`): shared queue, cache, and worker engine backing both `UniversalisStats` (`uint` world ID scope, `UniversalisStat` rows) and `UniversalisHistory` (`string` data-center name scope, `UniversalisHistoryResult` rows). Handles SQLite scope restore, TTL expiry, upload-age trust gating, 1.5 s debounced batching (`IClock.Delay`), single-in-flight fetching, 300 s failure backoff (`IClock.Delay`), and main-thread landing (`Svc.Framework.RunOnFrameworkThread`).
- **Logical data center resolution (`HomeDataCenter.Resolve`)**: Patch 7.58 changed the `World` sheet's `DataCenter` column so it names the world's region (its first logical data center, e.g., Aether for North American worlds and Chaos for European worlds), while the world's own logical data center sits in the column after it (`Unknown0`). `HomeDataCenter.Resolve` (`HomeDataCenter.cs`, Dalamud-free, `HomeDataCenterTests`) reads the world's own data-center column (`ownDataCenter`) and verifies that its `WorldDCGroupType` row has a non-empty name and shares the same `Region` as `regionDataCenter` (`DataCenter` column). Any mismatch or missing row fails with a plain-text `refusal`, disabling community fallback with one Warning rather than querying another market. Per-world reads (`UniversalisStats`) key by `HomeWorld` ID and do not read the `DataCenter` column. On replay, `UniversalisHistory` asks `Replaying/ReplayDataCenter.Choose` (`The capsule > Begin, continue and end`) instead of the installed `World` sheet, falling back to the installed sheet only when the capsule holds no resolved `community`/`data-center` record (logged once at Info).

## The capsule

`Recording/` (Dalamud-free and test-linked except `RoundRecorder.cs`): when `Configuration.RecordRounds` is enabled, a Round writes one capsule into `capsule` beside `scrooge.db` containing recorded door inputs, player choices, stage completions, opening/closing book backups, settings, and the final run log, so the Round can be replayed out of game. Only the most recent recorded Round remains in `capsule`.

### The folder and the label

- **Files (`Capsule.cs`)**: `book.db` (opening SQLite online backup), `settings.json` (live `Configuration` at fresh begin, serialized as Dalamud saves it: Newtonsoft, `TypeNameHandling.Objects`, `TypeNameAssemblyFormatHandling.Simple`, indented; mid-Round changes append `settings` records), `label.json`, `stream.jsonl`, plus Round output files written after begin:
  - `run-log.txt`: built via `Plugin.RunLog.CopyAllText()`, which calls `RunLogSession.BuildCopyText` -> `RunLogText.Build` (`RunLogText.cs`), guaranteeing identical output to Run Log Copy All. Written at every stage completion and at Round end as BOM-less UTF-8 via atomic `.new` swap. At Round end the Round is inactive and `RoundRail()` is null, so the final file omits the stage rail.
  - `book-after.db`: SQLite online backup via `BookCopy.Backup` at Round end only (atomic `.new` swap).
  - Unload (`Close`) writes neither output file anew (the last stage completion's `run-log.txt` remains, with no `book-after.db`). When recording is off, neither file is written and delegates are never called.
- **Online book backup (`BookCopy.Backup`)**: uses SQLite's online backup over `GilStorage.Connection` on the framework thread (never raw file copy, which misses WAL rows), switches the backup out of WAL (`PRAGMA journal_mode=DELETE`), and uses unpooled connections so no handle pins the folder.
- **Label (`CapsuleLabel`)**: `streamFormat` (`Capsule.StreamFormat`, `1`; readers reject unknown versions), `bookSchemaVersion` (`PRAGMA user_version`), `gameVersion` (Lumina `ffxiv` repository version), `build` (`BuildStamp.Line`), `runId` (`round_runs.id`), `beganUtcMs`, and `beganMs`.

### The stream

- **Envelope (`CapsuleRecord`)**: append-only JSON lines `{seq, utcMs, ms, door, kind, payload}` (1-based `seq`), serialized whole and flushed line-by-line so crashes do not leave partial mid-stream corruption. `Append` is thread-safe.
- **Door `capsule` records**:
  - `round-start`: `{runId, startedBy, mode}`, first record of a fresh capsule (`startedBy`: `Press` or `Restore`; `mode`: `FullRound` or `RepriceListings`; `RoundReplay.Open` also tolerates legacy `skipped` stage arrays). Pre-Round presses occur before a capsule exists, so launch mode and `RoundScope` skips (`Configuration.Round.SkippedBagVariants`) ride `round-start` and `settings.json`.
  - `reloaded`: `{runId, tornBytesCut}`, first record written on continuation after reload (`tornBytesCut`: bytes trimmed from a torn last line, or `0`).
  - `settings`: compact JSON `Configuration` written when a mid-Round save changes settings.
  - `round-end`: `{runId}`, final record of an ended Round (streams without it represent stopped/unloaded Rounds).
- **One serializer (`CapsuleWrites.Json`)**: camelCase naming, public fields included (`Vector3` as `{x, y, z}`), named NaN literals, and enums always serialized as string names (`JsonStringEnumConverter`) rather than numeric ordinals so reordered enums never silently misread older capsules.

### Begin, continue and end

- **Begin (`Capsule.Begin`)**: when `RecordRounds` is false, touches nothing and returns `null`. When true, if the standing `capsule\label.json` has the same `runId`, **continues** it (`reloaded` appended, `book.db`/`settings.json`/`label.json` preserved). Otherwise writes a **fresh** capsule into `capsule.new` (with `round-start`) and swaps it into `capsule`, deleting `capsule.old` after completion. A Round with `runId <= 0` (storage unavailable) is not recorded.
- **Single owner**: `Plugin.Recorder` (`RoundRecorder`) holds the open capsule in `CapsuleSlot`. `RoundConductor.StartRound` calls `Begin(..., Press, mode)`; `RestoreRound` calls `Begin(..., Restore, mode)`; `TeardownRound` (`CancelRound`, `EndRound`, `DismissReport`) calls `End()`; `Plugin.Dispose` calls `Close()` (no `round-end`, leaving the capsule continuable across reload). Both `End()` and `Close()` are idempotent.
- **The opening state** (`Recording/OpeningState.cs`, test-linked): immediately after `CapsuleSlot.Begin` holds the capsule (advancing `Generation`), `OpeningState.Record(Plugin.Game, Plugin.Actor, Log)` reads all 18 `IGame` domains in interface declaration order and then `IActor.Busy` through the recording doors (`Plugin.Game`, `Plugin.Actor`). This anchors `round-start` (or `reloaded` + any `settings` delta) with complete initial state so later reads record only changes. A throwing domain read logs `OpeningState.SkippedWarning` and continues; that domain records on its first successful read.
- **The resolved data center** (`Recording/DataCenterRecord.cs`, test-linked): immediately after `OpeningState.Record`, `DataCenterRecord.Record` writes one `community`/`data-center` record (`{name, refusal}`) from `UniversalisHistory.ResolveFromGame`. Only the name/refusal is written here (fetched community sales already persist in `book.db` via `GilStorage.UpsertCommunityHistory`). Treated as an answer belonging to `round-start` or `reloaded`; a throw logs `DataCenterRecord.SkippedWarning` and recording continues. Named replay boundaries:
  1. Rows cached only in memory whose write to `book.db` failed are absent from the capsule's `book.db`.
  2. Replay restores only rows fresh within `UniversalisCacheTtlHours` on the Round's clock at first ask.
  3. Fetches already in flight at Begin are absent from both `book.db` and `RecordingNetwork` (recording decision happens when `GetAsync` is called), so replay stops on `ReplayNetwork` if those IDs are requested without re-fetching after Begin.
  4. An empty answer (`{name: null, refusal: null}`, when no player is loaded yet on restore) never overrides an earlier resolved answer in `ReplaySession.DataCenter`.
- **The end's order (`Capsule.End`)**: writes `run-log.txt`, copies `book-after.db`, writes `round-end`, closes the stream, and logs the measure. `TeardownRound` calls `Plugin.RunLog.ReleaseRoundHold()` before `Plugin.Recorder.End()` so the full transcript exports. Runs on the framework thread so SQLite backup shares `GilStorage.Connection` safely.
- **The last listener** (`RoundRecorder.RecordRunLog`): subscribed LAST on `RunFlow.Completed` in `Plugin.cs` (after `_completionRecorder.Hear`, `Accountant.Conductor.OnRunCompleted`, and `StandingBookFeed.OnRunCompleted`) and unsubscribed in `Dispose`, so conductor reactions (rail ticks, halts, `RunLogWindow.AddRoundNote`) land in `run-log.txt`. `RecordingCompletionsTests.ThePluginSubscribesTheCompletionRecorderFirst_AndTheRunLogLast` verifies subscription order in `Plugin.cs`.
- **Off check**: when `RecordRounds` is off, `RoundRecorder.Begin` closes any open slot and returns without serializing settings, reading game version, or reading game state (`CapsuleTests.Off_WritesNothing_CopiesNoBook_AndReadsNeitherTheSettingsNorTheGame`).
- **The torn record**: on continuation (`CapsuleReader.ReadForContinuation`), an incomplete or unparseable final line in `stream.jsonl` is truncated, logged at Warning with its byte length, and recorded in `reloaded.tornBytesCut`. Bad lines earlier in the stream (and any bad line on non-continuation reads) fail loud.
- **The measure**: `End` and `Close` log a `[Capsule]` Info line with stream record count, stream bytes, capsule bytes, elapsed wall seconds since `beganUtcMs`, and (on `End`) `book-after.db` copy milliseconds and byte size (or failure note).

### The recording doors

`CapsuleSink.cs`, `AnswerWatch.cs`, `RecordingGame.cs`, `RecordingActor.cs`, `RecordingDice.cs`, `RecordingNetwork.cs`, `PricingRecorder.cs`, `SellListRecorder.cs`, `SaleHistoryRecorder.cs`: recording wraps the single live doors (`Plugin.Game`, `Plugin.Actor`, `Plugin.Dice`, `Plugin.Network`) and call-site doors (`Plugin.PricingRecorder`, `Plugin.SellListRecorder`, `Plugin.SaleHistoryRecorder`) around `Plugin.Recorder`.

- **Sink (`ICapsuleSink`)**: `IsOpen`, `Generation` (incremented on `CapsuleSlot.Hold`), `Append`, `Fault`. `RoundRecorder` implements `ICapsuleSink` and is initialized first in `Plugin.cs`.
- **Non-null sink enforcement**: all recorders validate their sink through `CapsuleWrites.Require`, throwing `ArgumentNullException` on null; `BoardFeed`'s sink parameter stays optional for tests and replay.
- **Named constants**: every door and kind is a constant on its recorder class.
- **Off is a pass-through**: with no capsule open, each door inspects `IsOpen` and returns the inner object/task/callback directly with zero serialization or comparison.
- **Viewer (`Recording/RecordingGame.cs`, door `viewer`)**: one `AnswerWatch<T>` per domain (`gil`, `venture-tokens`, `seals`, `bag`, `gearset-item-ids`, `retainers`, `salvage`, `board-list`, `gc-supply-tab`, `territory`, `conditions`, `windows`, `teleport-status`, `teleport-list`, `event-objects`, `player-available`, `player`, `character`). Record domains check reference equality first, then serialized JSON content equality; value domains compare by value; new generations reset watches. Shapes: `EventObjects` omits native `Address` (`{isHousing, name, position}`); `Conditions` writes `{count, set}`; `GearsetItemIds` is sorted. `Logout` (`{type, code}`) and `TerritoryChanged` (`{territory}`) record before notifying subscribers while preserving lazy hook-on-first-subscriber behavior on the inner `IGame`.
- **Actor (`Recording/RecordingActor.cs`, door `actor`)**: records every `IActor` call after the inner Actor answers (`start-pinch` `{}`, `start-recon` `{bypassFreshness}`, `open-salvage` `{}`, `reach-for-bell` `{answer}`, `stop-stage` `{stage, meltStaged, reason}`, `start-standing-batch` `{batch: [{rowKey, action}], answer}` using `BoardKeys.Listed`, `start-bell-run` `{items}`, `start-turn-in` `{items, plannedFits}`, `start-melt` `{items, allEligibleSelected}`, `travel` `{destination, answer}`, `write-ask` `{price, answer}`, `close-panel` `{confirm, answer}`, `cancel-panel-after-throw` `{}`) and records callback acts (`clear-occupancy` `{action, proceeded, refusal}`, `open-coffers` `{gains: [{itemId, isHq}]}`) before running the caller's callback. Exceptions are not recorded and propagate unchanged. `Busy` records on change via `AnswerWatch<bool>`. Live-only `LiveActor` statics stay unrecorded.
- **Dice (`Recording/RecordingDice.cs`, door `dice`)**: `roll` (`{max, rolled}`) and `roll-range` (`{min, max, rolled}`).
- **Network (`Recording/RecordingNetwork.cs`, door `network`)**: `reply` (`{url, reply: {statusCode, reasonPhrase, body}}`) or `failure` (`{url, type, message}`), thread-safe, exceptions rethrown unchanged.
- **Board feed (`BoardFeed.cs`, door `board`)**: `sell-window-opened` (`{itemIsHq}` or `{itemIsHq, itemId}`), `search-window-opened` (`{}`), `offerings` (`OfferingsBatch`), `history` (`SaleHistory`), written before handling.
- **Pricing decision (`Recording/PricingRecorder.cs`, door `pricing`, kind `pass`)**: `ItemPricingPipeline.SetNewPrice` calls `Plugin.PricingRecorder.Decide(snapshot)` (`The order rule > The pricing rule`). Records `{mode, rawName, cleanName, panel, panelAsk, item, hotKeyPrice, boardTotal, roundRunId}` BEFORE calling `PricingPass.Decide` so throwing passes still leave inputs. Omits settings/bans (in `settings.json`/`settings`), clock (in envelope), and `PassReads`.
- **Pinch sell list (`Recording/SellListRecorder.cs`, door `window`, kind `sell-list`)**: `GilTracker.SnapshotListings` passes retainer name and `LiveGame.ReadSellList()` rows (`SellListEntry`: `{iconId, rawName, quantity, priceText, slotIndex}`) to `Plugin.SellListRecorder.Seen` (`{retainer, rows}`). Change-only via `AnswerWatch`; null reads record nothing.
- **Retainer sale history (`Recording/SaleHistoryRecorder.cs`, door `retainer`, kind `sale-history`)**: `RetainerHistoryHook` converts entries to `SaleHistoryEntry` (`{itemId, isHq, quantity, totalGil, soldAt, buyer, mannequin}`) and passes `(retainerName, entries)` to `Plugin.SaleHistoryRecorder.Handed` BEFORE calling `GilTracker.ProcessSaleHistory` (`The order rule > The sale history rule`). Every hand-off records (not change-only) because processing runs per hand-off and deduplicates against storage.
- Stream format stays `1` across all record kinds.

### The choices and the completions

`ChoiceRecorder.cs` and `CompletionRecorder.cs` listen on existing seams without wrapping interfaces:

- **Choices (`choice`/`made`)**: `ChoiceRecorder.Hear` listens on `Plugin.Accountant.Choices.Made` BEFORE `ApplyChoice`. `ChoiceRecorder.SavedShape` emits `{choice, ...fields}`, replacing live `PricingItem` fields on `StageVerb` / `UnstageVerb` with `BoardKeys.Listed(...)` lane keys and defensively copying `RunMelt.Items`. Unhandled `PlayerChoice` kinds fault into the capsule without blocking the press. Pre-Round choices (`StartRound`, pre-launch bag skips) occur before any capsule is open and ride `round-start` and `settings.json`.
- **Completions (`flow`/`completed`)**: `CompletionRecorder.Hear` subscribes FIRST on `RunFlow.Completed` in `Plugin.cs`, recording `{kind, outcome, reason, facts: {desynthRunId, itemsProcessed}}` at framework-tick raise rather than `Report`.

### The fault rule

A capsule write failure never stops a Round, alters a decision, or blocks a press. Faults report to `CapsuleLog` (live, `Svc.Log`):

- Failed `Begin`: returns `null` and leaves any prior standing capsule intact; unreadable label logs Error and replaces the standing capsule.
- Failed `OpeningState` or `DataCenterRecord` read: logs Warning (`SkippedWarning`), skips that item, and continues opening the capsule.
- Failed `Append` or `Settings` record: logs Error, closes the stream, and refuses subsequent appends.
- Failed `run-log.txt` or `book-after.db` write: logs Error without closing the stream or omitting `round-end`, removes any `.new` temp file, and preserves the last valid `run-log.txt`.
- Door/Watch serialization or sink fault: calls `ICapsuleSink.Fault` (`Capsule.Refuse`) and returns the inner door's answer unchanged.
- Throwing `ChoicePoint.Made` listener: caught and logged at Error by `ChoicePoint.Make`; remaining listeners run and the choice applies.

### The setting and the cost

- **`Configuration.RecordRounds`** (off by default, under `General -> Advanced -> Recording & Replay`): checked once at `Begin`. Turning it off deletes nothing and lets an active recorded Round finish to its end.
- **Mid-Round settings saves**: `Configuration.Save` calls `Plugin.Recorder.SettingsSaved`, which appends a `settings` record whenever compact JSON differs from the last recorded settings (including `RoundConductor.PersistRound` transitions).
- **Begin and end instrumentation**: `Begin` logs `book.db` copy milliseconds and capsule bytes; `OpeningState` performs 19 door reads (`IGame` domains + `IActor.Busy`) plus `DataCenterRecord`; `End` adds `run-log.txt`, `book-after.db`, and `[Capsule]` Info stream/copy metrics.
- **Per-frame read cost**: change-only `AnswerWatch` settles quiet frames by reference equality for cached domains (`Bag`, `Retainers`, `Salvage`, `Conditions`, `EventObjects`, `Character`) and by value for scalar/value domains (`Windows`, `Territory`, etc.).

### Saved capsules

`Recording/SavedCapsules.cs` (Dalamud-free, test-linked), `Recording/GameDataFiles.cs` (live `Svc.Data.GameData` reader), and `Recording/SavedCapsuleBrowser.cs` (live Settings UI collaborator):

- **`SavedCapsuleBrowser`** (`ConfigWindow.Advanced.cs`): polls automatic and saved capsule state every 2 s (`Plugin.Clock.NowMs`), measures `GameDataFiles.Bytes()` once per session, runs `Plugin.Recorder.SaveLast()` and `SavedCapsules.Delete`, and builds `SavedCapsuleView` (`Saved`, `CanSave`, `LastStatus`, `StatusMessage`) so `ConfigWindow.DrawSavedRounds` stays paint-only.
- **Save (`RoundRecorder.SaveLast` -> `SavedCapsules.Save`)**: copies the automatic `capsule` folder whole into `saved-capsules\round-<run id>\capsule\` (write-once via `round-N.new`, never touched by `Capsule.Begin`). Refused while recording (`CapsuleSlot.Holds`), when no automatic capsule exists, or when already saved. Delete is Ctrl-armed per folder name.
- **Game data (`sheets\`)**: when `GameDataFiles.InstalledVersion()` matches `label.GameVersion` (and neither is `SavedCapsules.UnknownVersion`), `Save` copies the header and client-language (or unlocalized) `.exd` pages for every sheet in `SavedCapsules.Sheets` (every `GetExcelSheet<T>` sheet checked by `SavedCapsulesTests` plus `SavedCapsules.Followed`: `ItemUICategory`, `PlaceName`, `WarpCondition`) into `capsule\sheets\`. When versions differ, it saves without `sheets\` and states why.
- **Replay priority**: the Bench mounts a saved capsule's `sheets\` ahead of the installed game data and reports any sheets read from the installed game in replay findings; missing sheets never trigger `ReplayGapException` (which stays reserved for door reads).

### The reader

`CapsuleReader`: `ReadLabel` and `ReadRecords` (shared file stream, failing loud on missing files, stream-format mismatches, or blank/malformed lines) plus `ReadForContinuation` (truncating only a torn final line on reload continuation).

## The replay

`Scrooge/Replaying/` (every file `#if DEBUG` and verified absent from Release builds by `scripts/ship-check.ps1`; Dalamud-free and test-linked except `PricingReplay.cs` and `RoundReplayHost.cs`):

- **One session, one position (`ReplaySession`)**: loads a capsule via `CapsuleReader`, opens on index 0 (`round-start`), and advances deterministically only via `Step` and `MoveTo`.
- **Answers and moments**: Viewer domains, `Busy`, dice rolls, network replies, and `community`/`data-center` are *answers* (written after asking); board events, retainer sale histories, Actor acts, pricing passes, choices, completions, and capsule records are *moments*. `ReplaySession.Horizon` (`HorizonFrom`) ends each moment's answers at the earliest of: the next moment, a second change of an already-answered state domain, or a gap greater than 100 ms (`SameHandlingMs`) between adjacent reads.
- **The twins (`ReplayDoors.cs`, `ReplayGame.cs`, `ReplayActor.cs`, `ReplayDataCenter.cs`)**:
  - `ReplayClock`: exposes the current record's `UtcMs` / `Ms` and schedules delays in `ReplaySession.Waits`, completed inline inside `ReplaySession.Step()`.
  - `ReplayGame`: answers the latest whole state per domain at or before `Horizon`; raises `Logout` and `TerritoryChanged` when `Step` passes their records.
  - `ReplayActor`: consumes the next untaken act of the same kind, logs argument mismatches as divergences (never stops), runs callbacks (`ClearOccupancyThen`, `OpenCoffers`) with recorded answers, and serves `Busy` up to `Horizon`.
  - `ReplayDice`: consumes recorded rolls in order; stops if exhausted or out of bounds, logs divergence if bounds shape differs.
  - `ReplayNetwork`: returns the next untaken matching reply (or throws recorded failure). `SameQuestion` normalizes comma-separated numeric item-ID path segments as unordered sets, and `lookBack: true` matches earlier untaken replies when UI-driven stats asks fire later.
  - `ReplayBoard`: feeds recorded `board` payloads into `BoardFeed` and returns `SaleHistory` for banking.
  - `ReplayDataCenter`: selects `ReplaySession.DataCenter` (`community`/`data-center` up to `Horizon`) via `UniversalisHistory.DataCenterOnReplay`, falling back to `ResolveFromGame` with an Info notice when absent.
- **The stop (`ReplayGapException`)**: any unrecorded door question throws `ReplayGapException` naming door, question, Round UTC time, and record `seq`; `ReplaySession` stores the first stop across worker threads and halts stepping. Replay never records (`RoundRecorder.Begin` returns when `Plugin.Replay is not null`).
- **Not twinned**: `pricing`/`pass` and `window`/`sell-list` are replay inputs rather than answering doors; `choice`/`made` and `flow`/`completed` drive `RoundReplay`; `ItemPricingPipeline.ReplayBoardLadder` completes incomplete recorded boards from `IGame.BoardList` in place of live `BoardReadLadder` waits.
- **Switch (`ReplaySwitch`)**: `AppContext` keys `Scrooge.Replay.Capsule` and optional `Scrooge.Replay.At`, evaluated once before doors construct (`Replay?.Twin ?? live-with-recorder`).
- **Pricing check (`PricingReplay.Run`)**: walks the stream feeding `board` records, applying `settings` and `retainer`/`sale-history` hand-offs, running `ReplayBoardLadder` and `ReplaySnapshot`, deciding via `Plugin.PricingRecorder.Decide`, and verifying against recorded panel acts and `book-after.db` (`PassCheck.AgainstReceipts`). `Report.Held` holds only with zero stops, full pass and receipt matches, zero divergences, and zero unasked rolls.

## The stepped replay

`RoundReplay` (`Replaying/RoundReplay.cs`, Dalamud-free, test-linked) over `IRoundReplayHost` (`Replaying/RoundReplayHost.cs`): advances one record per `Step`, completes due `ClockWaits`, dispatches the record, and executes one framework tick (`RunFlow.Pump`, `RoundConductor.FlowTick`, `DesynthPreviewWindow.ReplayTick`; recon's stall watchdog is omitted).

- **Record dispatch**:
  - `board`: fed to `_pipeline.ReplayBoard(record)` (banking histories into replay storage).
  - `retainer`/`sale-history`: logged via `ReplaySaleHistory.Said` and passed to `GilTracker.ProcessSaleHistory` via `RoundReplayHost.HandOver` (`The order rule > The sale history rule`). Named replay limits: (1) replay does not run `GilTracker.SnapshotListings`, so `sold_after_days` keeps the item's earlier sit time (`ReplaySaleHistory.Line` logs this once at Info); (2) chat lines are unrecorded, so `TryPromotePendingSale` has no pending row and books the sale fresh (same `last_sale_prices` upsert).
  - `capsule`/`settings`: replaces `Plugin.Configuration` via `RoundReplayHost.ReadSettings` (using `OwnTypes` binder so reloaded assemblies resolve `Configuration`).
  - `pricing`/`pass`: updates `Plugin.RunLog.SetCurrentRetainer` when changed, runs `ReplayBoardLadder`, decides via `Plugin.PricingRecorder.Decide`, and runs `ApplyVerdict` and `PricingPassEnding` via `ItemPricingPipeline.ReplayPass` without chat output (`SeString.CreateItemLink` requires live client state).
  - `choice`/`made`: decoded via `RecordedChoice` and applied through `AccountantWindow.ReplayChoose` (`ChoicePoint.Make`). Under single-screen Review (`ReviewModel`), all rows render on one screen without pagination so `RoundReplay.CaseKey` and `AccountantWindow.ReplayTurnToCase` return `null`.
  - `flow`/`completed`: on `RunKind.Melt`, `RoundReplayHost.ImportMelt` copies `desynth_runs` and `desynth_yields` from `book-after.db` and publishes yields via `DesynthYieldStore.PublishYieldCaptured` before `RunCoordinator.Complete` and `RunFlow.Report` run (`HingeCommit.RefreshRoundYields` reads those yields).
- **Start and run framing**: `Press`-started Rounds call `RoundConductor.ReplayStandAtPress` to lift the restore hold; `Restore`-started Rounds stay halted until the recorded `ResumeRound` choice. `RoundReplayHost.Acted` opens Run Log runs at stage start acts (`StartPinch`, `StartRecon`, `StartBellRun`, `StartStandingBatch`, `StartMelt`, `OpenCoffers`, `StartTurnIn`) and `StageEnding` advances `ItemsProcessed` to the recorded count and calls `RunCoordinator.Complete`. Named replay limits: (1) recon and Hawk runs open at the start act rather than after live retainer-navigation delay, so their start-line minute can precede live navigation by the walk duration; (2) executor-only live read lines (coffer openings, individual melt lines, rider/standing vendor sales, turn-in seal lines) are absent from replay transcripts.
- **Melt preview on replay (`DesynthPreviewWindow.Replay.cs`)**: when `RoundConductor.MeltStaged` is true and a new non-empty `SalvageState` differs from `_replayListAtStaging`, `ReplayTick` refreshes, scans, and pre-selects the Desynth pile in one step without opening the game's salvage addon (`DrawReplayHosted`). `DesynthPreviewWindow.ReplayReadying` sets preview checks to `RunMelt.Items` and formats hand edits against `_replayPreselection` via `MeltChecks.SetToRun`.
- **Review peeks (`AccountantWindow.Replay.cs`)**: `PeekOpen(rowKey)`, `PeekClose()`, and `PeekRows()` (`Replaying/TriageWhy.cs`) let the Bench inspect Review and silent bag rows without modifying state (`ReplayApply` captures and refuses choices while a peek is open; `DesynthPreviewWindow` saves and restores checks via `PeekKeep` / `PeekPutBack`).
- **Given choices and hand-stepped mode (`hand: true`)**: given choices substitute or drop recorded choices by record `seq`. In hand-stepped mode, ungiven recorded choices pause in `Waiting` / `WaitingWords` (`ChoiceWords`) alongside `IntoTheRound` and `ReplayStep.Held`, applying live window `ChoicePoint.Make` presses via `OnPressed` (logged as matching or as departures; gaps caught in `AccountantWindow.ReplayApply`).

### What the tests prove

- **`RoundReplayTests`** (non-parallel `RunFlowHubCollection`): stream-order host dispatch, hub completion pump, picture steps, decision-log literals, determinism, given/dropped/invalid choices, unrecorded-act stop, host-exception resilience, `RecordedChoice` round-trips, legacy `WalkVerdict` / `StageVerb` decoding, single-screen Review no-page-turn check (`SingleScreenReview_NeedsNoCasePageTurns`), `Readying` ordering, and hand-stepped `Waiting` / `Pressed` / departure / unrecorded press behavior.
- **`MeltChecksTests`**: `MeltChecks.SetToRun` row matching by slot/item, pre-selection tally and hand-change lines, and refusal on missing rows, empty scans, or check-length mismatches.
- **`ClockWaitsTests`**: due-time ordering, inline execution on the advancing thread, zero/cancelled delays, and `ReplaySession` wait completion.
- **`ReplayDoorTests`**: `ReplaySession` horizon/frame cut (`SameHandlingMs`), domain shape round-trips, `ReplayActor` act matching/divergence/stop, `ReplayDice`, `ReplayNetwork` URL/set matching and look-back, `ReplayBoard`, and `ReplaySwitch`.
- **`PassCheckTests`**: receipt matching, recon adoption checks, missing/mismatched receipt detection, and decide-exception reporting.
- **`TestCapsule.cs`**: shared capsule test fixture (`FakeClock`, counting `BookCopy` backup callback, `RunLog` delegate, level-captured `CapsuleLog`, `CapsuleSlot`, read back only via `CapsuleReader`).
- **`CapsuleTests`, `BookCopyTests`, `RunLogTextTests`**: off-mode zero-read/zero-backup invariants, atomic staging/swap, `BookCopy` WAL online backup integrity, `RunLogText.Build` exact text parity, `run-log.txt` + `book-after.db` + `round-end` ordering, unload `Close` behavior, fault isolation, enum-by-name serialization, `settings` change-only diffs, `ReadForContinuation` torn-tail truncation and mid-stream rejection.
- **`OpeningStateTests` and `DataCenterRecordTests`**: `IGame` interface-property completeness against `OpeningState`, reload continuation opening reads, throwing-domain warning skip, off-mode zero reads, `HomeDataCenter.Resolve` / `DataCenterRecord` recording, and `ReplayDataCenter` fallback behavior.
- **`RecordingDoorsTests`, `RecordingActorTests`, `PricingRecorderTests`, `SellListRecorderTests`, `SaleHistoryRecordTests`, `RecordingChoicesTests`, `RecordingCompletionsTests`, `SavedCapsulesTests`**: change-only `AnswerWatch` behavior, generation resets, `EventObjects` address omission, `Conditions` / `GearsetItemIds` normalization, event relay hook/unhook order, null-sink rejections, `PricingRecorder` / `SellListRecorder` / `SaleHistoryRecorder` payloads and fault paths, `ChoiceRecorder.SavedShape` coverage, `CompletionRecorder` and `RoundRecorder.RecordRunLog` subscription ordering in `Plugin.cs`, and `SavedCapsules` write-once save, sheet copying (`SavedCapsulesTests` `GetExcelSheet` scan), version mismatch omission, list ordering, and delete safety.
- **`RecordedAgainstUnrecordedTests`**: `RecordedRoundFlowTests` and `RecordedPricingTests` prove identical decisions, stage state, and verdicts between unrecorded and recorded runs.

## The order rule

**`Scrooge.Tests/OrderRuleTests.cs` enforces nine architectural boundary rules across every `.cs` file under `Scrooge/` (excluding `bin/` and `obj/`; ECommons sits outside `Scrooge/`):** whole-line comments (`//` or `///` first on the line) are skipped, and any direct read outside a rule's named exceptions fails naming `file:line`. Every rule also asserts that zero stale exceptions remain and every exception states a reason. Beside it, **`Scrooge.Tests/CommentHygieneTests.cs`** enforces source-reading comment hygiene across `Scrooge/`: it extracts comments while skipping string and char literals and fails on dated-evolution markers, chronicle/slice/ticket/capsule tags, or narrative attributions so production comments stay crisp present-tense truth.

### The clock rule

- **What it catches**: `DateTime.(Now|UtcNow|Today)`, `DateTimeOffset.(Now|UtcNow)`, `Environment.TickCount(64)?`, `Stopwatch`, `TimeProvider.System`, `using static` / alias of those clock types, Win32 tick/time APIs (`QueryPerformanceCounter`, `GetTickCount(64)?`, `GetSystemTimeAsFileTime`, `GetSystemTimePreciseAsFileTime`), `LastUpdate(UTC)?`, `ImGui.GetTime`, `DeltaTime` / `UpdateDelta`, and `Task.Delay`.
- **Exception**: `Clock.cs` (whole file: `SystemClock`). No window animation timing exists.
- **Known gap**: line-by-line scan; a read split across two lines slips past and is caught by review. ECommons `TaskManager` (outside `Scrooge/`) keeps real time, and replay never runs executors.

### The game rule

- **What it catches**: any `Instance()` call (ClientStructs singletons), `Svc.(ClientState|Condition|Objects|PlayerState|Targets|Party|Fates|Buddies|JobGauges|Aetherytes)`, `I(ClientState|Condition|ObjectTable|PlayerState|TargetManager|PartyList|FateTable|BuddyList|JobGauges|AetheryteList)`, `GameHelpers.Player`, `Player.<Uppercase>`, and `using static` / alias of `FFXIVClientStructs.*`, `ECommons.GameHelpers.Player`, or `ECommons.DalamudServices.Svc`.
- **Exceptions**: `LiveGame.cs` (whole file: the Viewer) and `LiveActor.cs` (whole file: the Actor, whose singletons are the acts' own handles).
- **Outside the rule**: addon lookups and `Svc.GameGui.HoveredItem` (governed by `WindowRule`), and `Svc.Data` sheets (static per patch).

### The board rule

- **What it catches**: any `IMarketBoard\w*` type, `(Plugin|Svc).MarketBoard`, subscriptions (`+=`/`-=`) to `OfferingsReceived`, `HistoryReceived`, `PurchaseReceived`, `PurchaseRequested`, or `TaxRatesReceived`, and `Dalamud.Game.Network.Structures`.
- **Exceptions**: `MarketBoardHandler.cs` (whole file: the board feed's live adapter); `Plugin.cs` line `[PluginService] public static IMarketBoard MarketBoard { get; private set; } = null!;`.

### The network rule

- **What it catches**: `HttpClient`, `HttpClientHandler`, `SocketsHttpHandler`, `HttpMessageHandler`, `HttpMessageInvoker`, `WebClient`, `HttpWebRequest`, `WebRequest`, `ClientWebSocket`, `TcpClient`, `UdpClient`, `HttpListener`, and `new (System.Net.Sockets.)?Socket(`.
- **Exception**: `Network.cs` (whole file: `HttpNetwork`).

### The dice rule

- **What it catches**: `new (global::)?(System.)?Random(`, target-typed `Random? ... = new(`, `Random.Shared`, `RandomNumberGenerator`, and `using static` / alias of `System.Random`.
- **Exceptions**: `Dice.cs` (whole file: `RandomDice`), plus line-scoped non-decision timing and cosmetic exceptions:
  - `Pacing.cs`: `Click()`, `Panel()`, and `Settle(int baseMs)` (`Random.Shared` timing jitter)
  - `PinchHost.cs`: `private readonly Random _random = new();`
  - `CofferOrchestrator.cs`: `private readonly Random _random = new();`
  - `DesynthOrchestrator.cs`: `private readonly Random _random = new();`
  - `GcTurnInOrchestrator.cs`: `private readonly System.Random _random = new();`
  - `GilStorage.Ledger.cs`: `var pick = candidates[Random.Shared.Next(candidates.Count)];` (cosmetic dashboard quote pick).
- **Known gap**: timing exceptions excuse the line creating the `Random` instance; using that instance for a price/route decision is caught by code review.

### The choice rule

- **What it guards**: every player choice during a Round enters as a `PlayerChoice` through `ChoicePoint.Make` (`Plugin.Accountant.Choices`), notifying `ChoiceRecorder` on `Made` before running its body in `Windows/AccountantWindow.Choices.cs`.
- **What it catches**: calls (not `PlayerChoice.` or `record ` declarations) to `StartRound(`, `CommitHinge(`, `PauseRound(`, `ResumeRound(`, `ReLook(`, `CancelRound(`, `DismissReport(`, `FireRoundStage(`, `FireTurnInPort(`, `CancelPinchRun(`, `RuleRow(`, `DismissRow(`, or `ApplyItemRule(`; `_actions[...] =` writes; `_actions.(Remove|Clear|Add|TryAdd)(` calls; and `StartMelt(` calls.
- **Exceptions**:
  - `Windows/AccountantWindow.Choices.cs` (whole file: the applier).
  - `Windows/AccountantWindow.cs`: `_actions.Clear();` (`RoundTornDown` cleanup).
  - `Windows/AccountantWindow.StandingState.cs`: `_actions.Remove(_flagItems[id]);` (`PruneFlagItems`), the two `StageStandingLeg` assignments (`_actions[r.Item] = new StagedVerb(StandingAction.Reprice, CallClassOf(r.Item));` and `StandingAction.Vendor`), and `_actions.Remove(item);` (`ExecuteStandingBatch` / `RemoveItem`).
  - `Rounds/RoundConductor.cs`: declarations/definitions of `FireRoundStage`, `void IRoundHost.ResumeRound() => ResumeRound();`, `CommitHinge`, `PauseRound`, `ResumeRound`, `ReLook`, `StartRound`, `CancelRound`, and `DismissReport`.
  - `Rounds/RoundFlow.cs`: `FireRoundStage` definition, `FireRoundStage(stage, deck);` tick auto-fire, and `_host.ResumeRound();` wallet self-clear.
  - `Rounds/IRoundHost.cs`: `void ResumeRound();`.
  - `Actor.cs`, `LiveActor.cs`, `Recording/RecordingActor.cs`, `Replaying/ReplayActor.cs`: `StartMelt` declarations/definitions and `RecordingActor`'s `_inner.StartMelt(items, allEligibleSelected);` forward.
  - `LiveActor.cs`: `if (Plugin.PinchHost.PinchBusy) Plugin.PinchHost.CancelPinchRun(reason);` (`StopStage`); `PinchHost.cs` and `PinchRunExecutor.cs`: `CancelPinchRun` forward and definition.
- **Outside the rule**: Review row selection/refresh, the single-retainer sell-list `Reprice` button outside the Round, and non-press signal helpers. `ChoicePointTests.EveryKind_HasAnArmInTheRealApplier` verifies via source scan that every concrete `PlayerChoice` kind has a `case PlayerChoice.<Name>` arm in `Windows/AccountantWindow.Choices.cs`.
- **Known gap**: name-based call matching; routing a press through a new method name is caught by review.

### The window rule

- **What it guards**: every addon lookup, window listener, and window click on the Round's side lives in `LiveGame` / `LiveGame.<Domain>.cs` (reads) and `LiveActor` / `LiveActor.<Domain>.cs` (acts). Returned native pointers are valid only within a single step.
- **What it catches**: `(Try)?GetAddonByName`, `IsAddonReady`, `AddonLifecycle.(RegisterListener|UnregisterListener)`, `IAddonLifecycle`, `new AddonMaster.`, `new Reader[A-Z]\w*(`, `Callback.Fire`, `FireCallback(`, `GameGui.HoveredItem`, and `using static ECommons.GenericHelpers`.
- **Exceptions** (synced with `OrderRuleTests.WindowRule`):
  - `LiveGame.cs` and `LiveGame.*.cs` (partials only; helper files like `LiveGameHelpers.cs` do not match `LiveGame.*.cs`, pinned by `OrderRuleTests.AStarredExceptionNamesAFileAndItsPartials_InItsOwnDirectoryOnly`).
  - `LiveActor.cs` and `LiveActor.*.cs` (partials only).
  - `GilTrackEventListener.cs`, `ExchangeTracker.cs`, `SpecialExchangeTracker.cs`, `FareTracker.cs`, `GameStateWitness.cs` (whole files: Gil capture). `GilTracker.cs` holds no exception because `LiveGame.ReadSellList()` owns the pinch listing snapshot lookup.
  - `MarketBoardHandler.cs` (whole file: board feed adapter, whose `RetainerSell` and `ItemSearchResult` listeners arm `BoardFeed`).
  - `AutoPinchOverlay.cs` and `AutoPinchOverlayWindow.cs` (whole files: live overlays drawn on game windows).
  - `Plugin.cs`, two lines only:
    - `[PluginService] public static IAddonLifecycle AddonLifecycle { get; private set; } = null!;`
    - `var hoveredItem = Svc.GameGui.HoveredItem;` (sell-list Ban/Unban context-menu gesture).
  - `Windows/ConfigWindow.cs` holds no window-rule exception (`LiveGame.TryReadRetainerListNames()` in `LiveGame.Retainer.cs` owns the retainer list read).
- **Known gap**: capture files are excepted whole, and direct dereferences or closes on a pointer already returned by `LiveGame` match no pattern (caught by review).

### The pricing rule

- **What it guards**: every pricing pass decides through `Recording/PricingRecorder.cs` (`Plugin.PricingRecorder.Decide`), which records the snapshot before calling `PricingPass.Decide`.
- **What it catches**: `PricingPass.Decide` (call or method group), `using static`, or alias of `PricingPass`.
- **Exception**: `Recording/PricingRecorder.cs`, line `return PricingPass.Decide(snapshot);`. (`PricingPass.cs`'s declaration does not match `PricingPass.Decide`, and test code lives outside `Scrooge/`.)
- **Known gap**: name-based; wrapping `PricingPass.Decide` under another helper name is caught by review.

### The sale history rule

- **What it guards**: retainer sale history reaches `GilTracker.ProcessSaleHistory` only from `RetainerHistoryHook` (immediately after `Plugin.SaleHistoryRecorder.Handed`) and from `RoundReplayHost.HandOver`.
- **What it catches**: `GilTracker.ProcessSaleHistory` (call or method group), `using static`, or alias of `GilTracker`.
- **Exceptions**:
  - `RetainerHistoryHook.cs`: `GilTracker.ProcessSaleHistory(entries, retainerName);`
  - `Replaying/RoundReplayHost.cs`: `=> GilTracker.ProcessSaleHistory(handOff.Sales, handOff.Retainer);`
- **Known gap**: checks call sites rather than call ordering inside the hook, and would miss an indirect wrapper (both caught by review).
