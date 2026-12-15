# Glossary

Scrooge is one player's FFXIV market enterprise run as an advisor: it reads the real board, routes every bag item across four exits, prices honestly, and executes only what the player confirms. This is the project's vocabulary, one word per idea; skills and sessions use these words and avoid the listed alternatives.

## Language

### The enterprise and its eras

**Scrooge**:
A Dalamud plugin that runs one player's market enterprise as an advisor, never as an autonomous trader. It sheds the player's load one era at a time.
_Avoid_: the bot, the market bot

**Era**:
One of the three enterprise ages: Collector (keeps the books), Advisor (sorts bags and prices listings), and Economist (runs the counting-house).
_Avoid_: version, phase (for the product arc); era (for the tape)

**The first law**:
We earn what we make - real goods, honestly priced against real lanes, every board price a human click. Any change that makes the gil less earned is wrong even if the number goes up.
_Avoid_: the prime directive, the golden rule

**The two-register constitution**:
Estimates and confidence self-regulate as evidence banks; pegs hold until the player moves them. The machine shows the evidence beside the peg and never moves the peg itself.
_Avoid_: auto-tuning, self-learning config

**Peg**:
A config value the player sets, which holds until the player changes it. A verdict whose deciding number is a peg carries the peg's certainty, not an estimate's sample count.
_Avoid_: setting, default, seed

**Knob**:
Any player-facing config surface, catalogued with its desired truth in the Knob Registry. A seed that gates behavior must have a visible knob.
_Avoid_: option, toggle, flag

**The dark-mode rule**:
Every player-facing string states the decision and its live operands, never the configuration that produced the policy. Thresholds and curve anchors live on the knob's tooltip and nowhere else.
_Avoid_: config recital, explainer text

**Receipt**:
The banked record of a decision and what the market handed back - a decision receipt per ask, a routing receipt per bag verdict, a contest receipt per answered flag - the evidence that lets a threshold indict itself later. Also the house word for the file, log line, or data row that backs a claim.
_Avoid_: log entry, audit record

### Pricing and the lane

**The tape**:
Settled sales for an item on this world, the past-tense truth. It is data for judging the board - whether a cheap row is real, what an empty board should ask - never a guarantee of what the next buyer pays, and never the price while sellers stand on the board. A listing never prices anything.
_Avoid_: history, sales data, the yardstick

**The board**:
The live listings for an item, the present-tense claims and the terrain. The board is for positioning; it is never the evidence of what clears.
_Avoid_: the market, the MB (in prose)

**The lane**:
The read of the window - the going rate, the band, the velocity, and the sample count - that the pricing spine judges the board's cheap rows against. In code it is the model object; in prose prefer the going rate and the band.
_Avoid_: the average

**The going rate**:
What the item sells for lately - the middle of the window, each sale weighted by age and nothing else. It judges cheap rows and prices an empty board; it never sets the number while sellers stand on the board.
_Avoid_: the median (in prose), the lane median, the anchor, the estimate

**Window**:
The item's last twenty same-quality sales, every one voting on the going rate, weighted by age and nothing else (a sale's vote halves every half-life; the half-life is a peg). Counted in sales, not days, so a fast mover's window is this week and a slow mover's reaches back a season.
_Avoid_: regime, segment, era, electorate

