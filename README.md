# Shadow · Northstar checkout

**A $250 ledger can hide a payment on the wrong order.** This Week 1 project runs two independent ASP.NET Core APIs against separate SQL Server databases, compares their receipts and checks where each payment actually landed.

## See the evidence in one minute

Open [the recorded misposting run](examples/checkout-mispost.json) and find `REQ-2`. Both APIs confirm a $125 payment for order B. The modern database writes the capture to order A. Inspect the modern `changedKeys` entry for the Captures table, the `check.byOrder` breakdown and the `summary` at the end.

| Final state after two orders and one retry | A | B | Total | Decision |
|---|---:|---:|---:|---|
| [Clean](examples/checkout-clean.json) | $125 | $125 | $250 | Passed |
| [Payment on wrong order](examples/checkout-mispost.json) | $250 | $0 | $250 | Blocked |
| [Retry captured twice](examples/checkout-duplicate.json) | $125 | $250 | $375 | Blocked |

The receipts match on all three runs after normalizing the two generated metadata fields. The figures above are simulated postings to local tables. No money moves.

## Run it locally

Use the .NET 10 SDK and Docker with Linux containers on a supported x64 machine. Run from the extracted folder containing `Shadow.slnx`. With no `SHADOW_SQL` variable, Testcontainers starts a disposable SQL Server 2022 instance under the SQL Server Developer license for development and testing. The first run downloads dependencies and the database image.

```sh
dotnet restore --locked-mode
dotnet run --project src/Shadow.Runner -- mispost
```

A blocked experiment intentionally exits with code **2**. Inspect the JSON under `results/` and try the clean build.

```sh
dotnet run --project src/Shadow.Runner -- clean
dotnet test
```

A passed experiment exits with **0**. Every replayed request gets a step, whatever the targets answer, and both databases are read after it. The JSON keeps each side's status, raw response body and any transport error. An empty or malformed body violates the contract. A reply that never arrives, because of a timeout or a dropped connection, is missing evidence, so the database decides:

- Rows that are present but wrong, such as a capture on the wrong order, prove a violation as they would with a reply.
- If rows that the new order should have written are missing, nothing is proven. The request may never have arrived, or its write may still be in flight. The step is **Inconclusive** and the run stops there, with the reason in `stopped`.
- If the ledger is correct, the step is Inconclusive and the run continues.

A run with no Blocked step and at least one Inconclusive step exits with **3**.

If Shadow itself fails mid-run, for example on an unreadable database or an expired Change Tracking window, the run stops. The JSON keeps the earlier steps and records the error. The exit code is 3 unless a blocking violation was already established. A setup failure before the experiment starts is reported on the console. Run the tests that need no Docker or database with `dotnet test --filter "Category!=Integration"`.

### Existing local SQL Server

To skip Docker, set `SHADOW_SQL` in the current process to a connection string for **a dedicated, disposable SQL Server development instance** with permission to create, configure and drop databases. Keep credentials outside the project. The runner supplies the same development credentials to the two trusted child programs and assigns separate catalogs. Do not use a shared or production server. The named databases that it creates start with `ShadowWeek1_` and a target name followed by a random suffix. Under normal shutdown they are dropped automatically. An interrupted run on an existing server may leave its scratch databases behind.

The Release build and the full test suite pass on both paths: an existing SQL Server 2022 Developer instance through `SHADOW_SQL`, and the Docker path with Testcontainers on Docker Desktop (Windows, WSL2). See [the recorded results](examples/test-results.txt). The first Docker run on a machine that has just started can be slow enough for the startup and request time limits to expire. If integration tests time out on that run, run them again once the image is downloaded and Docker is warm.

## Experiments

Use `dotnet run --project src/Shadow.Runner -- VARIANT [SCENARIO]`. SCENARIO is the name of any file in `scenarios/` without `.json`. Names may only contain lowercase letters, digits and hyphens, so a path is refused. The table shows the default scenario and expected first failure. The CLI selects a known variant of the modern API when it starts. The control stays clean.

| Variant | Fixture | First failing request | Rules that fire | What to inspect |
|---|---|---|---|---|
| clean | checkout | None | None | Two captures and a retry with zero writes |
| mispost | checkout | REQ-2 | CAPTURE_OWNER, UNEXPECTED_CHANGE | PAY-B belongs to ORD-A in the candidate |
| duplicate | checkout | REQ-3 | CAPTURE_COUNT, RETRY_WROTE | Retry creates a second capture for PAY-B |
| rounding | gold | REQ-4 | ORDER_STATE, CAPTURE_AMOUNT, RECEIPT_CONTRACT | Discount of 100 cents instead of 101 cents |
| no-gold | gold | REQ-4 | ORDER_STATE, CAPTURE_AMOUNT, RECEIPT_CONTRACT | Gold discount missing |
| missing-field | checkout | REQ-1 | RECEIPT_CONTRACT | Missing customerId, correct ledger |

Run `clean gold` to verify the clean price calculation. A mismatched fixture may never activate the selected defect. A pass applies only to the actual inputs.

Add `--candidate FOLDER` to run the modern side from another build of Northstar.Modern, such as a mutant in the evaluation. The legacy side always comes from this source tree.

### Larger scenarios

`scenarios/sample-100.json` has 100 orders and 7 exact retries. It was generated with:

```sh
dotnet run --project src/Shadow.Runner -- generate --seed 42 --orders 100 --out scenarios/sample-100.json
```

The generator writes only new orders and exact retries, which are the only requests the contract judges. About a third of the orders are Gold, and about one in ten orders is followed by a retry of an earlier one. Order 2 is always Gold with a subtotal ending in 05, 25, 45, 65 or 85, where rounding half to even and rounding half up give different discounts. Order 3 is always retried. So every variant triggers on any seed: mispost at the second order, rounding and no-gold at order 2, duplicate at the first retry and missing-field at the first request. The random numbers come from a small hand-written generator (SplitMix64) rather than `System.Random`, and the file is written with LF endings. The same seed therefore always produces the same bytes, and a test checks the committed file against a fresh run.

