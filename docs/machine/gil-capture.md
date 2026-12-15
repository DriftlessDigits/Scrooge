# Scrooge machine - Gil capture

Part of the machine doc: `CLAUDE.md` is the index and points here. Read this when a change touches how gil is booked: an adapter, the door, a capture class, the gil tables, the sitrep's `captures` / `wallet` / `contests` lines, or coffer pulls (`CofferPullWatcher`, `coffer_pulls`). Cross-references name headings (`The order rule > The clock rule`) in this file, a sibling in `docs/machine/`, or `CLAUDE.md`.

## The gil capture seam

`Capture/` (pure and test-linked except `LiveSeam` and `LedgerSink`, which wire it to the gil book and plugin log) is the gil book's single front door. **Arbitration is by claim order, never by timing.** Each capture class's adapter, row shape, and edge cases live under `Gil > The capture classes`.

### The composition root and the sign-in list

`CaptureSeam` is the composition root: the sign-in list (`AdapterRegistry`, enforcing one writer per capture class; a duplicate class is refused at load with a warning and never runs), the door (`Arbiter`), and fourteen adapters signed in **in claim order** (`The claim order`, below).

### The adapter shapes

- **Line adapters**: each wraps `ArmedClaim` via `LineAdapter` with a 2 s leash (`ArmedClaim.LineLeashMs`). When the line lands first, the booking arms and claims the matching change at the wallet frame; when the wallet change arrives first, the change is held unclaimed and the line books through `Arbiter.Book`, consuming it.
- **Span adapters** (`SpanAdapter`): open to close, every witnessed wallet change inside books as its own row named for the span (row shapes under `Gil > The capture classes > The span classes`).
- **The enclosing span** (`Encloses`): the duty span (`Duty`, `duty_reward`), which never contests a change a finer adapter already owns (for example, a vendor sale inside a duty books as `vendor_sale`).

### The claim order

1. `VendorSaleAdapter` - line - `vendor_sale`
2. `TeleportAdapter` - line - `teleport`
3. `NpcPurchaseAdapter` - line - `npc_purchase`
4. `FareAdapter` - line-first - `fare`
5. `RetainerSaleAdapter` - non-wallet-backed - `retainer_sale`
6. `BoardPurchaseAdapter` - ItemSearch span + purchase line - `mb_purchase`
7. `ChallengeLogAdapter` - line - `challenge_log` (signed in ahead of spans so a line arriving first claims on its frame; inside a FATE the FATE span's overlapping claim logs a contest, while inside a duty the enclosing duty does not; a line arriving after a reward span or the door's fallback booked its change reclaims that row via `Arbiter.Reclaim`)
8. `Quest` (`SpanAdapter`) - span - `quest_reward`
9. `Fate` (`SpanAdapter`) - span - `fate_reward`
10. `Repair` (`RepairAdapter`) - span plus per-row item counts - `repair`
11. `FcChest` (`SpanAdapter`) - span - `fc_chest`
12. `CustomDelivery` (`SpanAdapter`) - span - `custom_delivery`
13. `WondrousTails` (`SpanAdapter`) - span - `wondrous_tails`
14. `Duty` (`SpanAdapter`, `Encloses = true`) - enclosing span - `duty_reward`

### The door: claims, contests and the phantom rule