**Band**:
The range the middle half of the window's sales land in, printed as "sells 3,000-4,200." A narrow band means the sales agree; a wide one means the machine trusts itself less.
_Avoid_: confidence interval, spread (the band's width is the spread)

**The line**:
The band's upper edge - the top of demonstrated clearing. It is where an empty board lists, and where the ask goes when no competition stands.
_Avoid_: the median, the target

**Ask**:
A standing listing of ours on the board, at the price we wrote. Ask history is the record of every ask decided.
_Avoid_: listing (for our own rows), post, offer

**Seat**:
Our price rank on the board - the count of strictly cheaper rows plus one. A matched ask is still seat 1; the seat exists to say when someone is cheaper than us, not to model tie order.
_Avoid_: position, rank, slot

**Crasher**:
A listing racing below where anything clears, alone or as a small group, separated from the real line by daylight. The machine steps over crashers; they sell out and vanish.
_Avoid_: bait, lone crazy, outlier, undercutter

**Competition**:
The cheapest real crowd on the board - several sellers agreeing on a neighborhood. Agreement is the market; the ask cuts in just under it.
_Avoid_: the pack (as a mechanism), rivals

**Dreamer**:
A listing asking past the dreamer line - more than three times what the item sells for lately. Not a competitor: it is counted and named, left out of the crowd our seat is judged against, and stays in line where the pricing spine may cut in front of it.
_Avoid_: wall, overpriced row, unreachable row, flagged row

**The gap test**:
The rule that a crasher may only be stepped over across daylight - the row above the pack must stand more than a quarter over the pack's top. No daylight means one continuous queue, and the queue is the market.
_Avoid_: outlier detection, cliff scan

**The step test**:
The whole judgment of whether the cheapest row is a real seller, said plain: a cheap row is stepped only when it stands apart from the queue (daylight, and the sellers behind it outnumber the cheap rows), or when it is alone and under half of both the row behind it and the band's floor; never when our own standing ask sits beside it; and never deeper than the seat budget. The step judgment is the law's one use of history.
_Avoid_: outlier logic, crasher detection, the A11 judgment (in prose)

**The write**:
The price Scrooge would list an item at today - one gil under the cheapest real seller, or the going rate's top on an empty board - derived from the banked board read the way the pricing spine derives it. Review's List cell shows it, the router scores List off it, and the relist preview uses the same write with our standing ask in the queue. The witnesses - your own sale, the Look, the DC - are asides under it, never the headline.
_Avoid_: would-write, List price, honest ask (in prose)

**Write style**:
The player's peg for how the undercut lands - FixedAmount, GentlemansMatch, CleanNumbers, or Humanized - applied inside the seat the lane picks.
_Avoid_: undercut mode (in prose), rounding rule

**The evidence ladder**:
The order the going rate's sources are consulted in when the item's window is thin - this world's sales in the item's quality, then the DC's sales as the substitute, then the other quality adjusted by the premium, then hold. Borrowed evidence fills a silence and never outvotes a local sale; local outranks DC everywhere. It orders the going rate's sources only; the write sets the List score.
_Avoid_: witness ladder, fallback chain

**The floor**:
The lowest legal ask - the greater of the player's minimum and the mode floor. The floor is about ask legality, never item worth.
_Avoid_: minimum price, worth floor

**Binding floor**:
Whichever of the two floor pegs bites, named in every sentence that refuses an ask. One floor law, one calculation.
_Avoid_: effective floor, applied minimum

**The one floor law**:
An honest ask that cannot clear the floor means no legal listing exists - List sits out and the other exits compete. Nothing is ever clamped up to a floor. Run Log and chat copy report the refusal in plain English naming the market price and binding floor (e.g., "Market price (29g) is below your 75g minimum.").
_Avoid_: floor clamp, price floor enforcement

**Doman mode**:
The floor mode where the Doman Enclave pays double vendor. Under it a refused item never auto-vendors - melt and GC compete, else the item holds with its reason spoken.
_Avoid_: enclave floor, 2x mode

**The dreamer line**:
The 3x line: the multiple of the going rate past which a row is a dreamer. It counts and names rows and bounds the competitor census; it never moves a price and never empties a board.
_Avoid_: lane ceiling, upward cap, 3x rail, the flag line

**Grading**:
What each pinch does to the previous ask - sold is a pass, sat while others sold cheaper is a miss, sat while the line shrank is on track, sat in a dead market is no grade. The pinch is the cadence.
_Avoid_: scoring (that is the router), evaluation

### Exits and routing

**Exit**:
One of the four fates a bag item can take - List, Desynth, GC, or Vendor. Exits compete on score; there are no worth-floors.
_Avoid_: route, destination, action, disposition

**List**:
The exit that puts the item on the board at the write. It scores off the write - the price the spine lists at today - and sits out when no legal listing exists or the spine holds.
_Avoid_: sell, post, MB

**Desynth** (code: `Melt`):
The exit that desynthesizes an item for its yields and skill-up value. Bags-only. The UI speaks "Desynth" everywhere; code symbols and storage tables spell the exit `Melt`.
_Avoid_: salvage (in player UI)

**GC**:
The exit that turns the item in to the Grand Company for seals through Expert Delivery, gated by the seal wallet's room and scored on the venture-stock curve.
_Avoid_: churn, turn-in (alone), expert delivery (alone)

**Vendor**:
The exit that sells the item to an NPC at the counter. Two classes share the word - a routed vendor verdict ("Best exit.") and the player's Always Vendor ruling ("You always vendor this one."). Standing items pulled and vendored from Review record "Pulled & vendored from Review."
_Avoid_: NPC sale, shop

**The router**:
The pure four-exit decision that scores every bag item and names a verdict with its confidence. Its receipts accumulate as write-only evidence for later analysis.
_Avoid_: the classifier, the sorter

**Verdict**:
The router's answer for one item - the winning exit, the runner-up, the reason, and the confidence it rides on. A verdict can carry a dead-heat mark when two exits tie inside the review band.
_Avoid_: recommendation, suggestion

**Review verdict** (code: `RoutingVerdict.IsReview`):
The verdict state (`RoutingRules.cs`) for an item the router flags for player attention in `Needs Eye` - two exits inside the review band, a thin desynth lead, a `List` write carrying a spine doubt branch, or missing local evidence. Scrooge pre-picks the highest legal exit and surfaces the row with the router's reasons. Not an exit.
_Avoid_: uncertain, overruled

**Ruling** (on a routed item):
The player's answer for one item - a Review row decided, or an exit chosen against the router's verdict. A routing receipt's overrule mark (`player_overrode`) records either, so it means "the player decided this item", not "the player disagreed".
_Avoid_: overrule, when the player agreed

**Skillup door**:
The only way a non-equipment desynthable (fish, furnishings) can win Melt - the skill-up worth off its color. Such items never feed nor borrow the gear band priors.
_Avoid_: skill route, training exit

**Ban**:
The standing item rule for "never" - the router, recon, melt, and the bell all refuse the item until the ban is removed. Ban outranks Always Vendor.
_Avoid_: blacklist, exclude (standing), ignore list

**Always Vendor**:
The standing item rule that sends a bag item straight to the counter - a config ruling no board read can move. Bags only; listed copies reprice normally.
_Avoid_: auto-vendor, vendor list

**Item rules**:
Ban and Always Vendor together - set and cleared from any inventory right-click, no window required.
_Avoid_: item settings, hawk settings

**Skip**:
The per-Round bag exclusion - "not this time." A skipped item is excluded from the Round's bag scan and routing; `RoundScope` clears on Round teardown (`TeardownRound`) so pre-launch skips set ahead of `StartRound` apply to that Round while each new Round starts with an empty scope and skips never carry across Rounds.
_Avoid_: exclude, pause, soft ban

**Scope**:
The set of bag items a Round considers - everything in the bags by default, less the skips. Scope is an input filter, not a fifth exit.
_Avoid_: whitelist, inclusion list

**Veil**:
The color overlay on the game's own inventory icons that reads an item's standing - green include, red ban, yellow always vendor, nothing for a skip this Round.
_Avoid_: overlay, badge, tint

**Hawk Wares**:
The pre-Round bag checklist on the idle Rounds front door (listable items and routable gear) - item, route hint, quantity, last sale, one checkbox per row to configure per-Round `Scope` and quick `Ban` rules.
_Avoid_: inventory preview, sell list

### The Round and its stages

**The Round**:
One press that runs the market errand in one of two modes: **Full Round** (Listings, Bag Scan, Review, Desynth, Retainers, GC Turn-in) or **Reprice Listings** (Listings, Review if flagged, Retainers for standing actions). Stages fire when their preconditions hold, prompting only for travel and Review.
_Avoid_: sweep, run (for the whole errand), cycle

**Pinch**:
The Round's board read at each retainer - re-baseline every standing listing, reprice, and grade the previous ask. The pinch is when the machine can see again.
_Avoid_: scan, rescan, refresh, price check

**Recon**:
Bag Scan's read-bank-cancel pass - every listable item walks through a real board read, the pricing spine banks a decision, and the panel closes with nothing posted.
_Avoid_: dry run, preview listing

**Omitted**:
A stage the Round counts as done without running it, saying why once in the transcript - such as Bag Scan (`Recon`) at a full fleet, which has no sell panel to read a board through. An omitted stage leaves nothing a run would: no Look, no banked price.
_Avoid_: skip (that is the per-Round item exclusion), bypass (a pricing word), waived

**Look**:
One banked recon read of an item's live board - real evidence, never a standing ask. The hawk posts from a fresh Look and Review shows it as context, while the router scores `List` from the write derived off that board read.
_Avoid_: recon result, cached price

**Look-age**:
How old a banked Look is, spoken wherever the Look is spent - in Review, on the resume line, and in a verdict's caveats.
_Avoid_: cache age, staleness

**Freshness window**:
The one number that says a Look is fresh enough that recon has no work for it and the hawk may post from it. An older Look pays the full board read; a stale post never fires blind. The board's own re-pinch clock is a separate thing, the freshness gate.
_Avoid_: cache TTL, expiry

**Re-Look** (UI label: `Re-scan`):
The action that reopens Review, discards `HingeCommit` snapshots, clears the Look checkpoint, and sends the Round back to Bag Scan (`Recon`) so every board is read again while prior rulings persist; the next `Continue` takes fresh snapshots.
_Avoid_: refresh, redo

**Review** (code: `Triage` / `HingeCommit`):
The single-screen Round decision workspace (`ReviewModel`, `AccountantWindow.Review.cs`): `Needs Eye` at top for close calls, unpriced items, and flagged standing listings; grouped `List`, `Desynth`, `GC Turn-in`, and `Vendor` sections below with clickable score pills and live exit counts; an inline detail panel showing item facts, read-only dated past rulings, Market Snapshot, and reversible standing actions (`Reprice`, `Pull & Desynth`, `Keep Listed`, `Pull & Vendor`, `Pull to Bags`); and a top action bar (`Continue ->`) that commits the plan. `HingeCommit` is the code term for that commit boundary (taking the four admission snapshots for gate joiners, routed bell rows, desynth rows, and GC turn-in rows), and `StandingSignals` handles standing DB writes for routing rulings, contest verdicts, and standing flag status updates.
_Avoid_: the walk, multi-page triage, approval step

**The bell**:
The summoning bell visit - and the Round stage (`Retainers`): list, reprice, pull-and-vendor, one visit chain. The bell flag is the only test that we are at one.
_Avoid_: retainer stop, bell run (for the visit)

**Hawk**:
The bell-side listing run (`RunMode.Hawk`) that posts bag items to the board, pairing with the **Hawk Wares** bag checklist on the idle Rounds front door (and live inventory veils when bags open).
_Avoid_: lister, auto-sell, standalone hawk window

**Standing**:
The reprice leg over listings already on the board, walked on its own queue. "Standing" also names anything already on the board - a standing ask, the standing book.
_Avoid_: reprice run, relist

**Vendor rider**:
The pinch's opportunistic leg that pulls and vendors player-staged rows at a bell it is already visiting, instead of waiting for the Bell stage. A human stages them; the machine is not answering for itself.
_Avoid_: auto-vendor, pinch vendor

**Melt walk**:
The melt stage's preview and run - the salvage list scanned including the hidden pile, checkboxes as the contract, exactly the checked set melted, the player's category restored.
_Avoid_: desynth run, salvage pass

**Hidden pile**:
Bag items the game's salvage window filters out of view under another category, rendered in the preview as real rows tagged hidden.
_Avoid_: filtered items, invisible rows

**Rounds** (code: `AccountantWindow`):
The Round window - compact horizontal top stepper chips, top action bar during Review or Halt, full-width active stage or two-pane Review workspace, and a post-Round Summary completion screen (`Done` button and clickable `Board Mirror` highlights).
_Avoid_: the wizard (in player UI), the desk

**Run Log** (code: `RunLogWindow`):
The Round's searchable, filterable transcript pop-out (`All` / `Changes` / `Warnings` / `Skipped`, collapsible stage sections, stage summary dividers, `Copy All`, and a top amber `Needs Review` strip while paused at Review), opened via `/scrooge log` (while `/scrooge ledger` opens the Gil Dashboard's `Pulse` tab).
_Avoid_: the Ledger (for the run transcript)

