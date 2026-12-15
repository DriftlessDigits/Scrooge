# Scrooge machine - Which table holds which fact

Part of the machine doc: `CLAUDE.md` is the index and points here. Read this when a change proposes a table or column, or reads or writes a non-gil table (the gil tables and `coffer_pulls` are in `gil-capture.md`). Cross-references name headings (`The order rule > The clock rule`) in this file, a sibling in `docs/machine/`, or `CLAUDE.md`.

## Standing board, current state

- `listings`: one row per sell-list slot, updated in place on pinch via `GilTracker.UpdateListingPrice` (carries no history).
- `own_listing_writes`: delta book over that baseline (`StandingBookFeed`: Hawk `listed`, rider/triage `removed`, triage `repriced`); pinch reprices do not write here because `listings` is already updated in place.
- `market_board_snapshot` / `market_events`: observed board listings (with own rows flagged `is_own`) and append-only price/appearance/disappearance events.

## Ask history

- **Ask history = `decision_receipts.decided_price`**: one receipt per pricing decision (Pinch, Hawk post, or Recon Look marked `arm_id = 'recon'`), storing the lane read (seat, cluster, crashers, band).
- **`decided_price` lifecycle by stage**:
  - **Insert (`PricingPass.cs`)**: banks the lane `Anchor` (or `CurrentListingPrice`), lane `Outcome`, and `SeatAtWrite` before floor and vendor checks run.
  - **Pass ending (`PricingPassEnding.cs`)**: trues up `decided_price` and `retainer_name` to `ListingAccounting.ListedUnitValue` (applied ask or kept standing ask on market).
  - **Recon and adoption (`CachedPost.cs`)**: Recon posts nothing, so a Look keeps its anchor and `arm_id = 'recon'` mark while `decision_cache.decided_price` stores the post-guard ask. When Hawk posts from `decision_cache`, `CachedPostTrueUp` adopts the receipt id and `PricingPassEnding` trues `decided_price` up to the posted price while clearing `arm_id` (`MarketMemorySchema.TrueUpReceipt`). Unadopted Looks keep their anchor.
- Retainer sales close matching open receipts (`FillReceiptOutcomeOnSale` -> `outcome_state = 'cleared'`, `closed_at`, grades); recurrence reprices grade passed-over receipts (`GradeReceiptsOnRecurrence`).
- `decision_cache`: freshness door for posting banked Recon decisions (`receipt_id`, `decided_price`, `banked_at`).
- Reconciling a sale to its ask compares net `transactions.amount` (after fees) against `decision_receipts.decided_price`; the ratio reflects the selling city's market tax rate.

## Tape and community

- `sale_history`: ring-kept board sale history packet per item/quality (primary lane evidence).
- `last_sale_prices`: own last sale per item/quality.
- `community_history` + `community_history_sales`: Universalis DC settled sales (secondary lane fallback).
- `universalis_stats`: home-world sale velocity and last-sale recency.
- `community_mat_prices` / `vendor_mat_prices`: melt-yield material pricing inputs.

## Rulings and flags

- `routing_receipts`: four-exit router verdict per bag item and execution outcome.
- `routing_overrides`: player routing and standing rulings vs router verdicts, written by `StandingSignals` (`Recording/StandingSignals.cs`) and linked to `receipt_id` when a matching active receipt exists.
- `contest_receipts`: standing-listing contest verdicts (`upheld`, `overruled`, `dismissed`, `held`) against flag classes, written by `StandingSignals`.
- `triage_flags`: open standing problems surfaced in Review; created and refreshed by pricing passes and `ListedLaneService`, updated to `actioned` or `dismissed` by `StandingSignals`, and closed by pass self-heal or stale-flag cleanup.
- `pull_intents`: pull-for-Melt and pull-for-GC rulings persisted by `StandingOrchestrator` and `VendorRiderExecutor`, remaining durable until consumed on `DesynthOrchestrator` / `GcTurnInOrchestrator` execution or cleared by explicit override or item rule in Review.

## Runs

- `round_runs` + `round_log`: Round headers, Look timestamps, and transcript chapters.
- `desynth_runs` + `desynth_yields`: melt act totals and captured yield rows feeding measured-yield priors.
- `market_snapshots`: per-pinch board totals.

`category_groups`, `quotes`: display configuration.
