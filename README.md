# Shadow

**Two systems can return identical receipts while committing different payments.** Shadow tests whether a migrated application behaves like the one it replaces. It replays the same ordered checkout requests against a legacy and a modern version of a fictional store, Northstar, starting from legacy's existing data and the migration that copies it across. Each version has its own SQL Server database. Shadow compares their HTTP replies and their committed ledgers with each other, and with an independent written contract.

**Shadow is complete. Version 2 is its final version.** [What V2 adds](#what-v2-adds) · [Final limits](#final-limits)

**[Open the live viewer](https://advkulkarni7.github.io/shadow/)** · Evaluation results: [V1](docs/evaluation-results.md), [V2](docs/evaluation-results-v2.md) · [The contract](docs/northstar-v2.md)

## The problem: same receipts, different ledger

Two orders of $125 and one retry, replayed against legacy and three versions of modern:

| Modern version | Receipts | Order A holds | Order B holds | Total | Shadow |
|---|---|---:|---:|---:|---|
| [Clean](examples/checkout-clean.json) | match legacy | $125 | $125 | $250 | Passed |
| [Payment on the wrong order](examples/checkout-mispost.json) | **match legacy** | $250 | $0 | **$250** | Blocked at REQ-2 |
| [Retry captured twice](examples/checkout-duplicate.json) | **match legacy** | $125 | $250 | $375 | Blocked at REQ-3 |

In the second row, both apps confirm a $125 payment for order B, and the totals agree. But the modern database recorded the payment against order A. Comparing receipts or totals cannot see that. Comparing where each payment actually landed can.

On the 100-order scenario the same defect is starker. Modern holds exactly the $60,908.18 it should, and its receipts match legacy's at every step, yet [101 of its orders](examples/sample-100-mispost.json) hold the wrong amount. ORD-0001 should hold $46.11 and holds $48,996.28.

## What V2 adds

- **Every kind of request.** Each request is a new order, an exact retry, an invalid request (HTTP 400), a conflict (409) or a failed checkout (any 5xx), worked out from the [contract](docs/northstar-v2.md) alone. A refused or failed request must write nothing. Both sides of every validation limit are covered.
- **Customer names, a defect that is not about money.** A name must be stored and returned exactly as sent. Stored in a column that cannot hold it, "Łukasz Wiśniewski" comes back as "Lukasz Wisniewski" while the first receipt still looks right, and the customer's retry of that order gets 409.
- **Half-finished writes.** Shadow can make a payment write fail with a temporary trigger, without changing either app. A checkout that fails must leave nothing behind; one that leaves its order without its payment is caught at once, and the uncharged payment at the next attempt.
- **The cutover.** Legacy starts with a history of tickets, some with sub-cent discounts from an older pricing rule and some dirty. A separate migrator copies them into modern before go-live. Shadow checks the migration row by row as step 0, then replays new traffic on top, including retries of orders placed before the cutover. Each side is judged against its own expected ledger.
- **A viewer that tells the story at a glance**, with a migration view for step 0, plain names for every finding and name diffs that show exactly which characters changed.
- **A second evaluation** with fresh mutants over modern's checkout and the migrator, and a check of the first evaluation's blind spot.

## How it works

```mermaid
flowchart LR
    H["History<br/>legacy tickets before go-live"] --> LD
    S["Scenario<br/>ordered checkout requests"] --> R["Shadow runner"]
    LD -- "once, before go-live" --> X["Northstar.Migrator"] --> MD
    R -- same request --> L["Northstar.Legacy<br/>one Tickets table, dollars"]
    R -- same request --> M["Northstar.Modern<br/>Purchases + Captures, cents"]
    L --> LD[("legacy database")]
    M --> MD[("modern database")]
    L -- reply --> J["Rules: each side against the contract,<br/>and the two sides against each other"]
    M -- reply --> J
    LD -- "rows + Change Tracking" --> J
    MD -- "rows + Change Tracking" --> J
    J --> O["Report: step classes, issue groups,<br/>cents by order"] --> V["Viewer"]
```

1. The runner starts both apps, each on a fresh, disposable SQL Server database. If the scenario has a history, it writes those legacy tickets straight into legacy's database, runs the migrator once, and checks the result as step 0. It then sends the scenario's requests one at a time, after injecting any fault a request carries.
2. After every step it reads both databases inside a snapshot transaction. It takes the full ledger, plus the keys that SQL Server Change Tracking says changed.
3. Two adapters translate each schema into one model keyed by business IDs: order and payment IDs, never physical keys. Legacy's amounts are read exactly, to the fraction of a cent.
4. Independent [rules](src/Shadow.Core/Rules.cs) work out what each request is under [the written contract](docs/northstar-v2.md) and check each side's reply and ledger against it. Each violation has a rule ID, such as `CAPTURE_OWNER`, a business key and the expected and actual values.
5. Each step gets one classification:

| Classification | Meaning | Effect on the run |
|---|---|---|
| Passed | Both sides satisfy the contract and match each other | None |
| MigrationRegression | Modern violates the contract, legacy doesn't | Blocks |
| SharedViolation | Both sides violate it | Blocks |
| NeedsReview | Both satisfy it but differ: the rules miss something | Blocks |
| LegacyDefectFixed | Legacy violates it, modern doesn't | Reported, never blocks |
| Inconclusive | Evidence is missing, such as a lost reply with nothing proven | The run cannot pass |

A run is **Blocked** (exit code 2) if any step blocks, otherwise **Inconclusive** (3) if any step is, otherwise **Passed** (0). Every step checks the full ledger, so a defect stays visible after the step that caused it. Shadow marks each violation **New** or **Persisting** and groups issues by side, rule and field, so one defect that hits 100 orders counts as one issue group.

## Evaluation

Both evaluations use generated mutants: a script with generic operators, and a seed and scope fixed before any build. The ground truth is recorded independently of Shadow's rules before Shadow sees any mutant, and a mutant counts as detected only where its behavior actually differed.

**V2: 11 of 11 behavior-changing mutants detected**, over modern's checkout and the migrator, each at the first step where its behavior changed (44 of 44 scenario runs). With 11 scored mutants, that is consistent with a true detection rate as low as about **76%** (one-sided 95% bound). The other **4 of the 15 mutants were equivalent on these scenarios: no difference in any reply or table**. Each needs an input the scenarios never send, listed under [Final limits](#final-limits). Clean runs raised **no false alarms** (0 of 14). [V2 results, method and limits](docs/evaluation-results-v2.md).

**V1: 8 of 8 behavior-changing mutants detected**, each at the first request where its behavior changed. With only 8 scored mutants, that result is consistent with a true detection rate as low as about **69%** (one-sided 95% bound). A further **4 of the 12 mutants were equivalent** on this data. They change only input validation or how a reused order or payment ID is judged, and the V1 scenarios never sent invalid or conflicting requests, so nothing could have been detected. Clean runs raised **no false alarms** (0 of 6). **M07** shows why the ledger matters: it changed the capture amount to `GrossCents + SavingCents`. Its receipts were identical to the correct build's, and only the committed capture was wrong. Shadow blocked it at the first Gold order with a single `CAPTURE_AMOUNT` issue. [V1 results, method and limits](docs/evaluation-results.md).

**The V1 blind spot**, checked apart from the V2 result: three of V1's four equivalent mutants, ported to the V2 code, are now detected, at the invalid and conflicting requests V2 sends. The fourth still needs a request whose order ID and payment ID belong to two different orders, which no scenario sends.

## Run it locally

You need the .NET 10 SDK and Docker with Linux containers on an x64 machine. Testcontainers starts a disposable SQL Server 2022 Developer instance. The first run downloads the image.

```sh
dotnet restore --locked-mode
dotnet run --project src/Shadow.Runner -- mispost sample-100     # Blocked: exit code 2
dotnet run --project src/Shadow.Runner -- clean sample-100       # Passed: exit code 0
dotnet run --project src/Shadow.Runner -- no-backfill cutover    # step 0 passes; after go-live, customers retrying an old order get an error
dotnet test                                                       # all tests, including SQL Server
```

The console prints each step's kind, its new violations and a summary, and the full report goes to `results/`. The viewer needs Node.js 22 (22.22.3 or later) or 24 (24.15 or later):

```sh
cd viewer
npm ci
npm start        # http://localhost:4200, with the recorded runs from examples/
```

The [live viewer](https://advkulkarni7.github.io/shadow/) has the same recorded runs, built and deployed by CI on every push to `main`.

## Final limits

Shadow is complete, and these stay outside it:

- **Side effects outside the database**, such as emails and messages. Shadow judges replies and committed rows only.
- **Dates and time zones.** The receipt's timestamp must be UTC, but no rule depends on dates.
- **Concurrency.** One request at a time, one writer per database, synchronous commits.
- **Performance.** Shadow judges what happens, not how fast.
- **1,000 or more orders.** Each step stores both full ledgers, so reports grow quadratically; the largest recorded run is 7.6 MB for 130 orders. A starting checkpoint plus per-step changes would be needed.
- **Other databases, or anything instead of Change Tracking.** The evidence comes from SQL Server Change Tracking, which collapses several writes to one row within a step into one change.
- **Authentication and AI features.** Northstar has neither.
- **Inputs the scenarios never send.** Four of the V2 mutants were equivalent on these scenarios: no difference in any reply or table. Each needs an input no scenario sends: a request whose order ID and payment ID belong to two different accepted orders, a history ticket with a sub-cent subtotal, a history name outside 1 to 100 code units, or one of exactly 100. Adding scenarios for them now would reopen the evaluation.
- **Migration exception reasons.** The reasons in MigrationExceptions are free text and aren't checked. Shadow only checks which rows are listed, so a wrong reason would go unnoticed. That is why M09 would likely be missed if a scenario reached it.

Two more hold for what is built: Northstar is a synthetic store with one checkout endpoint and no real payments, taxes or stock, and both evaluations use generated mutants written by the same developer as Shadow.

---

## Reference

### Experiments

`dotnet run --project src/Shadow.Runner -- VARIANT [SCENARIO] [--candidate FOLDER] [--migrator FOLDER]`. SCENARIO is the name of a file in `scenarios/` without `.json`. Names may only contain lowercase letters, digits and hyphens, so a path is refused. The CLI switches on one known defect variant in the modern app and the migrator; legacy always stays clean.

| Variant | Default scenario | First failing request | Rules that fire | What to inspect |
|---|---|---|---|---|
| clean | checkout | None | None | Two captures and a retry with zero writes |
| mispost | checkout | REQ-2 | CAPTURE_OWNER, UNEXPECTED_CHANGE | PAY-B belongs to ORD-A in modern |
| duplicate | checkout | REQ-3 | CAPTURE_COUNT, RETRY_WROTE | The retry creates a second capture for PAY-B |
| rounding | gold | REQ-4 | ORDER_STATE, CAPTURE_AMOUNT, RECEIPT_CONTRACT | A discount of 100 cents instead of 101 |
| no-gold | gold | REQ-4 | ORDER_STATE, CAPTURE_AMOUNT, RECEIPT_CONTRACT | The Gold discount is missing |
| missing-field | checkout | REQ-1 | RECEIPT_CONTRACT | customerId is missing from the receipt; the ledger is correct |
| zero-subtotal | rejects | REQ-6 | HTTP_STATUS, REJECTED_WROTE, ORDER_STATE, UNEXPECTED_CAPTURE | Modern accepts a subtotal of 0 and writes an order and a $0.00 capture |
| garbled-name | names | REQ-7 | ORDER_STATE on customerName; HTTP_STATUS and RECEIPT_CONTRACT at REQ-14 | Modern stores names in varchar(100) instead of nvarchar(100). Names that fit Windows-1252 pass. Others are stored with characters replaced: "Łukasz Wiśniewski" became "Lukasz Wisniewski", Devanagari and Chinese became question marks. The first receipt still showed the right name, because it comes from the object in memory, so only the ledger shows the damage. The retry of a damaged order then gets 409, because the stored name no longer matches |
| split-save | failures | REQ-2 | PARTIAL_WRITE, ORDER_STATE; CAPTURE_COUNT at REQ-3 | Modern commits the order before writing the payment. When the payment write fails, it answers 500 but leaves the order behind. Sent again, the order is found and answered with a correct receipt, yet the payment is never charged |
| truncate-cents | cutover | MIGRATION | ORDER_STATE, CAPTURE_AMOUNT | The migrator cuts off a sub-cent discount instead of rounding it half up: $10.005 becomes 1,000 cents, not 1,001, so the capture is a cent too high. A discount below half a cent comes out the same either way |
| silent-drop | cutover | MIGRATION | EXCEPTION_MISSING | The migrator leaves the five dirty tickets out without listing them in MigrationExceptions |
| no-backfill | cutover | REQ-4 | HTTP_STATUS, RECEIPT_CONTRACT; HTTP_STATUS at REQ-5 | The migrator skips modern's idempotency table. Step 0 passes, because that table is modern's own bookkeeping and the contract does not judge it. After go-live, customers retrying an old order get an error: modern recognizes retries only through that table, so the retry looks new, breaks the unique order code and gets 500, and so does the conflict that follows |

Every request has a kind under the contract: a new order, an exact retry, an invalid request (HTTP 400), a conflict (HTTP 409) or a failed checkout (any HTTP 5xx). Shadow works it out from the request and the orders accepted before it, prints it on each step and records it in the report. A rejected request must write nothing; if it does, REJECTED_WROTE fires. A failed checkout must write nothing either; if it leaves rows behind, PARTIAL_WRITE fires.

On `sample-100` every variant is first flagged where it is triggered: mispost and missing-field at REQ-0001, duplicate at REQ-0002 (the first retry), rounding and no-gold at REQ-0003 (the first Gold order), no-backfill at REQ-0006 (the first retry of a history ticket), zero-subtotal at REQ-0010, split-save at REQ-0011 (the first failed checkout), and garbled-name, truncate-cents and silent-drop at step 0.

`--candidate FOLDER` runs the modern side from another build of Northstar.Modern, and `--migrator FOLDER` runs the migration from another build of Northstar.Migrator, as the evaluation does with its mutants.

### Scenarios and recorded runs

`scenarios/sample-100.json` is generated with `dotnet run --project src/Shadow.Runner -- generate --seed 42 --orders 100 --history 30 --out scenarios/sample-100.json`. It starts with a history of 30 legacy tickets: mostly clean, some Gold tickets priced by an older rule that left sub-cent discounts, one of each kind of dirty ticket, and names that fit Windows-1252 and some that do not. Then come 100 new orders and every other kind of request: exact retries of new orders and of whole-cent history tickets, invalid requests, conflicts (one against a history ticket), and checkouts whose payment write fails before they succeed when sent again. Fixed positions give every variant a trigger on any seed: a half-cent history discount, a dirty ticket of each kind, a history name outside Windows-1252, a retry of a history ticket, a zero subtotal, a failed checkout, a Gold order with a half-cent discount, and orders at the validation limits. Customer names come from a second random stream. The random numbers come from a hand-written SplitMix64, and the file is written with LF endings, so a seed always gives the same bytes; a test regenerates the file and compares it. The V1 file, without history, stays at the `eval-v1` tag.

`scenarios/rejects.json` is hand-written: four new orders at the validation limits (subtotals of 1 and 100,000,000, and 48-character IDs), six invalid requests (an unknown tier, subtotals of 0 and 100,000,001, a lowercase ID, a 49-character ID and a missing field), a conflict on an order ID, a conflict on a payment ID and an exact retry, then names of 0 and 101 code units (invalid) and of 1 and 100 (valid).

`scenarios/names.json` is hand-written too. Every request carries a customer name, which the contract says must be stored and returned exactly as sent, and is 1 to 100 UTF-16 code units. REQ-1 to REQ-6 hold names that fit Windows-1252: ASCII, accented Latin letters, a one-letter name, a 100-unit name and a name with leading and trailing spaces. From REQ-7 on come names outside it: Polish, Devanagari, Chinese, an emoji, an accent written as a separate combining character, and 50 emoji that make exactly 100 code units. Two exact retries close it.

`scenarios/failures.json` makes a checkout fail partway. Its REQ-2 carries the fault `payment-write-fails`: before that request Shadow installs a temporary trigger on each side's payment table (legacy's `Tickets`, modern's `Captures`) that refuses the insert, and removes it once the step's evidence is read, so neither app changes. REQ-3 sends the same order again without the fault, and REQ-4 retries it. On clean, the failed checkout gets HTTP 500 on both sides and writes nothing, and REQ-3 succeeds as a new order. The two sides fail for different reasons, both a failed payment write: modern's capture insert hits the trigger, while legacy's insert is refused before that, because EF Core reads the new identity key back with an `OUTPUT` clause, which SQL Server does not allow on a table with a trigger. The tests check the outcome, never the error text.

`scenarios/cutover.json` has a history: ten tickets legacy recorded before go-live. Five are clean, among them a $10.005 discount from an older pricing rule, a $1.234 one and the name 王芳. Five are dirty: a payment that does not equal subtotal minus discount, an empty customer ID, a lowercase order ID, a zero subtotal and a negative one. Shadow writes them straight into legacy's `Tickets` table, runs the migrator, and checks step 0: every clean ticket must be copied exactly, with its discount rounded half up and its capture the subtotal minus that discount, and every dirty one listed in `MigrationExceptions`. After the cutover the two ledgers differ on purpose, so each side is judged against its own expected ledger, and legacy is compared with modern through the migration rules. Five requests follow: two new orders, a retry of one, a retry of pre-cutover ORD-H2, whose 5% Gold discount came from an older pricing rule and must come back as stored, not re-priced, and a request that reuses migrated ORD-H1's ID with another payment, which must get 409. On this scenario garbled-name is caught at step 0 too: 王芳 is migrated as `??`.

`examples/` holds the recorded reports the viewer shows: each small hand-written scenario with clean and the variants it was written for, and clean and every variant on `sample-100`. [`examples/index.json`](examples/index.json) lists them. Record them again with `dotnet run --project src/Shadow.Runner -- record`. Each report carries every side's expected cents per order and the totals, summed in exact decimals, so the viewer never adds money up itself.

### When a reply is lost

Every request gets a step, and both databases are read after it, whatever the apps answer. An empty or malformed body violates the contract. When a reply never arrives, because of a timeout or a dropped connection, the database decides:
- Rows that are present but wrong prove a violation.
- Missing rows prove nothing: the request may never have arrived, or its write may still be in flight. The step is Inconclusive and the run stops there, with the reason in `stopped`.
- A correct ledger leaves the step Inconclusive, and the run continues.

The run also stops early if Shadow itself fails, for example on an unreadable database or an expired Change Tracking window. The JSON keeps the earlier steps and records the error. Tests inject these faults on Shadow's side of the HTTP boundary, so the apps never change.

### Viewer

[`viewer/`](viewer/) is a read-only Angular app with no backend. It loads the run list from `index.json` and downloads a report only when you open it. URLs use the hash, such as `#/runs/checkout-mispost/steps/REQ-2`.
- **Run list** describes each run in a sentence, saying what it demonstrates and what Shadow decided, grouped by scenario. A "Start here" link opens the 100-order mispost run.
- **Overview** opens with the verdict and one plain sentence, such as "Totals match, but 101 orders hold the wrong amount." Then come the findings, each defect under a plain name such as "Payment recorded on the wrong order" or "Row missing after migration", with its rule ID in small print. Last comes the money: one bar per side, cut into a slice per order, with the orders that are off first and in red, and the exact cents table below it. Each side is compared with what it should hold itself, so a clean cutover, where legacy keeps rows that modern rounds or leaves out, reads as reconciled. Every amount and total comes from the report, and fractions of a cent are shown as they are.
- **Issues** lists each defect with its issues by key, filtered by side, rule or step class and searchable by order or payment ID.
- **Steps** opens each step with one line saying what went wrong and names the request's kind and any injected fault. A new order or a retry shows what each side's receipt says next to what its database holds for that step's payment; a refused or failed request shows each side's status and rows written next to what the contract expects. Step 0 shows every legacy ticket next to what the migration made of it: copied, listed as an exception with its reason, missing, or extra. A finding about a customer name marks exactly which characters changed. The request, both full replies, both ledgers lined up by business key and the changed keys are folded below. The step list can be filtered by class, and jumps to the previous or next new finding. The ledgers show only rows that differ or changed at that step, unless you ask for the full ledger.

The look borrows from an accountant's ledger. Reconciled values get a tick, wrong values are struck through in red with the expected value beside them, and totals are double underlined. Colour is never the only signal: every mark is also in the text.

`npm test` runs its unit tests with Vitest, and `npm run build` writes `dist/shadow-viewer/browser`.

### Architecture

- **Northstar.Legacy** stores one ticket per order with a numeric identity, business keys, a Gold flag and decimal dollar amounts to four places.
- **Northstar.Modern** stores purchases and captures in separate tables. A GUID foreign key defines each capture's owner, and money is in integer cents. It recognizes retries and conflicts only through its `IdempotencyKeys` table, one row per order ID and per payment ID. Its `MigrationExceptions` table lists the legacy tickets the migration left out.
- **Northstar.Migrator** is the cutover migration, a console program run once as its own process. It reads legacy's tickets and writes modern's tables in one transaction.
- **Shadow.Core** has no dependency on the apps, SQL Server or EF Core. It holds the model, the contract rules and the classifier.
- **Shadow.Runner** owns both app processes, the disposable databases, the Change Tracking readers and the two adapters, and writes the reports.
- **Shadow.Tests** covers the rules and classifier in isolation and the real HTTP and SQL boundaries, including injected faults.
- **eval/Shadow.Eval** is the evaluation: the mutation script, the independent ground truth and the scoring. Its `v2` commands run the second evaluation, whose plan, mutants and results are in [`eval/mutation-plan-v2.json`](eval/mutation-plan-v2.json) and [`eval/v2/`](eval/v2/). [`eval/v1/Program.cs`](eval/v1/Program.cs) is a frozen copy of the modern checkout at `eval-v1`, which the V1 mutation tests read. To rerun the V1 evaluation end to end, check out the `eval-v1` tag.

To use an existing SQL Server instead of Docker, set `SHADOW_SQL` to a connection string for a **dedicated, disposable** development instance that may create and drop databases. Never point it at a shared or production server. The first Docker run after a machine starts can be slow enough for the startup and request time limits to expire; if integration tests time out then, run them again once Docker is warm. Change Tracking details: [CHANGETABLE](https://learn.microsoft.com/en-us/sql/relational-databases/system-functions/changetable-transact-sql?view=sql-server-ver17) and [working with Change Tracking](https://learn.microsoft.com/en-us/sql/relational-databases/track-changes/work-with-change-tracking-sql-server?view=sql-server-ver17).
