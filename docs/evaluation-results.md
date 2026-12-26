# Evaluation results · eval-v1

| Detected | Missed | Inconclusive | Equivalent (not scored) | Invalid (not scored) | False alarms on clean runs |
|---:|---:|---:|---:|---:|---:|
| **8** | **0** | **0** | 4 | 0 | 0 of 6 |

Shadow blocked all 8 mutants whose behaviour differed from the unmutated build, each at the first request where it differed. It never blocked a mutant on a scenario where that mutant behaved normally. The other 4 mutants never behaved differently on these scenarios, so nothing could be detected. They are listed below and not scored.

These are **generated mutants**, not defects written by someone else. They come from a script with generic operators and a seed fixed before any build, as step 5 of [the evaluation plan](evaluation.md) allows when no reviewer is available. They say how Shadow reacts to small, mechanical changes in the checkout code, not to defects that a person introduced without Shadow in mind.

## What was frozen, and in what order

| Commit | What it fixed |
|---|---|
| `744d212` | The mutation script and its plan: seed `20261226`, 12 mutants to keep, the file and the site scope. Nothing had been built yet. |
| `eacbed4`, tagged **`eval-v1`** | The 12 mutant patches and the fate of every candidate. Shadow (`src/Shadow.Core`, `src/Shadow.Runner`), the candidate-build option and the scenarios are frozen here and were not changed afterwards. |
| `cb46c30` | The ground-truth code and the scoring rule, before either was run. |
| `deeaab0` | The ground truth for all 12 mutants, recorded before Shadow ran on any of them. |
| `dd4cf36` | The score command, before it was run. |

## Method

**Mutants.** [`eval/mutation-plan.json`](../eval/mutation-plan.json) limits mutation to `src/Northstar.Modern/Program.cs`, and within it to the checkout handler, the `Receipt` helper and `Checkout.Valid`. It excludes:
- comments
- any line that mentions the defect variant
- the block that such an `if` guards, which only runs when a defect variant is switched on

Startup and hosting code is outside the scope. The script ([`Mutation.cs`](../eval/Shadow.Eval/Mutation.cs)) uses plain text replacement with these operators:

| Operator | Change |
|---|---|
| COMPARE | Flip a comparison: `==` and `!=`, `<` and `>=`, `<=` and `>`, `is null` and `is not null` |
| ARITH | Swap an arithmetic operator: `+` and `-`, `*` and `/` |
| CONST | Change a numeric literal by +1 or −1 |
| ROUND | `Math.Round(x, mode)` becomes `Math.Floor(x)`, `Math.Ceiling(x)` or `Math.Truncate(x)` |
| CONDITION | An `if` always runs, or one operand of `&&` or `\|\|` is dropped |
| RETURN | Remove an early return inside an `if` |
| SWAP | Swap two adjacent initializer values on one line, or the operands of `-` and `/` |

One correction came before anything was frozen. A dry listing of the candidates, made before the plan was committed and before any build, showed no candidates in the `Receipt` helper. The rule that excludes the block after a variant line had matched the helper's signature, `Receipt(Purchase p, string variant)`, and dropped its whole body. I narrowed the rule to `if` lines, so only a block that a variant `if` guards is excluded, and committed the plan and script after that fix.

The script listed 67 candidates and shuffled them with a SplitMix64 Fisher–Yates shuffle seeded with `20261226`. It then built and started them in that order and kept the first 12 that did both. The first 12 all built and started, so no candidate was invalid and 55 were never needed. [`candidates.json`](../eval/mutants/candidates.json) lists every candidate and its fate. The unmutated source went through the same copy-and-build steps, so every mutant is compared with a twin build.

**Ground truth.** [`GroundTruth.cs`](../eval/Shadow.Eval/GroundTruth.cs) replays `checkout`, `gold` and `sample-100` against the unmutated build and against each mutant. Lab only starts the app and its database; the ground truth does everything else itself:
- It sends each scenario's own JSON.
- After every request, it dumps every user table listed in SQL Server's catalog.
- It drops primary keys and replaces each foreign key with the business key of the row it points to. That business key is the referenced table's first unique index that is not the primary key.
- It compares each reply, with `receiptId` and `processedAtUtc` masked but still required, and each request's added and removed rows.

It never uses Shadow's adapters or rules. Before recording anything, two runs of the unmutated build had to match on every scenario, and they did.

**Scoring.** A mutant is **detected** only if Shadow blocks at a request where its behaviour actually differed, in any scenario. A mutant that never differs is **equivalent** and is not scored. One that differs but is not detected is **inconclusive** if Shadow could not finish judging a scenario where it differed, and **missed** otherwise.

**False alarms.** Clean was rerun on all three scenarios twice: from the source tree at `eval-v1` and from the unmutated twin build. All 6 runs passed.

## Every mutant