**Resume**:
The one door back into a Round parked after its Look completes; the resume line says how old the Look is. A Round parked past the staleness ceiling retires rather than resuming.
_Avoid_: continue (that is the Review commit press), restore

**Wedge**:
A run stuck mid-task with no progress - caught by the watchdog every orchestrator carries, so a run that dies, dies loudly. The last "Starting" without its "completed" is the death point.
_Avoid_: hang, stall (as a noun), freeze

### Review and standing actions

**Dismiss**:
The standing-listing ruling (`Keep Listed`) that clears a flag against a standing ask on `Continue`, keeping the listing as-is.
_Avoid_: ignore, close

**Contest**:
A flag raised against a standing listing that the player answers - upheld, overruled, dismissed, or held. The receipts grade the flag class.
_Avoid_: dispute, alert, claim contest (two adapters claiming one wallet change)

**Claim contest**:
Two adapters claiming one wallet change. The first claim stands and books; the second is a loud log line naming both claimants, the amount and the witness, and the sitrep's `contests` line counts them since the plugin loaded. The duty span answering under a finer claim is not one.
_Avoid_: contest (a flag against a standing listing), collision, double claim

**Crasher seat**:
The flag raised when a pinch holds an ask and our own seat reads as the crasher the spine would step over on anyone else's board.
_Avoid_: self-undercut, below-lane warning

