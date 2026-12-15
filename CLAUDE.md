# CLAUDE.md - Scrooge

Guidance for Claude Code in this repo. This file is THE MACHINE doc: how the code works, workflows, and key settings. Vision, roadmap, and boundaries live in Drift's vault (`Projects/Scrooge/Scrooge - Soul.md`). Detailed subsystem specs live in `docs/machine/`, one file per area: this file holds the core every task needs plus the index, and each `**Detail:**` pointer names the file, its headings, and when to read it. Cross-references name headings (`The order rule > The clock rule`); grep this file and `docs/machine/` for targets. **Reviewed at every merge to `master`, with its docs: the commit-msg gate requires `CLAUDE.md` or a `docs/machine/` file touched, or a `docs: no impact` stamp.**

## What Scrooge Is (mechanically)

A Dalamud plugin (`net10.0-windows7.0`, `Dalamud.NET.Sdk`, AGPL-3.0) that runs one player's FFXIV market enterprise as an advisor: it reads the live market board, routes bag items across four exits (`List` / `Melt` / `GC turn-in` / `Vendor`), prices against settled sales and the live queue, and executes only what the player confirms. First law: every price written to the board is a human click, with no price prediction. Venture handling is passive return tracking and burn measurement; see `Projects/Scrooge/Scrooge - Soul.md` for boundaries and roadmap.

Commands: `/scrooge` (dashboard; `round` = the Round, `ledger`/`pulse` = Pulse tab, `log` = the Run Log transcript, `config` = settings, `sitrep` = diagnostics to clipboard), `/giltrack`. Every word subcommand accepts both singular and plural forms (`setting`/`settings`, `round`/`rounds`, `log`/`logs`, `ledger`/`ledgers`).

## Build & Test (the traps)