| Mutant | Operator, line | Change | Where it first differs (ground truth) | Shadow's first block | Result |
|---|---|---|---|---|---|
| M01 | CONDITION, 19 | `Where(p => p.Code == x.OrderId \|\| p.PaymentReference == x.PaymentId)` → `Where(p => p.Code == x.OrderId)` | Nowhere | Passed everywhere | Equivalent |
| M02 | CONST, 81 | ID length limit `<= 48` → `<= 47` | Nowhere | Passed everywhere | Equivalent |
| M03 | CONST, 21 | `if (prior.Count > 1) return Results.Conflict();` → `> 2` | Nowhere | Passed everywhere | Equivalent |
| M04 | SWAP, 37 | `Account = x.CustomerId, Tier = x.Tier` → `Account = x.Tier, Tier = x.CustomerId` | checkout REQ-1: the receipt's customerId is "Standard" | checkout REQ-1 | **Detected** |
| M05 | CONST, 34 | Gold discount `x.SubtotalCents / 10m` → `/ 9m` | gold REQ-4: discount 112, not 101 | gold REQ-4 | **Detected** |
| M06 | CONDITION, 25 | The conflict check no longer compares the payment reference | Nowhere | Passed everywhere | Equivalent |
| M07 | ARITH, 54 | Capture amount `GrossCents - SavingCents` → `GrossCents + SavingCents` | gold REQ-4: **only the database** (capture of 1,106 cents, not 904); the receipt is identical | gold REQ-4, `CAPTURE_AMOUNT` only | **Detected** |
| M08 | CONST, 34 | Standard discount `0L` → `1L` | checkout REQ-1: discount 1, total 12,499 | checkout REQ-1 | **Detected** |
| M09 | CONDITION, 25–26 | The conflict check becomes `if (true)`, so every retry gets 409 | checkout REQ-3: 409 with an empty body | checkout REQ-3 | **Detected** |
| M10 | SWAP, 69 | The receipt's `subtotalCents` and `discountCents` values are swapped | checkout REQ-1: the reply only; the database is right | checkout REQ-1 | **Detected** |
| M11 | ARITH, 34 | Gold discount `x.SubtotalCents / 10m` → `* 10m` | gold REQ-4: discount 10,050 cents, total −9,045 | gold REQ-4 | **Detected** |
| M12 | COMPARE, 25 | `order.Code != x.OrderId` → `==` in the conflict check, so retries get 409 | checkout REQ-3: 409 with an empty body | checkout REQ-3 | **Detected** |

The ground truth and Shadow agree in detail as well as in outcome:
- In all 18 scenario runs where a mutant differed, Shadow's first block was the first request where it differed.
- In all 18 scenario runs where a mutant did not differ, such as M05 on `checkout`, which has no Gold orders, Shadow passed.

M07 is the case Shadow was built for. Its receipts are identical to the unmutated build's, and only the committed capture is wrong. Shadow caught it with a single `CAPTURE_AMOUNT` issue group.

On `sample-100`, Shadow keeps blocking after a wrong amount is written, because it stays in the ledger. For example, M07 differs at 38 requests and Shadow blocks at 106. The ground truth compares what each request changed, so it counts only the request that wrote the wrong row. Shadow compares the whole ledger and reports the same issue as Persisting at every later step.

The counts confirm it. Across M05, M07, M08 and M11 there are 241 `sample-100` steps where Shadow blocked but the mutant did not differ. Those steps hold **0 New violations and 8,502 Persisting ones**. Every block there is the earlier defect still sitting in the ledger, never a new finding, so none of them is a false alarm.

The full per-request data is in [`truth.json`](../eval/results/truth.json) and [`scores.json`](../eval/results/scores.json).

## Misses

None. No mutant was missed or inconclusive.

## Why four mutants were equivalent

All four change code that matters only for an **invalid request** or for **conflicting reuse of an order or payment ID**:
- M02 changes ID validation.
- M01, M03 and M06 change how a repeated ID is detected or judged.

The scenarios contain only valid new orders and exact retries, because those are the only requests the contract's rules judge. That code therefore never runs on them, so these mutants are not misses: on this data nothing could have been detected.

They do show a real limit of Shadow V1: it cannot say anything about validation or conflict handling. Testing those would need:
- contract rules for invalid input and conflicting reuse (400 or 409 with no writes)
- scenarios that contain such requests

## What this does and does not show

- **The sample is small.** Eight scored mutants, all detected. If Shadow's true detection rate were as low as about 69%, it would still detect 8 out of 8 about 5% of the time (one-sided 95% bound: 0.05^(1/8) ≈ 0.69). The result is evidence, not a precise rate.
- **The mutants are generated and simple.** Each is one small textual change in one file. Real migration defects can be wider: the mispost variant, for example, involves a query that reads another order. The same developer wrote Shadow, the scope and the operators, although the seed and scope were fixed before any mutant existed.
- **Only observable behaviour on three scenarios counts.** A mutant counts as equivalent if these scenarios never expose it. Its code is still changed.
- **No fixes followed.** Nothing in Shadow was changed because of these results. If a later change to Shadow were motivated by them, a new mutant set, with a new seed fixed before any build, would be needed before claiming new numbers.

## Reproduce

Docker or `SHADOW_SQL` is needed, as for the tests.

```sh
dotnet run --project eval/Shadow.Eval -- list      # the 67 candidates in the seed's order, without building
dotnet run --project eval/Shadow.Eval -- mutants   # build and start them, keep the first 12, write eval/mutants/
dotnet run --project eval/Shadow.Eval -- truth     # eval/results/truth.json
dotnet run --project eval/Shadow.Eval -- score     # clean reruns, then Shadow on every mutant: eval/results/scores.json
```

Builds go to `eval/builds/` and full Shadow reports to `eval/reports/`. Neither folder is committed.
