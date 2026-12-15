# Scrooge machine - Routing, triage and desynth

Part of the machine doc: `CLAUDE.md` is the index and points here. Read this when a change touches the vendor classes, item rules, Review verbs, durable pull intents, or desynthesis. Cross-references name headings (`The order rule > The clock rule`) in this file, a sibling in `docs/machine/`, or `CLAUDE.md`.

## Routing and triage

### Two vendor classes at the hawk

`RoutedVendor` (the router's evidence verdict: `"Best exit."`) is distinct from `IsAlwaysVendor` (the player's config ruling: `"You always vendor this one."`). Bag Scan and Re-Look skip only `IsAlwaysVendor` because no board read can override that standing ruling. Always Vendor applies to bags only (standing listings reprice normally). Ban outranks Always Vendor if an item appears on both lists, and Ban applies in the salvage window too (banned items cannot be melted or checked by Select All).

### Item rules are bag right-clicks

Always Vendor, Ban, and their removals appear on inventory context menus without requiring any Scrooge window open. Item rules and gearset/veil checks encode HQ variants via `ItemVariant` (`+1,000,000` offset on item IDs and icon IDs), and Lumina sheet name/ID/vendor-price lookups run through cached `ItemCatalog`.

### Single-screen Review

`ReviewModel` and `AccountantWindow.Review.cs` render one workspace where Scrooge pre-picks the highest legal exit (`List`, `Desynth`, `Gc`, `Vendor`) on every bag item after Ban, Always Vendor, and Price Floor rules, with zero confidence blocking and zero page gates (`Continue` is always available).

- **Needs Eye and exit groups**: bag items whose top two legal exits sit within `RoutingReviewBandPct` (default 15%), unpriced items, and flagged or blocked standing listings float into the top amber **Needs Eye** section; remaining bag items group under `List (N)`, `Desynth (N)`, `GC Turn-in (N)`, and `Vendor (N)` with clickable score pills and override tracking.
- **Read-only past rulings**: `routing_overrides` history (`GilStorage.GetLatestRoutingRulingsWithDate`) renders strictly as read-only dated context chips and never overrides current Round math.
- **Standing verbs**: standing listings offer plain verbs (`Reprice`, `Pull & Desynth`, `Keep Listed`, `Pull & Vendor`, `Pull to Bags`). Standing rows and `@ retainer` qualifiers surface only for board-scoped flags whose `(item, hq, retainer)` lane is currently on the market; inventory-scoped bag holds never surface as standing rows and self-heal across retainers on bag passes.
- **Unified item-rule footer & cursor preservation**: Ban and Always Vendor in the Review detail footer share `ApplyBagItemRule`, which computes `ReviewModel.NextEyeSelectionAfterRemoval` before dispatching `PlayerChoice.SetItemRule` so the Needs-Eye selection advances cleanly when an item leaves Review.
- **Signal persistence (`StandingSignals`)**: `Recording/StandingSignals.cs` owns persistence for `contest_receipts`, `routing_overrides`, and `triage_flags` status updates (`actioned`, `dismissed`), keeping direct `GilStorage` writes out of Review and standing UI partials.

### Durable pull intents

Pull-for-Melt and pull-for-GC rulings persist in `pull_intents` across the retainer-to-bag boundary:

- `StandingOrchestrator` (upon pull completion) and `VendorRiderExecutor` upsert `pull_intents` per `(item_id, is_hq)`.
- Passive board refreshes remain read-only: `BagRouterService` (under `BoardCache`) reads open `pull_intents` without consuming them and applies `PullIntentSchema.ApplyRowRouting` across all matching unstacked bag copies (`FromPullIntent = true`), preserving them across `ClearPlayerOverrides` (`PullIntentSchema.ClearReviewOverrides`). `ReconRunOrchestrator.ComposeWorkSet` reads open intents read-only to keep pulled items in Recon scope, while `ListedLaneService` scores standing lanes and reconciles flags independently.
- An open pull intent is consumed only when `DesynthOrchestrator` (`Melt`) or `GcTurnInOrchestrator` (`Gc`) executes the target exit (`GilStorage.ConsumePullIntent` filtered by `expectedDestination`), or when the player explicitly overrides the exit or sets an item rule in Review (`AccountantWindow.Choices.cs` via `BoardCache.ConsumePullIntent`).