**Pull intent**:
A pull-for-Desynth (`Melt`) or pull-for-GC (`Gc`) ruling that survives the item's crossing from retainer to bag, passive board refreshes, and Round boundary resets until executed (`Desynth` / `GC Turn-in`) or explicitly overridden in Review. In scope by definition - the ruling that pulled it keeps it in `RoundScope`.
_Avoid_: staged pull, pending pull

### The books and gil capture

**The books**:
Every gil event captured and named, kept in one append-only `transactions` table across both earned and spent sides of the ledger.
_Avoid_: income tracker, expense log, the ledger

**Capture**:
One named way gil enters or leaves the wallet - retainer sale, vendor sale, teleport, fare, repair, duty reward, and the rest of the coverage map - with the one adapter that books it.
_Avoid_: tracker (the mechanism, not the class), source (in prose)

**The door**:
The one way into the gil book. Every row enters as a booking under the same rules: the first claim books, a wallet-backed booking with no witnessed wallet change is refused, and a change nobody claims within one second books as catchall.
_Avoid_: the writer, the insert, the block

**Arbiter**:
The door as the code names it. It offers each witnessed wallet change to the adapters in sign-in order and enforces the door's rules; nothing in it reads a clock, so every rule replays from recorded witness rows. Say "the door" in prose.
_Avoid_: dispatcher, router (that is the four-exit router), event bus