- **Build**: `dotnet build Scrooge\Scrooge.csproj -c Debug -p:Platform=x64` - both flags are required to avoid stale-DLL builds. Verify: `(Get-Item ...\bin\x64\Debug\Scrooge.dll).VersionInfo.FileVersion`.
- **Tests**: `dotnet test Scrooge.Tests\Scrooge.Tests.csproj` - solution-level `dotnet test` silently no-ops (restore only, exit 0).
- **Tests are linked sources** (no project reference, no Dalamud refs). A game or config static leaking into pure core breaks the test compile intentionally. New pure logic goes in Dalamud-free files linked into `Scrooge.Tests\Scrooge.Tests.csproj`.
- **Commit first, then build** - `BuildStamp` bakes the commit; a dirty build stamps `+dirty`.
- **Green tests are not a build.** `Scrooge.Tests` links pure files with no Dalamud references and never compiles the Windows/orchestrator layer, so plugin-layer compile breaks (such as visibility mismatches against `internal` types) can sit behind a green test suite. **A task is not done until the plugin compiles.** Until a build has Drift's go, any unbuilt change is named in the handoff; a symbol sweep over changed Windows-layer identifiers is a stopgap, never a substitute.
- **A plugin build needs Drift's go, every time; ask first so he can ensure he is not mid-act with the plugin.** The DLL on disk is what the game hot-loads on reload, so a live build is a live deploy. A builder agent never writes `bin\`.
- **Scratch compile** (safe any time, game running or not, never writes `bin\`): `pwsh scripts/scratch-compile.ps1` builds Debug x64 into `%TEMP%\scrooge-scratch`, prints error and warning counts plus any warning outside `ECommons`, and exits 1 if the live DLL's write time changed. Never stand in a plain `dotnet build` for it, because that writes the live DLL.
- **Ship check** (allowed any time): `pwsh scripts/ship-check.ps1 [-Base <ref>]` checks a branch against its merge-base with `books` (or `-Base`) two ways. First, it lists every changed line under `Scrooge\` outside whole-file `#if DEBUG` fences (lines inside inline `#if DEBUG` blocks are marked `[debug]`, since the game dev-loads Debug; lifted fences are named). Second, it runs the Release package check (see Git & Release for debug exclusion rules), failing if any file under `bin\` changes or any `#if DEBUG` symbol lands in the packaged DLL (`-NoBuild` gives the listing alone).
- **Worktrees do not auto-init the ECommons submodule**: run `git submodule update --init --depth 1 ECommons` or the build hits phantom errors.
- **Building a worktree's branch**: the game dev-loads the main checkout's DLL, so the branch must be checked out there. Because git refuses to check out a branch active in another worktree, run `git -C <worktree> checkout --detach`, then `git checkout <branch>` in the main checkout. `git worktree remove` refuses a worktree holding the ECommons submodule; once clean, `--force` removes it.
- Dalamud libs are expected at `%AppData%\XIVLauncher\addon\Hooks\dev\`.
- **Out of the game: the Bench**, a separate repo beside this checkout (`..\Bench`, its `CLAUDE.md`). `bench scrooge render rounds --capsule <name>` draws the real Rounds window from current source on a saved Round's capsule in the Bench's own build area, safe while in game; `bench scrooge run --capsule <name>` replays the Round step by step (decision log, screenshot per choice and stage end, transcript and receipts checked against the Round's), and `--peek <record>=...` selects a row by key, clicks, scrolls, or hovers at that record for an inspection picture without changing state (`docs/machine/decision-doors.md` > The stepped replay); `bench scrooge live rounds --capsule <name>` opens an interactive desktop Rounds window stepped by hand, logging deviations as departures (`docs/machine/decision-doors.md` > The stepped replay). None of these write into this repo, `bin\`, or the plugin config folder. Bench tool code and real capsules never enter this repo (capsules contain player character data).

## Git & Release

- **Feature branches only.** `master` (and integration branches such as `books`) NEVER take direct commits; merges to `master` are release save-points (`--no-ff` with a named message and a `<Version>` bump in `Scrooge/Scrooge.csproj`).
- **Versioning**: minor = new capability the player can see; patch = fixes and refinements, visible or not (visibility alone does not make a fix a feature).
- **No AI attribution on commits.** Plain messages in the repo's voice.
- **Dev tools never ride in the Dalamud package.** Replay code (`Scrooge/Replaying/`, every file `#if DEBUG`, plus `#if DEBUG` members on `Plugin`, `ItemPricingPipeline`, `MarketBoardHandler`, `UniversalisHistory` (`DataCenterOnReplay`), `RoundConductor` (`ReplayStandAtPress`), `AccountantWindow` (`AccountantWindow.Replay.cs`, `ReplayApply`, `PeekOpen`, `PeekClose`, `PeekRows`, `ReplayTurnToCase`), and `DesynthPreviewWindow` (`DesynthPreviewWindow.Replay.cs`, `DrawHosted` replay branch)), Debug-only maintenance controls (`ConfigWindow.Advanced.cs` `DrawMaintenanceCard`), and the inline `#if DEBUG` replay guard inside `RoundRecorder.Begin` compile only in Debug; the Bench lives in its own repo (tab selection for Settings/Dashboard uses Bench's native `igBeginTabItem` detour, with zero live or Debug tab hooks in Scrooge); real capsules never enter this repo. The recorder (`RoundRecorder`) is a player setting and ships in Release. At every merge touching replay, `pwsh scripts/ship-check.ps1` builds Release into a temp folder (never `bin\`) and scans the packaged `Scrooge.dll` for every symbol declared inside `#if DEBUG` (derived dynamically from source), failing if any appear while verifying `RoundRecorder` is present. The release workflow delegates to `DalamudPluginRepo`'s `reusable_create_release.yml`, which builds `Scrooge.sln` in Release and publishes `Scrooge/bin/x64/Release/Scrooge/*`.
- **This repo is quasi-public.** No personal names anywhere in code, comments, docs, or commits. Use "Drift" (the repo's GitHub identity) or "the player".
- **The Publication Seam: local history is private; only squashed save-points reach GitHub.** Local `master` is NEVER pushed. Each release publishes ONE `git commit-tree` squash of `master`'s tree onto `origin/master` with a public-facing changelog message, and the `v*` tag points at that publication commit rather than local `master`. A pre-publish name scan (term list in the vault runbook, deliberately not here) gates the squash. GitHub Actions delegates the tag to the upstream plugin-repo reusable workflow. Full runbook: vault `Projects/Scrooge/Knowledge/Process/Release Process.md`.

## Working Style

- Drift's one-liners are design rulings; mid-decision asides carry structural insight; plain questions are load-bearing. Read the log and the DB before asking.
- **Naming and boundary merges are maintainer rulings, never decided mid-refactor by a delegated agent** (queue them for the briefing session). Internal code names (types, members, partial files) are the session's call; player-facing names, new `GLOSSARY.md` domain concepts, and boundary merges go to Drift.
- **The Dark-Mode Rule** (governs every player-facing string): a surface states the decision and its live operands, never the configuration that produced the policy ("websites do not have an icon saying these colors are dark because you picked dark mode"). Verdict operands stay at the verdict ("under your 75 floor" keeps its 75); curve anchors, thresholds, window sizes, and knob explanations belong on each knob's tooltip and nowhere else. Delete tooltips that explain how an internal mechanism works rather than rewording them.
- Fail loud beats fail silent everywhere, even on success. Zero `TODO`/`HACK`/`FIXME` markers in the codebase. XML doc comments on public and internal methods; 2-space indent (`.editorconfig`); readability over cleverness.
- **Multi-language**: Hawk (`Put Up for Sale`) and Vendor (`Have Retainer Sell Items`, plus the `SelectYesno` buyback-dismiss dialog) context-menu and dialog text matching targets EN, while Adjust Price (`GameNavigation.IsItemMannequin`) handles EN/DE/JA/FR.

## Diagnosis (start here, always)

1. `/scrooge sitrep` - copies the full diagnostic block to clipboard; capture it before describing a problem. Key lines:
   - `footprint`: DB size + WAL size + top three tables by row count (`DbFootprint`).
   - `captures`: every gil capture class (`GilSources.Known`, unregistered sources marked `?`) with row count and age (`never` marks unexercised classes); closing `chase:` clause (or `"catchall is zero"`) tracks unattributed `catchall` rows (carrying witness `context` strings) to drive to zero via capture adapters or receipted re-files.
   - `wallet`: `WalletAudit` comparing wallet readings against `gil_witness` from the `audit_floors` `wallet` floor forward (prior witness and book rows form a closed set logged at migration time and excluded from sitrep; a database lacking that floor reads all time), targeting zero unexplained moves and zero unwitnessed book rows.
   - `contests`: `Arbiter.Contests` claim-contest count since plugin load (persists across logout; enclosing duty spans under finer claims do not count). Nonzero indicates overlapping adapters, named in `[Capture] contest:` warnings.
2. The log: `%AppData%\XIVLauncher\dalamud.log`. Task lines follow `[DBG] [Scrooge] Starting to execute task: <Name>` and `Task <Name> completed successfully` - a wedged run stops at the last `Starting` without its `completed`.
3. The DB (copy the trio; see `Storage > The database file`).

Known failure signatures (tri-state close, salvage timeout ceiling `ServerRoundTripCeilingMs`, `AgentSalvage` ~100-row truncation, demotion-by-design, evidence-phase oscillation, coffer edge order) and their fixes live in the vault's `Projects/Scrooge/Knowledge/Process/Scrooge - Failure Signatures.md`.

## Architecture

Four layers; the Orchestrator Rule and Tabbed-Window Rule govern the shape:

- any stateful multi-step process gets an orchestrator (lifecycle latch, wedge watchdog, logged failures);
- decisions stay pure functions;
- UI reads state, forwards presses, and owns no persistence side effects;
- window shells own the frame, each tab/surface owns itself, and shared grammar lives in named helpers.

The four layers, each under its heading below (with subsystem detail in `docs/machine/`):

1. **Pure decision core** - pure pricing, routing, capsule/replay doors, and utility models linked into `Scrooge.Tests`.
2. **Orchestrators and services** - task-queued executors, run coordination, item catalog, and signal/capsule services.
3. **The Round engine** - Round state machine, sequencing, persistence, and board cache collaborators.
4. **The windows** - ImGui paint and press-forwarding shells, choice points, and Bench reflection contracts.

### Pure decision core

Dalamud-free, test-linked in `Scrooge.Tests.csproj`:

- `LanePricing`: pricing spine (cheapest real seller undercut; crashers stepped within `SeatBudget`; rows past `DreamerMult` (3x) the going rate count as dreamers rather than competitors, never skipped; `EmptyBoard` fires only on zero foreign rows; going rate = age-weighted median of last 20 same-quality sales, band = weighted p25-p75; `LaneListing.From` and `LanePricing.BuyerOrder` share listing projection and buyer-purchase ordering).
- `ListWrite`: computes the spine's live List ask over banked evidence (`BoardCache.EvaluateBanked`), serving as both the Review List cell and the router's List operand.
- `RoutingRules`: four-exit router (`List`, `Desynth`, `Gc`, `Vendor`, plus `Ban`/`Hold`); shared knob defaults live once in `RoutingDefaults`, read by both `Configuration` and `RoutingConfig`.
- `DesynthSkillup` (`DesynthSkillupColor.cs`): SimpleTweaks-mirror skillup color cascade (`Red`/`Yellow`/`Green`).
- `ReviewModel`: single-screen Review model (pre-picks highest legal exit with zero confidence blocking and zero page gates, floats `Needs Eye` close calls and flagged standing rows, renders `routing_overrides` history strictly as read-only dated context chips that never override current Round math, computes live exit counts and capacity banner) and `DesynthPreviewPlan` (checked-first sort, honest yield/skillup/your-call breakdown).
- `Spine` / `FlowPlan` / `BellPlan` / `RoundScope`: round gating, bell/recon endings, and per-Round bag exclusion scope.
- `ReceiptGrading` and `ListingAccounting`.
- `Durations`: four distinct relative duration grammars (`Span`/`Elapsed`/`Ago`/`DayAge`) plus shared `Coarse`/`Clock`/`WholeDays`/`DaysAgo` helpers (ages floor to the tenth; grammar disagreements remain pinned by tests).
- `PricingPass`: pure `Decide` (`PricingSnapshot` in, `PricingVerdict` out) and `ChatVoice` (chat lines in finished words).
- `PriceFloor`, `PricingVoice`, `PaceBank`, `ItemVariant` (`+1,000,000` HQ item and icon encoding/decoding), `MoneyText` (invariant-culture gil and compact tier formatting), `ItemNameIndex` (case-insensitive name-to-ID index prioritizing marketable rows), `UniversalisQueue<TScope, TResult>` (generic debounced, scope-isolated background fetch queue with TTL cache, upload-age trust gating, and failure backoff), `RunLogSession` (pure Run Log transcript buffer, chapter banking, Round carry, and O(1) cached section/count/summary derivations), `GilHistorySeries` (pure Net Worth Curve and Daily Cashflow series scaling, retainer carry-forward, tick generation, and nearest-point lookup), `TodayNet` (pure SQL today's net gil calculation from `transactions` since local midnight), `SchemaGuards` (centralized SQLite `PRAGMA table_info` and column add/drop helpers), and the `*Schema` classes.
- `CommentHygieneTests`: automated source-reading gate in `Scrooge.Tests` blocking dated evolution markers, chronicle tags, and narrative attribution in production C# comments.
- **The capsule** (`Scrooge/Recording/`): when `RecordRounds` is enabled (off by default), `Plugin.Recorder` (`RoundRecorder`) writes a Round's opening state (all `IGame` Viewer domains, `IActor.Busy`, and `DataCenterRecord`), door inputs (`IClock`, `IGame`, `IActor`, `IDice`, `INetwork`, `BoardFeed`, `PricingRecorder`, `SellListRecorder`, `SaleHistoryRecorder`), `ChoicePoint` choices, `RunFlow` completions, `book.db`, `settings.json`, and end artifacts (`run-log.txt`, `book-after.db`) into the `capsule` folder beside `scrooge.db` so it can replay out of game. Recording never alters decisions or blocks presses (`RecordedAgainstUnrecordedTests`); enums serialize by name. `SavedCapsules` copies the automatic capsule plus game sheet files (`SavedCapsules.Sheets` and `Followed`, enforced by `SavedCapsulesTests`) into `saved-capsules\round-<run id>\capsule\`. Detail: `docs/machine/decision-doors.md` > The capsule.
- **The replay** (`Scrooge/Replaying/`, Debug-only): `RoundReplay` over `RoundReplayHost` and `PricingReplay` replay a capsule out of game record by record using replay twins (`ReplayClock`, `ReplayGame`, `ReplayActor`, `ReplayDice`, `ReplayNetwork`, `ReplayBoard`, `ReplayDataCenter`) installed at `Plugin` type init when `AppContext` `Scrooge.Replay.Capsule` is set by the Bench. Any unrecorded door question stops replay via `ReplayGapException` rather than guessing; waits advance deterministically on `IClock.Delay`. Detail: `docs/machine/decision-doors.md` > The replay.

**Detail: [`docs/machine/decision-doors.md`](docs/machine/decision-doors.md)** - The one clock; The Viewer; The Actor; The board feed, the dice and the network; The capsule; The replay; The stepped replay; The order rule. Read it when a change reads time, game state, the market board, a random roll, or the web; acts on the game; records or replays a Round; or breaks an `OrderRuleTests` gate.

### Orchestrators and services

Every stateful multi-step executor carries `RunLifecycle` terminal latching + `QueueWedgeWatchdog` and coordinates run start, completion, and cancellation through `RunCoordinator` (lifecycle stopwatch, `PaceBank.Record` updates, and `StandingReAsk` handoff outside `RunLogWindow`):

- `PinchRunExecutor` + `VendorRiderExecutor` (hosted by `PinchHost`)
- `HawkRunOrchestrator` (bell/listing)
- `ReconRunOrchestrator`, `StandingOrchestrator`, `DesynthOrchestrator`, `CofferOrchestrator`, `GcTurnInOrchestrator`, `PortOrchestrator`.

Shared services:

- `ItemCatalog`: cached Lumina `Item` name/ID resolution (backed by `ItemNameIndex`), display name formatting, and vendor sell-price lookups.
- `StandingSignals` (`Recording/StandingSignals.cs`): books contest verdicts, routed/standing override signals, and standing flag status updates outside UI code (`StandingSignalsGuardTests` forbids direct `GilStorage` calls in `AccountantWindow*.cs`).
- `SavedCapsuleBrowser` (`Recording/SavedCapsuleBrowser.cs`): throttled capsule disk polling, one-time game-data sizing, and Save/Delete orchestration for `ConfigWindow.Advanced`.

Game UI automation sequences through ECommons `TaskManager` (`bool?`: `null` = retry, `true` = done, `false` = failed); addon access uses `FFXIVClientStructs` pointers and `AddonLifecycle` listeners through `LiveGame` and `LiveActor`.

**Detail: [`docs/machine/gil-capture.md`](docs/machine/gil-capture.md)** - The gil capture seam (The composition root and the sign-in list, The adapter shapes, The claim order, The door: claims, contests and the phantom rule, The catchall step, The feed, the frame and reset, Who opens the spans, Capture replay). Read it when a change touches gil booking, adapters, capture classes, gil tables, sitrep `captures`/`wallet`/`contests` lines, or coffer pulls (`CofferPullWatcher`, `coffer_pulls`).

### The Round engine

`Rounds/` + `Board/`:

- `RoundConductor` (`Rounds/RoundConductor.cs`) + `RoundConductor.Persistence.cs`: two-mode Round state machine (`FullRound` / `RepriceListings`), talking to UI through `IRoundBoard` and owning `RoundScope` per-Round bag skips; `RoundConductor.Persistence.cs` owns durable config persistence, reload restore and stale-round retirement, legacy `Sweep` config folding, `round_runs` headers, and Look checkpointing (`RoundConductorSplitTests`).
- `RoundFlow`: test-linked sequencing engine taking `IActor`, `IGame`, `IClock`, and `IRoundHost` (implemented by `RoundConductor`), driven by `RunFlow` completion events (`RunFlow.cs` linked, `RunFlow.Reports.cs` live). Player location checks live in `RoundLocation` over `IGame`.
- `HingeCommit` (four-set commit + `AdmitGate`) and `DeckState` (per-frame banked queue).
- `BoardCache` (`Board/BoardCache.cs`): thin facade preserving `Rescanned`/`ListingsRefreshed`/`HeldFlagsRefreshed` events and `EvidenceStamp` over three collaborators (`BoardCacheCollaboratorTests`): `BagRouterService` (bag scans, routing, scope filtering, front-door checklist rows, pull-intent cache), `ListedLaneService` (standing listings, recon bank times, held flags, listed-lane exit scores, relist previews, and lazy Review market caches preserving `WarmReviewCaches` for local melt rollups without eager Universalis queueing), and `VeilIconCache` (banned/included/vendor bag icon sets).

**Detail: [`docs/machine/round-engine.md`](docs/machine/round-engine.md)** - A full fleet is an outcome, never a death; Stage lifecycle guards, Re-Look, and transcripts. Read it when changing how a bell or recon stage ends, staged Desynth recovery, Re-Look gating, or standing-batch refusals.

### The windows

Paint + press-forwarding only:

- `AccountantWindow` (shell + surface partials: `.Choices`, `.Deck`, `.Idle`, `.Review`, `.StandingState`, `.Wizard`, and `#if DEBUG` `.Replay`): hosts the Hawk Wares front-door bag checklist (`N selected (+ M vendor)`, `Select All`, `Deselect All`, quick `Ban`, Route, Qty, Last Sale) alongside `AutoPinchOverlayWindow.DrawInventoryOverlays`, single-screen Review, live stage Wizard, and Round Summary.
- `GilWindow` (shell + `.Shared`, `.ColdStart`, plus four Counting House rooms: `Pulse` [`.Pulse` + `.Goals`: Overview with Net Worth Curve default / Daily Cashflow toggle, Daily Ledger, Goals & Milestones], `Retainers & Listings` [`.Fleet`: Retainer Fleet Health, Shelf Age ribbon, listings table (`OnMarketListings`)], `Ventures & Desynth` [`.Engines` + `.Ventures` + `.Desynth`: Overview, Desynth Almanac, Venture Log], `Activity` [`.Activity`: All / Sales / By Category / Book Health]).
- `ConfigWindow` (shell + per-tab partials `.Pricing`, `.Rounds`, `.ItemRules`, `.General`, `.Advanced` + `ConfigWidgets` incl. `KeyCombo` curated hotkey dropdown): consolidated into four everyday tabs (**Pricing & Routing**, **Rounds & Retainers**, **Item Rules**, **General**) plus a collapsed **Advanced** fold under **General** (quote + posture chip masthead, mechanics behind `(?)` hovers; retainer roster read behind `LiveGame.TryReadRetainerListNames()`; write preview uses `UndercutWrite.PreviewDice`; `UndercutSelf` omitted from UI while kept on `Configuration` for JSON compatibility; `SealToGilRate` shows read-only via `SealRateDisplay` once 10+ stamped ventures are measured).
- `RunLogWindow`: thin painting shell over `RunLogSession`; transcript text uses one builder (`RunLogText.Build`, via `RunLogWindow.CopyAllText()`), shared between clipboard Copy All and capsule `run-log.txt`.
- `DesynthPreviewWindow` (+ `#if DEBUG` `.Replay`) and `BoardMirrorWindow`.
- Shared UI grammar: `CountingHouseUi`, `Format` (`Format.Hq` / `Format.Gil` / `Format.SignedGil`, alongside `RunLogVoice.Name` and `MoneyText`), `TableSort`, `TabCache`, `ScroogeColors`, `StageRail`.
- **Bench screen drawing and reflection contracts**: on a saved Round's capsule, the Bench draws `rounds` (hosting `DesynthPreviewWindow` at the melt step) and `BoardMirrorWindow`; on a copy of today's book (`--book today`), it draws `gil` (`--tab`), `settings` (`--tab`), `runlog` (alias `ledger`), and standalone `mirror`. Preserve these reflection contracts (renaming or changing signatures breaks Bench): `Plugin.RunLog`, `Plugin.GilDashboard`, `Plugin.Accountant`, `Plugin.ConfigWindow`, `Plugin.BoardMirror`, `BoardMirrorWindow.Open`, `AccountantWindow.EnsureRoundRestored`, `GilStorage.StorageAvailable`, `UniversalisHistory.PendingCount`, `UniversalisStats.PendingCount`, `RunLogWindow.CopyAllText`, and `#if DEBUG` replay hooks (`PricingReplay.Run`, `RoundReplayHost.Open`, `RoundReplay.Open`/`Step`/`RunTo`/`Session`/`Waiting`/`WaitingWords`/`IntoTheRound`/`PressHeard`, `AccountantWindow.PeekOpen`/`PeekClose`/`PeekRows`/`ReplayTurnToCase`).
- **The choice point & window doors**: every player choice during a Round is a sealed `PlayerChoice` dispatched through `ChoicePoint` (recorder listener runs first and faults never block presses; `AccountantWindow.Choices` applies choices). Addon lookups, window listeners, and clicks on the Round side stay inside `LiveGame.<Domain>.cs` and `LiveActor.<Domain>.cs` (`OrderRuleTests` enforces both rules). Detail: `docs/machine/decision-doors.md` > The order rule.

## Storage

### The database file

SQLite at `%AppData%\XIVLauncher\pluginConfigs\Scrooge\scrooge.db` (WAL mode). **Spot-checks copy the trio** (`.db` + `-wal` + `-shm`) and query the copy, never the live file. Timestamps are unix epoch seconds (`datetime(x,'unixepoch','localtime')`).

### GilStorage, migrations and retention

- `GilStorage` = connection/lifecycle facade + `GilStorage.*.cs` family partials.
- `GilStorageBootstrap` runs an ordered transaction-per-rung migration ladder (`PRAGMA user_version`), passing immutable `BootstrapOptions` and instantiating per-run runner instances (zero mutable static delegates), with fail-closed `GilStorage.Initialize` (`StorageAvailable == false` degrades windows gracefully). Migrations must be diffable; carry-overs that duplicate rather than partition create dual-state drift.
- Current schema version is the last rung in `GilStorageBootstrap.cs`; capsule `bookSchemaVersion` is checked against it, never against hardcoded doc or test literals.
- Startup retention lives in `Retention.cs` (`RetentionTests`): `gil_snapshots` (with child `retainer_snapshots`) and `market_snapshots` thin to one per day past 30 days, `decision_cache` and `round_runs`/`round_log` drop past 90 days, and every other table (including `transactions`) is append-only for life.
- `AuditFloorSchema`: stores `audit_floors` (`audit` -> `since` unix second) so `WalletAudit` starts counting from the floor written when the migration climbed rather than a literal date.

### Archive cutoffs use the migration's own clock

Migration rungs that re-file or close rows by age read the `IClock` injected into `GilStorageBootstrap.Run(connection, clock, options: ...)` at migration runtime (live `Plugin.Clock`), never a literal date, because each install climbs at its own time. Prefer a structural predicate (empty column, row state) over a date cutoff whenever one exists.

### Docs move with the code

- A commit that adds a ladder rung, table, column, writer, or reader updates the matching vault Data node (`Projects/Scrooge/Knowledge/Data/Scrooge DB - <table>.md`) and, if table ownership changed, `docs/machine/tables.md` or `docs/machine/gil-capture.md` in the same branch before merge.
- A commit that changes a workflow, knob, or strategy updates its vault Process node (and `Scrooge - Knob Registry.md` for knob changes) in the same branch.
- A commit that changes a mechanism updates its `docs/machine/` file in the same branch; a new area gets its own `docs/machine/` file and a `**Detail:**` pointer here, naming when to read it.
- **The merge gate enforces it**: a merge to `master` whose branch touched `*Schema*.cs`, `GilStorageBootstrap.cs`, or any `GilStorage*.cs` partial must carry `data-doc: <table>[, <table>]` (or `data-doc: no impact` after an actual check) in the merge message, on top of the `CLAUDE.md` / `docs/machine/` touch (or `docs: no impact` stamp).

### Which table holds which fact

**One owner per fact; read the map before proposing a new table or column.** The detailed tier (writers, readers, lifecycle, gotchas per table) lives in the vault's `Projects/Scrooge/Knowledge/Scrooge - Data Hub.md`.

**Detail: [`docs/machine/tables.md`](docs/machine/tables.md)** - Standing board, current state; Ask history. Read it when a change proposes a table or column, or reads or writes a non-gil table (`transactions` and `coffer_pulls` live in `gil-capture.md`).

**Detail: [`docs/machine/gil-capture.md`](docs/machine/gil-capture.md)** - Gil (The book (`transactions`) and its one write door, The one registry (`GilSources`), The capture classes, The witnesses and the audits, `audit_floors`, The other gil tables, The Today line, Earned vs Spent is transactions only). Read it when a change touches gil booking, adapters, capture classes, gil tables, sitrep `captures`/`wallet`/`contests`, or coffer pulls (`CofferPullWatcher`, `coffer_pulls`).

**Detail: [`docs/machine/tables.md`](docs/machine/tables.md)** - Tape and community; Rulings and flags; Runs. Read it when a change proposes a table or column, or reads or writes a non-gil table (`transactions` and `coffer_pulls` live in `gil-capture.md`).

### The receipts corpus

The receipts corpus (`routing_receipts`, `decision_receipts`, `contest_receipts`, `routing_overrides`) is append-only analysis input. Statistics over receipts cluster by decision session rather than raw row (batch rulings stamp across many rows) and weight overrides above compliant executions.

## Config & Pricing Mechanics

### The two-register constitution

**The two-register constitution** (vault: `Projects/Scrooge/Knowledge/Process/Scrooge - Learning From Rulings.md`): estimates self-regulate with evidence while past `routing_overrides` render strictly as read-only context chips in Review (zero confidence blocking, zero tier demotion); config values the player set (pegs) hold until the player changes them. Never silently override a peg; any seed that gates behavior needs a visible `ConfigWindow` knob.

**Detail: [`docs/machine/pricing.md`](docs/machine/pricing.md)** - Pricing; Board Pricing (`Dreamer line`, `Going rate and window`, `Write as List operand`). Read it when a change touches how a price is decided or written, the floor, board pricing, the board read, or run pacing (`Pacing`, `ApplyJitter`).

**Detail: [`docs/machine/routing-and-melt.md`](docs/machine/routing-and-melt.md)** - Routing and triage; Desynth. Read it when a change touches vendor classes, item rules, Review verbs and holds, or desynthesis.

**Detail: [`docs/machine/pricing.md`](docs/machine/pricing.md)** - The board read and pacing (The board read has one chain, Pacing at the bell). Read it when a change touches how a price is decided or written, the floor, board pricing, the board read, or run pacing (`Pacing`, `ApplyJitter`).

**Detail: [`docs/machine/gil-capture.md`](docs/machine/gil-capture.md)** - Coffer pulls have two edges; Gil Tracking is always-on. Read it when a change touches gil booking, adapters, capture classes, gil tables, sitrep `captures`/`wallet`/`contests`, or coffer pulls (`CofferPullWatcher`, `coffer_pulls`).

## Code-to-Docs Map

| Topic | Where |
|---|---|
| Vision / roadmap / boundaries | vault `Projects/Scrooge/Scrooge - Soul.md` |
| How Scrooge learns from rulings | vault `Projects/Scrooge/Knowledge/Process/Scrooge - Learning From Rulings.md` |
| Current pricing design (wins wherever another doc differs) | vault `Projects/Scrooge/Scrooge - Board Pricing - Design.md` |
| Pricing law summary (present tense) | vault `Projects/Scrooge/Knowledge/Process/Scrooge - Pricing Strategy.md` |
| Lane model and premium ladder spec | vault `Projects/Scrooge/Knowledge/Process/Scrooge - Lane Pricing - Design.md` |
| The Round: order, seams, durability | vault `Projects/Scrooge/Knowledge/Process/Scrooge - The Round.md` |
| Knob Registry (peg, visibility, consumers; updates ride the same commit as any knob change) | vault `Projects/Scrooge/Knowledge/Process/Scrooge - Knob Registry.md` |
| Outstanding list + carried backlog | vault `Projects/Scrooge/Scrooge - Soul.md` (Roadmap) |
| Code-health record + drift audit | vault `Projects/Scrooge/Knowledge/Process/Scrooge - Code Shine Drift Audit.md` |
| Release runbook | vault `Projects/Scrooge/Knowledge/Process/Release Process.md` |
| Every table: writers / readers / lifecycle / gotchas | vault `Projects/Scrooge/Knowledge/Scrooge - Data Hub.md` -> one node per table |
| Every workflow / config / strategy topic | vault `Projects/Scrooge/Knowledge/Scrooge - Process Hub.md` |
| Failure signatures | vault `Projects/Scrooge/Knowledge/Process/Scrooge - Failure Signatures.md` |
| Round capsule and real windows design | vault `Projects/Scrooge/Scrooge - Round Capsule and Real Windows - Design.md` (`docs/machine/decision-doors.md` documents the doors and `OrderRuleTests`) |
| Machine detail (doors, gil capture, Round endings, tables, pricing, routing and melt) | `docs/machine/*.md`, indexed by `**Detail:**` pointers above |
| Live state | newest Scrooge session log's C section in the vault |

## Agent skills

### Issue tracker

One Markdown note per ticket in the maintainer's private notes (a TaskNotes tracker), anchored on the Scrooge soul document; never GitHub Issues. See `docs/agents/issue-tracker.md`.

### Triage labels

The five canonical triage roles (`needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`) map verbatim to the TaskNotes `status` strings, plus `in-progress` and `done`. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: `GLOSSARY.md` at the repo root is the vocabulary; design rulings live in the maintainer's private notes, and the mechanism each produced lives in this file and the `docs/machine/` files it points at. See `docs/agents/domain.md`.