## Desynth

### The skillup color law

`DesynthSkillup.Classify(float playerLevel, int itemLevel, int maxLevel)` mirrors SimpleTweaks' color cascade using raw fractional desynth skill (`Plugin.Game.DesynthLevel`) and the cached sheet cap (`GameSafe.MaxDesynthLevel()`):

- `playerLevel >= maxLevel` (when `maxLevel > 0`) -> `Green` (zero skill-up value; `0` disables the cap check rather than painting everything Green)
- `playerLevel <= itemLevel` -> `Red`
- `playerLevel < itemLevel + 50` -> `Yellow`
- otherwise -> `Green`.

Skill-up worth prices off `SkillupWorthRed` and `SkillupWorthYellow`; `Green` adds zero skill-up gil to melt scores. The sitrep's `desynth skill` section reports the ladder cap and all eight raw class skills.

### Non-equipment desynthables enter the contest

Any `Desynth != 0` item (including fish and furnishings) enters the board scan, skill-up color gate, and route tags alongside gear (plain non-desynthable materials sit out). Non-equipment desynthables only win Desynth through the skill-up door (never through measured-yield or gear-band priors) and never feed or borrow `MeltPriorTable` gear priors (`FishRoutingTests` pins this boundary).

### The outbid clause names the write

When a skill-up melt outbids `List`, its `"Outbids what you'd write, N"` clause quotes `ListWrite.Ask`, matching the Review List cell, and emits only when `meltWorth > listScore`.

### The melt walk

Melt runs on bag items only, spanning two `SalvageItemCategory` ordinals (`MeltWalk.Equipment` = 0, `MeltWalk.Housing` = 1; armoury categories excluded):

- **Preview scan (`DesynthInventoryScanner`)**: `DesynthInventoryScanner.Scan()` reads visible rows from `IGame.Salvage` joined to `IGame.Bag` and `IGame.GearsetItemIds` (using `ItemVariant.Encode` and `DesynthSkillup.Classify`), and `DesynthInventoryScanner.ScanHiddenPile` adds queued bag variants filtered out of the active category tagged `"hidden"`.
- **Checkboxes are the contract**: `DesynthOrchestrator` melts strictly the checked selection; checked hidden rows move to `_held` and drive category walk legs that flip `AgentSalvage.SelectedCategory` + `ItemListRefresh`, resolve slots via `FindAgentIndex`, and restore the player's starting category on every exit. Zero checked hidden rows means no category flip.
- **`MeltUnreachable`**: warns only for queued pile items absent from all bags (e.g., still on a retainer).
- **Two-frame preview wait and scan**: `DesynthPreviewWindow.OpenSalvageWithPileSelected` polls `AwaitSalvageList` until `LiveGame.IsReady("SalvageItemSelector")` and `Plugin.Game.Salvage is { Rows.Count: > 0 }` (2 s `SalvageOpenGrace`, 3 s `SalvageListCeiling` scanning as-is on timeout). Frame 1 runs `Plugin.Accountant.Refresh()` and schedules `ScanOnNextFrame`; frame 2 (`ScanOnNextFrame`) runs `ScanAfterRefresh()` and `SelectMeltPile()`, raising `AccountantWindow` when inside a Round. `OpenAndScan()` checks `_scanPending` so a manual press between the two frames never scans twice.

### Desynth totals count acts

Lifecycle ETA, Run Log counts, `desynth_runs.total_items`, and `DesynthPreviewWindow` all sum stack quantities (acts) rather than slot rows; the preview displays both when they differ (`"N selected - M desynths"`).