**Adapter**:
The one writer of one capture class, behind the door. It signs in at load naming its class - a second adapter naming a claimed class is refused and never runs - answers "is this wallet change mine?", and never writes the book itself. Line adapters claim off a chat line or a prompt; span adapters claim every change inside a span.
_Avoid_: tracker (direct book writer), handler, listener

**Claim**:
An adapter's answer that a witnessed wallet change is its own, carrying the booking it would make. Adapters are asked in sign-in order and the first claim books. A line that lands before its wallet change arms a claim; one that lands after books through the door, which consumes the held change.
_Avoid_: match, block

**Span**:
A stretch an adapter declares its own - a window open to close, a duty enter to leave - claiming every wallet change inside it, one row per change named for the span; readers sum. The duty is the one enclosing span: it names only what no finer adapter claimed.
_Avoid_: window diff, block, net row

**Booking**:
The one record a transactions row is born from - class, direction, amount, item, counterparty, the witness context, and whether the wallet must back it. A retainer sale is not wallet-backed; every other booking is.
_Avoid_: insert, entry, transaction (that is the row)

**Catchall**:
The unnamed bucket a wallet change falls into when no adapter claims it within one second - the door's last step, never an adapter. It is a queue, not a class, and reads zero: every row is chased into a writer or a receipted re-file.
_Avoid_: untracked, other, miscellaneous, unknown

**Chase**:
The work of naming one catchall row - reading its witness and writing the capture that should have caught it, or re-filing it with a rule the data proves written into the row. Shape-only guesses never qualify.
_Avoid_: cleanup, triage (that is Review)