### Recorded runs

`examples/` holds recorded reports for the quick demos on `checkout` and `gold` and for every variant on `sample-100`. [`examples/index.json`](examples/index.json) lists each run's scenario, variant, verdict and file. The reports are written without indentation to stay under 10 MB each. To record them again:

```sh
dotnet run --project src/Shadow.Runner -- record
```

### Reading a report

Each step is classified as Passed, MigrationRegression, LegacyDefectFixed, SharedViolation, NeedsReview or Inconclusive. Each violation names its side, rule, business key and field, with the expected and actual values. Every step checks the full ledger, so a defect in the ledger stays visible after the step that caused it. Each violation is therefore marked **New** the first time it appears and **Persisting** after that. Problems with a step's reply or writes are always New, because each step has its own. The console shows only each step's new violations. The console output and the JSON end with a summary led by **issue groups**: one per side, rule and field, so a defect that hits a hundred orders counts once, with its affected keys. Below the groups come every issue by key, the affected orders, and cents by order. Regressions, shared violations and NeedsReview block. Legacy defects that modern fixes are listed but never block. See [the classification rules](docs/northstar-v1.md#violations-and-classification).

## Viewer

`viewer/` is a read-only Angular app over the recorded runs. It has no backend. It needs Node.js 22.22.3 or later in the 22 line, or 24.15 or later.

```sh
cd viewer
npm ci
npm start        # http://localhost:4200
npm test         # Vitest, the Angular CLI's default runner
npm run build    # dist/shadow-viewer/browser, ready for any static host
```

`npm start` and `npm run build` first copy the runs listed in `examples/index.json` into `viewer/public/runs/`. That folder is generated, so it stays out of Git. The run list loads only `index.json`, and a report downloads when you open it. URLs use the hash, such as `#/runs/checkout-mispost/steps/REQ-2`, so no server-side routing is needed.

- **Overview** shows the verdict, then the issue groups, then the counts of issues by key and of New occurrences. Below them, cents by order lists the expected, legacy and modern amounts with totals, so "totals match, but the allocation doesn't" is visible at a glance.
- **Issues** lists each group with its issues by key. You can filter by side, rule and the class of the steps an issue appears in, and search by order or payment ID. Selecting an issue opens its first step with that issue highlighted.
- **Steps** has a step list that you can filter by class, previous and next links, and jumps to the previous or next New issue. Each step shows:
  - the request
  - both replies, with field-level differences and the ignored fields marked
  - both ledgers lined up by order and payment ID; by default only rows that differ between the sides or changed at that step appear, and a toggle shows the full ledger
  - the changed keys
  - the step's violations, New first and Persisting folded away

The viewer is tested on the small recorded runs and on a hand-made report with a lost reply, an invalid body, receipts that could not be compared, missing rows and a stopped run, which none of the recorded runs has.

## Architecture and boundaries

- **Northstar.Legacy** stores one ticket with a numeric identity, business keys, a Gold flag and decimal dollar amounts.
- **Northstar.Modern** stores purchases and captures in separate tables. A GUID foreign key defines the owner. Money uses integer cents. The order's payment reference and the actual capture relationship are checked separately.
- **Shadow.Runner** owns both API processes, loads ordered requests from `scenarios/` and writes evidence. Its two adapters translate physical rows and preserve the owners of deleted rows. The processes use dynamically allocated loopback ports.
- **Shadow.Core** has no dependencies on the applications, SQL Server or EF Core. It compares normalized receipts and both ledgers, and evaluates each against [the written contract](docs/northstar-v1.md).
- **Shadow.Tests** covers the rules in isolation and the real HTTP and SQL boundaries. Integration tests include conflict rejection, moving a payment, deleting it, and disabling tracking. They also inject faults on Shadow's side of the HTTP boundary, so the apps never change: an empty 200, a 409 that never reaches the app, a 500 after commit and a timeout after commit.

Each run gets two fresh databases. Both must be empty and equivalent before replay. The runner processes one request at a time and waits for the target to commit. Each reader uses its own synchronization version and a snapshot transaction, checks every user table against the adapter, validates the retention window and reads changed keys. It also projects the full small ledger. This catches writes outside the current request. A missing table, tracking configuration or invalid synchronization window interrupts the comparison.

SQL Server Change Tracking can collapse several writes to the same row into a single entry. It supplies keys and metadata. The previous and current projections supply ownership. The harness relies on isolated databases, one writer and synchronous commits. It does not reconstruct intermediate operations or attribute overlapping requests. See [Microsoft's CHANGETABLE reference](https://learn.microsoft.com/en-us/sql/relational-databases/system-functions/changetable-transact-sql?view=sql-server-ver17) and [snapshot guidance](https://learn.microsoft.com/en-us/sql/relational-databases/track-changes/work-with-change-tracking-sql-server?view=sql-server-ver17).

## Scope

The backend, the viewer and a first evaluation are in place. Against 12 generated mutants of the modern checkout code, frozen at `eval-v1`, Shadow detected all 8 whose behaviour differed, each at the first request where it differed. It raised no false alarm on clean runs. The other 4 change only validation or conflict handling, which no scenario exercises. See [the evaluation results](docs/evaluation-results.md).

The scenarios are small: the largest has 100 orders. Full before/after state per request grows quadratically with the number of orders in the stored run. Before scaling, store an initial checkpoint and change sets keyed by business identity. The 1,000-order benchmark is future work. See [the validation plan](docs/evaluation.md).