- `Arbiter.Witness` offers each witnessed change in sign-in order: the first claim books, and any later non-enclosing claimant on the same change logs a **claim contest** warning naming both claimants, the amount, and the witness context, and increments `Arbiter.Contests` (reported on the sitrep's `contests` line; see `CLAUDE.md > Diagnosis (start here, always)`).
- Overlapping non-enclosing spans contest like any other adapters.
- **The phantom rule**: `Arbiter.Book` refuses and logs a warning for any wallet-backed booking that has no matching held unclaimed wallet change.
- **The reclaim** (`Arbiter.Reclaim`, called only by `ChallengeLogAdapter`; distinct from a migration re-file in `GLOSSARY.md`): when a line booking finds no held unclaimed change of its direction and amount (held changes always book first via `Arbiter.Book`), the door takes the oldest eligible row booked within the catchall wait (1 s) of the same direction and amount and renames it in place (`IBookingSink.Reclaim` -> `GilStorage.ReclaimRow`, updating `source`, `counterparty`, and `context` while clearing `retainer_name`, guarded on row id and prior `source`), logging at Information: `[Capture] reclaimed row #N from <prior> to <class> "<counterparty>" <direction> <amount> - the line <ms> ms after the <prior> row booked`.
  - **Eligible prior classes**: reward spans (`quest_reward`, `fate_reward`, `duty_reward`, `custom_delivery`, `wondrous_tails`) and the door's fallback classes (`catchall`, `retainer_transfer`). Never a line adapter's row, `fc_chest`, or `repair`.
  - **One row, same gil**: an in-place rename with no second booking, no contest counted, and no phantom check.
  - **Guardrails**: exact amount, direction, eligible class set, and the 1 s window form the complete guard. A row is reclaimed at most once, `_recent` is pruned on `Tick` and cleared on `Reset`. When nothing matches, the line arms; if `IBookingSink.Reclaim` refuses, the door logs a warning and the caller arms nothing (the gil is already booked).

### The catchall step

**The catchall is the door's last step, not an adapter**: an unclaimed change waiting 1 s (`catchallWaitMs = 1000`) books on `Arbiter.Tick` as `retainer_transfer` when `ConditionFlag.OccupiedSummoningBell` is set (`WalletChange.AtBell`), or as `catchall` otherwise.

### The feed, the frame and reset

- `GilWitness` is the feed: each wallet delta written to `gil_witness` becomes a `WalletChange` offered to `Arbiter.Witness` on that frame.
- Each frame (`CaptureSeam.Frame`), every adapter runs `Expire(nowMs)` in sign-in order, then `Arbiter.Tick(nowMs)` runs the catchall and reclaim-window pruning.
- The seam keeps no clock: every millisecond and unix timestamp passed in by `GilWitness`, `ChallengeLogWatch`, `FareTracker`, and `GilTrackEventListener` comes from `Plugin.Clock`.
- Logout and unload call `CaptureSeam.Reset()`, clearing held changes, reclaim candidates, armed claims, and open spans without booking.

### Who opens the spans

`GilTrackEventListener`, `FareTracker`, `ExchangeTracker`, `SpecialExchangeTracker`, `ChallengeLogWatch`, and `RetainerHistoryHook` open and close spans and feed lines to their adapters; none writes `transactions` directly.

### Capture replay

`Replay.Run` runs recorded `gil_witness` rows (`WalletChange`) through a fresh `AdapterRegistry`, `Arbiter`, and `ListSink`.

## Gil

### The book (`transactions`) and its one write door

`transactions` records every earn/spend; `source` names the capture class. `transactions` is retained permanently (`Retention.cs` never prunes this table). `market_city` stores the market city witnessed on chat-captured retainer sales and is empty otherwise.

- **One write door**: every row is created from a `Booking` record through `GilStorage.Book`, whose live caller is `LedgerSink.Book` (with the private `InsertTransaction` helper behind it; legacy JSON retainer-sale import in `GilStorage.cs` is the only other caller).
- Four in-place follow-up updates complete a booked row: `GilStorage.SetTeleportDestination` (teleport/fare destination), `GilStorage.SetRepairCount` (repair item count and unit price), pending retainer-sale promotion (`GilTracker.ProcessSaleHistory`), and `GilStorage.ReclaimRow` (`Arbiter.Reclaim`).

### The one registry (`GilSources`)

`GilSources` is the single ordered registry of `(Source, Label)` pairs: `GilSources.Known` projects the table in order and `GilSources.Label` resolves display names from it (falling back to the stored string), so no capture class enters `Known` without a label and the Gil window maintains no separate class list. `npc_buyback` sits outside `Known` as a display-only label so legacy rows remain readable; `catchall` reads `"Unnamed"` and `catchall_legacy` reads `"Unnamed (pre-witness)"`.

### The capture classes

- **Line classes** (`vendor_sale`, `teleport`, `npc_purchase`): `LineAdapter` subclasses (2 s leash, line-first or wallet-first); rows carry the line's timestamp and empty `context`.
- **Span classes**: book one row per wallet change inside the span.

#### `vendor_sale`

`VendorSaleAdapter` is driven by `VendorSaleLine` (`"You sell [N ][item] for X gil."`). `VendorSaleBook.Record` handles run-side Run Log entries, chat feedback, and `routing_receipts` execution stamps only; gil rows come solely from `VendorSaleAdapter`.

#### `teleport`

- `TeleportAdapter`, driven by `TeleportLine` (`"You spent X gil."`), pattern-gated across all chat kinds.
- **Completed by ZoneInit**: `GilTrackEventListener` completes teleport rows within 10 s via `TerritoryDestination.TryResolve` + `GilStorage.SetTeleportDestination` (`item_name` = territory place name, `counterparty` = `PlaceNameZone` city; residential and housing zones key on their own place name; zero updated rows logs a warning; `OnBooked` delivers the row id on either arrival order).

#### `npc_purchase`

`NpcPurchaseAdapter`, driven by `NpcPurchaseLine`.

#### `fare`

`FareAdapter` (NPC ferry, chocobo porter, airship), line-first only with a 30 s leash (`FareAdapter.LeashMs`):

- Armed by `FareTracker` when `SelectYesno` opens with a gil amount (`FarePrompt`) in a territory whose `Warp` rows carry a gil condition.
- Claims the matching drop while `BetweenAreas` is set (a later prompt replaces the candidate; a matching drop without travel is declined and logged).
- `context` records prompt, origin territory, and condition flags; destination is completed by the same ZoneInit `SetTeleportDestination` handshake as `teleport`.

#### `retainer_sale`

- `RetainerSaleAdapter` claims no wallet change; its bookings set `WalletBacked = false` and pass `Arbiter.Book` without wallet matching.
- `GilTracker.ProcessSaleHistory` promotes matching pending chat-line rows (`RetainerSaleLine`) or books fresh history rows net of tax, deduplicated on `(item, server second, quantity, gil)` (excluding `retainer_name`, which can be stale or blank outside a pinch).
- Its verbatim packet witness (`sale_witness`) and parity check (`SaleAudit`) are described under `The witnesses and the audits`, below.

#### `mb_purchase`

`BoardPurchaseAdapter` claims wallet drops inside the `ItemSearch` span (fee-inclusive, `counterparty` `"Market Board"`), paired FIFO with `"You purchase [N ][item]."` (`MarketPurchaseLine` quantity + `ItemPayload` id/HQ).

- Either edge can arrive first: a drop without a waiting line waits up to 500 ms (`BoardPurchaseAdapter.LineWaitMs`), booking as `"unknown item"` on timeout or board close.
- Wallet rises inside the span are declined.

#### `challenge_log`

`ChallengeLogAdapter` (2 s leash), driven by `ChallengeLogWatch` on `ChallengeLogLine` (`Challenge log entry "X" complete!` with no sender; progress lines never match). Driving off chat completion lines avoids depending on Challenge Log window flags that stay unloaded until the window opens.

- **Lookup**: the quoted entry name is matched on `ContentsNote` via `ChallengeLogIndex` over `GameSafe.ChallengeLogRows` (folding curly apostrophes/quotes to straight). Unknown names or names shared by multiple rows log a warning and offer nothing.
- **Claim**: claims a wallet rise equal to `ContentsNote.GilRward`. Zero-reward entries offer nothing; non-gil currency rewards (such as MGP) arm and expire unclaimed because no matching gil rise occurs.
- **Orders**: wallet-first outside spans books through `Arbiter.Book`; wallet-first already booked by a reward span or catchall/bell fallback reclaims that row via `Arbiter.Reclaim`; line-first arms ahead of spans and claims on the wallet frame.
- **Rows**: `counterparty` is the entry name and `context` is `challenge log entry <row>`; reclaimed rows preserve the prior row's gil, timestamp, direction, and `item_name`, clear `retainer_name`, and append `; reclaimed from <prior class>: <prior context>`.

#### The span classes

Span classes book one row per wallet change inside the span, timestamped at the change, direction by sign, `item_name` = span name, and `context` = witness context; readers sum the rows.

| Class | Span source |
|---|---|
| `duty_reward` | Duty enter to leave (`ContentFinderCondition` outside `Eureka`, `Bozja`, `Occult_Crescent`; enclosing span `Encloses = true`) |
| `quest_reward` | `JournalResult` |
| `fate_reward` | `FateReward` (`PreSetup` to `PreFinalize`) |
| `repair` | `Repair` window via `RepairAdapter` |
| `fc_chest` | `FreeCompanyChest` |
| `custom_delivery` | `SatisfactionSupply` (`PostSetup` until occupancy flags clear) |
| `wondrous_tails` | `WeeklyBingoResult` (`PostSetup` until occupancy flags clear) |

#### `repair`

`RepairAdapter` wraps a `SpanAdapter` and attaches item counts from `RepairLine` (`"N items repaired."` per container touched, or `"The [item] is repaired."` counting 1, matched across all chat kinds).

- **Counts and unit price**: sets `quantity` and floored integer `unit_price` (`amount / quantity`).
- **Timing**: pre-deduction lines accrue in a pending tally consumed by the next repair drop; lines within 2 s (`RepairAdapter.CountLeashMs`, even after window close) complete the booked row via `OnCountCompleted` -> `GilStorage.SetRepairCount`.
- **Uncounted rows and rises**: rows never reached by a count line keep quantity 1 and log a warning when the leash ends (`Expire` or next repair row) or at `Reset`; a pending tally at window close drops (self-repairs cost no gil); rises inside the window book as plain span rows.

#### `fc_chest`

`fc_chest` is not treated as an internal move (`GilSources.IsMove` is false): nothing tracks the Free Company chest balance, so deposits count as Spent and withdrawals count as Earned.

#### `retainer_transfer` (moves)

- Booked by `Arbiter.Tick` when `ConditionFlag.OccupiedSummoningBell` is set (`WalletChange.AtBell`, the sole bell check since `RetainerManager`'s active retainer is stale away from the bell; vendor sales at the bell still claim first via `VendorSaleAdapter`).
- Internal moves (`GilSources.IsMove` is true) move gil between tracked accounts, so they are kept for `WalletAudit` completeness and excluded from Earned, Spent, and display rollups.

#### `catchall` and `catchall_legacy`

- `catchall` rows come from the door's fallback carrying `GameStateWitness` context (recent chat line, territory, condition flags; open addons are stored in `gil_witness`).
- `catchall` is an active diagnostic queue driven toward zero; `catchall_legacy` is the closed pre-witness bucket kept in `transactions` and excluded from the active chase count and sitrep.

#### `phantom_read`

`phantom_read` holds legacy zero-read delta rows excluded from all rollups (`GilSources.IsPhantom`); `GameReads.PlayerGil()` returns null on a zero read so no new phantom rows are generated.

#### `housing`

`GilSources.Housing` has no capture adapter; the class remains in `GilSources.Known` for display and hand-filed rows.

### The witnesses and the audits

- **`gil_witness`**: `GilWitness` logs every frame wallet delta with territory, `GameStateWitness` flags, open addons, and recent chat line, and feeds `CaptureSeam.Witness`. `WalletAudit` audits `transactions` against `gil_witness` from `AuditFloorSchema.Wallet` forward (printing unexplained wallet deltas and unwitnessed book rows on the sitrep `wallet` line).
- **`sale_witness`**: `GilTracker.ProcessSaleHistory` logs every retainer-history packet entry verbatim to `sale_witness`; `SaleAudit` joins finalized `retainer_sale` rows against it to report dropped or invented sales on the sitrep `witness` line.

### `audit_floors`

`AuditFloorSchema` maintains one row per sitrep audit (`audit` -> `since` unix second). The `wallet` row is set once when the migration runs using the migration clock and never moves; pre-floor rows remain stored but are excluded from `WalletAudit`.

### The other gil tables

`gil_snapshots` + `retainer_snapshots` (balance snapshots), `venture_returns` (venture item and seal returns), and `coffer_pulls` (Materiel Container pulls with `kept_at` marking kept drops; see `Coffer pulls have two edges`, below).

### The Today line

The Gil window headline and DTR bar read `TodayNet` directly from `transactions` since local midnight (`TodayNet.MidnightOf`, gains minus losses through `GilSources.SplitRows`, including pending chat-line retainer sales). `TodayNet.DayKey` formats local calendar dates using `CultureInfo.InvariantCulture` (`yyyy-MM-dd`) so day keys align across `TodayNet`, `GetDailyChanges`, and `GetDailyCashflow` (`GilStorage.CountingHouse.cs`). Retainer balance snapshots reflect only the latest bell visit per retainer and feed balance history curves rather than daily transaction totals.

### Earned vs Spent is transactions only

- Earned and Spent on `Pulse` and `Activity` aggregate `transactions` rows only (excluding `retainer_transfer` and `phantom_read`), with no snapshot-residual income line.
- `WalletAudit` (player wallet vs `gil_witness`) and `SaleAudit` (retainer gil vs `sale_witness`) verify book completeness on the sitrep.
- `GilStorage.GetLatestSnapshotGap()` remains solely for zone-change debug logging.

## Coffer pulls have two edges

`CofferPullWatcher` pairs bag-count drops for `Materiel Container 3.0` and `4.0` (IDs resolved once via `ItemCatalog.TryResolveItemId`, polling `Bags.WholeQuantityOf` so partial bag reads never arm) with `"You obtain"` `ItemPayload` chat lines in either arrival order through pure `CofferPullMatch` (5 s `ArmWindow`). Unpaired obtain lines expire unbanked. `coffer_pulls.kept_at` records kept drops; `GilStorage.GetCofferPulls` reads the table.

## Gil Tracking is always-on

Gil tracking runs unconditionally across every install: transaction capture, receipts, true-ups, snapshots, and the board freshness clock (`RepinchFloorHours` comparing against the latest scan/pinch stamp finalized in `GilTracker.FinalizeRun`) are always enabled without a tracking toggle.