**Reclaim**:
The door's live step that renames a row it books when a chat line names that change a moment later - a Challenge Log payout booked by the FATE, quest, or duty span on its frame, or by the catchall or the bell rule when the line lags past the one-second wait. Same row, same gil, the line's class; no contest and no second booking. Differs from a re-file, which is a schema migration rung moving stored rows by a rule the data proves; a reclaim happens live as the line lands, to one row from the last second.
_Avoid_: re-file (the migration rung), rebook, correction

**Witness**:
The raw record beside the book - every wallet change on the frame with the game state around it, and every retainer sale packet verbatim. The wallet witness is also the door's feed: each change it records is offered to the adapters on that frame. The sitrep's audits join each witness to the book and print what the book missed and what it invented, both owed zero; the wallets are the check on the book, not a row in it.
_Avoid_: raw log, debug table

**Moves**:
Gil changing accounts without being earned or spent - wallet to retainer, retainer to wallet, the FC chest. Booked in `transactions` for audit completeness and left off earned and spent totals (`GilSources.SplitRows`).
_Avoid_: transfers (in prose), deposits

**Pulse** & **Activity**:
The Gil Dashboard's summary and transaction rooms (`GilWindow`). **Pulse** covers `Overview` (`Net Worth Curve` / `Daily Cashflow` toggle, KPI summary, and category/item breakdowns), `Daily Ledger`, and `Goals & Milestones`. **Activity** covers `All`, `Sales`, `By Category`, and `Book Health`. Both rooms sum recorded `transactions` only, keeping internal moves off both earned and spent totals.
_Avoid_: income/expense, P&L, cash flow

**Today line**:
The headline number on the Gil Dashboard and DTR bar - reads `TodayNet` from the book since local midnight (`TodayNet.MidnightOf`), summing gains minus losses (including pending chat-line sales) and formatting day keys and signed gil amounts with `CultureInfo.InvariantCulture`.
_Avoid_: daily net, today's gil

**Standing book**:
The value of everything currently listed on the board at our asks - shown beside the net line as context, never summed into it.
_Avoid_: inventory value, stock value

### Board and evidence

**Board read**:
Any complete read of an item's live listings and history through the one chain every price-deciding door shares - whole-board completion, honest retry windows, never-answered means hold.
_Avoid_: scan, fetch, poll

**Decision receipt**:
One banked record per pricing decision carrying the whole lane read - seat, cluster, crashers, band - and later the market's grade. The ask history.
_Avoid_: price log, pricing record

**Slow mover**:
An item whose tape is sparse and whose ask sits for weeks - a long-window lane, not "no data." Slow-mover repricing uses the long-window lane.
_Avoid_: dead item, no-data item

**The sitrep**:
The one diagnostic block, copied to the clipboard, that leads every bug report - footprint, captures, chase count, witness and wallet audits, claim contests, desynth skills. Paste it before describing a problem.
_Avoid_: debug dump, status report

**The one clock**:
The plugin's single answer to "what time is it" - the wall time and a steady millisecond count - read by every pricing, routing and Round decision and handed to the capture seam. Live it is the system clock; in tests and replays it is a fake, so a decision judged at a recorded time gives the same answer.
_Avoid_: the seam clock, system time, now (as a source)

**The Viewer**:
The one way Scrooge looks at the game - bags, retainers, the wallet and tokens, gearsets, where the player stands. It only looks; nothing it does moves the game. Live it reads the game; in tests and replays a recording stands in for it, so a decision made on recorded facts gives the same answer.
_Avoid_: the game door, the door (that is the gil book's), reader (that is the person at the window)

**The Actor**:
The one way Scrooge moves the game - every press, menu pick, retainer opened, item listed. The Viewer's partner: the Viewer looks, the Actor acts, and in a replay the Actor says what it would have done instead of doing it. It works at the stage level - start the pinch, open the coffers, travel, write the ask - and the executors behind it keep their steps; the clicks those steps make on the game's windows live in the Actor's live-only partials, one per window domain, never on the replayable surface.
_Avoid_: the hands, agent (the game's own word for the object behind a window)

**The flow**:
The part of the Round that moves it along - fire a stage, hear it finish, offer the next. It is the same code live, in tests, and in replays: handed the Actor, the Viewer, and the clock, it runs the Round's stages against whatever completes them, so a test or replay drives a Round by reporting each stage's end. In code it is `RoundFlow`, and what it asks of its surroundings - saving the Round, the transcript, the taskbar, the bell's name - is its host (`IRoundHost`, implemented by `RoundConductor`). Where the player stands is answered by its own Viewer through `RoundLocation`.
_Avoid_: the run flow (that is the completion hub, `RunFlow`), the conductor (it owns the Round; the flow is the part that moves it)

**Player choice**:
One press the player makes during a Round, as a value (`PlayerChoice`) rather than a click - start Full Round or Reprice Listings, fire a stage, commit Review, pause, resume, Re-Look, end, dismiss the report, travel, rule a Review row, stage or unstage a standing action, Keep Listed, set an item rule, run Desynth, or cancel a pinch. Replaying a Round out of game reproduces the run when given the same choices in the same order.
_Avoid_: click, input

**Choice point**:
The one place a player choice enters. It tells its listener first - the recorder seam - and then applies the choice; any press bypassing it fails the order rule. In code it is `ChoicePoint`, and its applier is `AccountantWindow.Choices`.
_Avoid_: the dispatcher, the event bus

**Capsule**:
One Round's recorded inputs, choices, and completions - what the Viewer, the board, the dice, and the web answered, every player choice, and every stage's end - plus a copy of the book and settings at its start and, from its end, the run log as Copy All gives it and the book as the Round left it, kept beside the book so the Round can be replayed out of game. Pricing pass inputs and the pinch's sell lists are recorded among those inputs. Only the last recorded Round's capsule is kept on its own - the next recorded Round replaces it - and a Round writes one only when the player enables Round recording; a capsule worth keeping becomes a Saved capsule. In code it is `Recording/Capsule.cs`, held by `Plugin.Recorder`.
_Avoid_: recording (the act, not the thing), snapshot (the pricing pass's inputs), save file

**Saved capsule**:
A capsule the player keeps: the last recorded Round's capsule copied whole into its own folder beside the book (`saved-capsules\round-<run id>`) so no later Round replaces it, together with the game sheet data the Round's logic reads so a replay sees the same item names and vendor prices. Saved and deleted one at a time in the settings Recording section. In code it is `Recording/SavedCapsules.cs`.
_Avoid_: snapshot (the Bench's own copy of a run's inputs), backup (the book's copy inside a capsule)

**Play-through**:
One partner stepping a saved Round out of game as the player, making their own choices and asking of each screen why a thing shows where it does. It leaves a read.
_Avoid_: the walk, a replay (the machinery a play-through runs on), a review

**The window rule**:
Every look at, listen to, or click on a game window on the Round's side goes through the Viewer's live side (reads) or the Actor's live side (clicks and listens), so every window the Round depends on is met in one place. Gil capture's window watching sits outside it because it belongs to capture rather than the Round. Enforced by the order rule.
_Avoid_: the UI rule, the addon rule

### Build and ship

**Save point**:
A merge to master - a named, no-fast-forward, version-bumped point the player runs live. Branches are autosave; save points are where the repo doc review rides.
_Avoid_: release (that is publication), checkpoint

**Publication**:
One squashed commit of master's tree pushed to GitHub with a changelog-voice message, with the release tag on that commit and never on local master. Local history stays private and a name scan gates the squash - this is the publication seam.
_Avoid_: push, release commit, deploy

**Hot-load**:
Reloading the plugin in the running game - a live deploy. The DLL on disk is what the next reload loads, so a live build needs the player's go every time (asked first so the player is not mid-act with the plugin); a builder agent never writes `bin\` (using scratch compile instead), and the live build runs only on that go.
_Avoid_: reload (alone), deploy

**Field-fire**:
Proving a code path by making it happen in the live game and reading its receipt. "Identical code path" is not coverage; a writer with zero rows is unfired until it produces a receipt, and an unfired fix is named in the handoff, never left silent.
_Avoid_: smoke test, live test, verified (without a receipt)

Design notes behind these terms live in the maintainer's private notes; the implemented mechanisms live in `CLAUDE.md` and the `docs/machine/` files it points at.
