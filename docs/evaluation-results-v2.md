# Evaluation results · eval-v2

| Detected | Missed | Inconclusive | Equivalent (not scored) | Invalid (not scored) | False alarms on clean runs |
|---:|---:|---:|---:|---:|---:|
| **11** | **0** | **0** | 4 | 0 | 0 of 14 |

Shadow blocked all 11 mutants whose behavior differed from the unmutated builds. In all 44 scenario runs where a mutant differed, Shadow's first block was the first step where it differed. It never blocked a mutant on a scenario where that mutant behaved normally. With 11 scored mutants, this is consistent with a true detection rate as low as about **76%** (one-sided 95% Clopper-Pearson bound). The other 4 mutants were equivalent on these scenarios: no difference in any reply or table. Each needs an input the scenarios never send. They are listed below and not scored.

These are **generated mutants**, like the first evaluation's, not defects written by someone else. They come from the same script and operators, with a new seed fixed before any build. They say how Shadow reacts to small, mechanical changes in modern's checkout and in the migrator, not to defects that a person introduced without Shadow in mind. The first evaluation's results are in [evaluation-results.md](evaluation-results.md) and are unchanged.

## What was frozen, and in what order

| Commit | What it fixed |
|---|---|
| `c5a1a82` | The plan: [`eval/mutation-plan-v2.json`](../eval/mutation-plan-v2.json), seed `20261227`, 15 mutants to keep, the two files and their scope, and the protocol in [evaluation.md](evaluation.md). Nothing had been built yet. |
| `42508d3` | The `--migrator` build option, so a mutated migrator can be scored. |
| `5fe2bbe` | The V2 ground truth, scoring and commands, and [`eval/v2/blind-spot.json`](../eval/v2/blind-spot.json), the four V1 equivalent mutants ported to the V2 code, before any mutant was built. |
| `34d273d`, tagged **`eval-v2`** | The 15 mutant patches and the fate of all 182 candidates. Shadow (`src/Shadow.Core`, `src/Shadow.Runner`) and the scenarios are frozen here and were not changed afterwards. |
| `356ceda` | The ground truth for all 15 mutants, recorded before Shadow ran on any of them. |
| `4efb316` | Shadow's scores. |
| `f1896f8` | The ported V1 mutants: their ground truth, recorded first, then their scores. |

## Method

**Mutants.** The scope covers two files. In `src/Northstar.Modern/Program.cs` it is the checkout handler, the `Receipt` helper and the `Checkout` record, which now hold validation, conflicts, customer names and the idempotency-table lookup. In `src/Northstar.Migrator/Program.cs` it is the migration from reading the tickets to the commit, its write helper and the ticket checks. Comments, startup code and any line that mentions a defect variant, with the block such an `if` guards, stay out. The seven operators are the first evaluation's.

The script listed 182 candidates, 90 in modern and 92 in the migrator, and shuffled them once with a SplitMix64 Fisher-Yates shuffle seeded with `20261227`. It built and started them in that order and kept the first 15 that did both. A modern candidate starts when its app reports that it is ready; a migrator candidate when it runs to the end on empty databases. The first 15 all built and started: 7 in modern and 8 in the migrator. No candidate was invalid, and 167 were never needed. [`candidates.json`](../eval/v2/mutants/candidates.json) lists every candidate and its fate, and a test checks that the list and the patches are what the script makes from the source.

**Ground truth.** [`GroundTruth.cs`](../eval/Shadow.Eval/GroundTruth.cs) replays all seven scenarios (`checkout`, `gold`, `rejects`, `names`, `failures`, `cutover` and `sample-100`) against the unmutated twin builds and against each mutant. A modern mutant runs with the unmutated migrator, and a migrator mutant with the unmutated modern app. For a scenario with a history it writes the tickets into a legacy database, runs the migrator once and dumps modern's database after it as step 0. For a request with a payment fault it installs the same temporary trigger Shadow uses. As in the first evaluation, it dumps every user table that SQL Server's catalog lists after every step, drops primary keys, translates foreign keys to the business key of the row they point to, and compares the replies with generated values masked. It uses Shadow's scenario reader, its history seeding and its fault trigger to set up the same inputs, and never Shadow's adapters or rules. Two runs of the unmutated builds matched on every scenario before anything was recorded.

**Scoring.** As in the first evaluation: a mutant is **detected** only if Shadow blocks at a step where its behavior actually differed, in any scenario; one that never differs is **equivalent** and is not scored; one that differs but is not detected is **inconclusive** if Shadow could not finish judging a scenario where it differed, and **missed** otherwise.

**False alarms.** Clean was run on all seven scenarios twice, from the source tree and from the unmutated twin builds. All 14 runs passed.

## Every mutant

| Mutant | File · operator, line | Change | Where it first differs (ground truth) | Shadow's first block there | Result |
|---|---|---|---|---|---|
| M01 | Modern · RETURN, 30 | `if (prior.Count > 1) return Results.Conflict();` → `if (prior.Count > 1) { }` | Nowhere | Passed everywhere | Equivalent |
| M02 | Modern · COMPARE, 31 | `var order = prior.Count == 0 ? null : await db.Purchases.SingleAsync(p => p.Id == prior[0]);` → `var order = prior.Count == 0 ? null : await db.Purchases.SingleAsync(p => p.Id != prior[0]);` | checkout REQ-3 (6 of 7 scenarios) | checkout REQ-3 | Detected |
| M03 | Migrator · CONST, 30 | `rows.GetBoolean(4), rows.GetDecimal(5), rows.GetDecimal(6), rows.GetDecimal(7)));` → `rows.GetBoolean(4), rows.GetDecimal(5), rows.GetDecimal(7), rows.GetDecimal(7)));` | cutover MIGRATION (2 of 7 scenarios) | cutover MIGRATION | Detected |
| M04 | Migrator · CONDITION, 102 | `if (BuyerName.Length is < 1 or > 100) return "customer name is not 1 to 100 UTF-16 code units";` → `if (true) return "customer name is not 1 to 100 UTF-16 code units";` | cutover MIGRATION (2 of 7 scenarios) | cutover MIGRATION | Detected |
| M05 | Modern · ARITH, 71 | `PurchaseId = owner, PaymentId = x.PaymentId, AmountCents = order.GrossCents - order.SavingCents` → `PurchaseId = owner, PaymentId = x.PaymentId, AmountCents = order.GrossCents + order.SavingCents` | gold REQ-4 (5 of 7 scenarios) | gold REQ-4 | Detected |
| M06 | Modern · RETURN, 37 | `return Results.Conflict();` → `{ }` | rejects REQ-11 (3 of 7 scenarios) | rejects REQ-11 | Detected |
| M07 | Migrator · CONST, 30 | `rows.GetBoolean(4), rows.GetDecimal(5), rows.GetDecimal(6), rows.GetDecimal(7)));` → `rows.GetBoolean(4), rows.GetDecimal(5), rows.GetDecimal(6), rows.GetDecimal(6)));` | cutover MIGRATION (2 of 7 scenarios) | cutover MIGRATION | Detected |
| M08 | Migrator · CONDITION, 104 | `if (cents != decimal.Truncate(cents) \|\| cents < 1 \|\| cents > 100_000_000)` → `if (cents < 1 \|\| cents > 100_000_000)` | Nowhere | Passed everywhere | Equivalent |
| M09 | Migrator · CONST, 102 | `if (BuyerName.Length is < 1 or > 100) return "customer name is not 1 to 100 UTF-16 code units";` → `if (BuyerName.Length is < 1 or > 100) return "customer name is not 1 to 99 UTF-16 code units";` | Nowhere | Passed everywhere | Equivalent |
| M10 | Migrator · CONDITION, 104 | `if (cents != decimal.Truncate(cents) \|\| cents < 1 \|\| cents > 100_000_000)` → `if (cents != decimal.Truncate(cents) \|\| cents > 100_000_000)` | cutover MIGRATION (2 of 7 scenarios) | cutover MIGRATION | Detected |
| M11 | Migrator · CONST, 102 | `if (BuyerName.Length is < 1 or > 100) return "customer name is not 1 to 100 UTF-16 code units";` → `if (BuyerName.Length is < 1 or > 99) return "customer name is not 1 to 100 UTF-16 code units";` | Nowhere | Passed everywhere | Equivalent |
| M12 | Modern · COMPARE, 99 | `public bool Valid() => SubtotalCents >= LowestSubtotalCents && SubtotalCents <= 100_000_000 && Tier is "Gold" or "Standard" &&` → `public bool Valid() => SubtotalCents >= LowestSubtotalCents && SubtotalCents > 100_000_000 && Tier is "Gold" or "Standard" &&` | checkout REQ-1 (7 of 7 scenarios) | checkout REQ-1 | Detected |
| M13 | Modern · COMPARE, 36 | `order.GrossCents != x.SubtotalCents \|\| order.Tier != x.Tier)` → `order.GrossCents != x.SubtotalCents \|\| order.Tier == x.Tier)` | checkout REQ-3 (6 of 7 scenarios) | checkout REQ-3 | Detected |
| M14 | Modern · COMPARE, 27 | `.Where(k => (k.Kind == IdempotencyKey.Order && k.BusinessKey == x.OrderId) \|\|` → `.Where(k => (k.Kind == IdempotencyKey.Order && k.BusinessKey != x.OrderId) \|\|` | checkout REQ-2 (7 of 7 scenarios) | checkout REQ-2 | Detected |
| M15 | Migrator · SWAP, 107 | `if (Paid != Gross - Discount) return "payment does not equal subtotal minus discount";` → `if (Paid != Discount - Gross) return "payment does not equal subtotal minus discount";` | cutover MIGRATION (2 of 7 scenarios) | cutover MIGRATION | Detected |

## Stricter checks

- **First block against first difference.** In each of the 44 scenario runs where a mutant's behavior differed, Shadow's first block was exactly that scenario's first differing step: 44 of 44.
- **Blocks where a mutant did not differ.** Shadow also blocks later steps, because a wrong row stays in the ledger. At blocked steps where the mutant behaved normally there were **0 New** violations and 33,367 Persisting ones, all carried over from earlier steps.

## Why four mutants were equivalent

Each was equivalent on these scenarios: no difference in any reply or table, at any step. Each would change behavior only for an input the scenarios never send.

- **M01** removes the 409 for a request whose order ID belongs to one accepted order and whose payment ID belongs to another. No scenario sends such a request.
- **M08** drops the whole-cents check on a history ticket's subtotal. No history ticket has a subtotal with a fraction of a cent: the generated and hand-written sub-cent amounts are all discounts.
- **M09** changes the reason text written for a history ticket whose name is not 1 to 100 code units. It is equivalent on these scenarios because no history name falls outside 1 to 100 code units, so that text is never written. If a scenario sent one, only the exception's reason text would differ. The contract doesn't check reason text, so Shadow would likely miss it.
- **M11** treats a 100-unit name as dirty. No history ticket has a name of exactly 100 code units.

The inputs they need are a request whose two IDs belong to two different orders, a history ticket with a sub-cent subtotal, a history name outside 1 to 100 code units, and a history name of exactly 100. They stay as limits: adding scenarios for them now would reopen this evaluation.

## The V1 blind spot

The first evaluation found 4 equivalent mutants, M01, M02, M03 and M06, because its scenarios sent no invalid or conflicting requests. They were ported to the V2 code, the same change at the same logical site, and scored the same way, apart from the result above.

| Ported | V1 mutant | Change in V2 | Where it first differs | Shadow's first block there | Result |
|---|---|---|---|---|---|
| B01 | M01 | Look a request up by its order ID only: the payment ID half of the idempotency lookup is dropped | rejects REQ-12, the conflict on a payment ID (500 instead of 409) | rejects REQ-12 | Detected |
| B02 | M02 | The longest valid ID is 47 characters instead of 48 | rejects REQ-4, the order with 48-character IDs (400 instead of 200) | rejects REQ-4 | Detected |
| B03 | M03 | `prior.Count > 1` becomes `> 2` | Nowhere | Passed everywhere | Equivalent |
| B04 | M06 | The payment ID is left out of the payload comparison, so a new payment on a known order counts as a retry | rejects REQ-11, the conflict on an order ID (200 instead of 409) | rejects REQ-11 | Detected |

**The blind spot closed for 3 of the 4.** The fourth, B03, still needs a request whose order ID and payment ID belong to two different accepted orders, the same gap that leaves M01 above equivalent.

## Limits

- **The mutants are generated and simple.** Each is one small textual change in one file, chosen by the same developer's script, scope and operators.
- **Eleven scored mutants give a wide bound.** 11 of 11 detected is consistent with a true rate as low as about 76%.
- **Only observable behavior on seven scenarios counts.** A mutant counts as equivalent when it makes no difference in any reply or table on these scenarios, and all four equivalent ones show inputs the scenarios do not send.
- **No fixes followed.** Nothing in Shadow was changed because of these results.

## Reproduce

Docker or `SHADOW_SQL` is needed, as for the tests. From the `eval-v2` tag:

```sh
dotnet run --project eval/Shadow.Eval -- v2 list          # the 182 candidates in the seed's order, without building
dotnet run --project eval/Shadow.Eval -- v2 mutants       # build and start them, keep the first 15, write eval/v2/mutants/
dotnet run --project eval/Shadow.Eval -- v2 truth         # eval/v2/results/truth.json
dotnet run --project eval/Shadow.Eval -- v2 score         # clean runs, then Shadow on every mutant: eval/v2/results/scores.json
dotnet run --project eval/Shadow.Eval -- v2 ported        # build the four ported V1 mutants
dotnet run --project eval/Shadow.Eval -- v2 ported-truth  # eval/v2/results/blind-spot-truth.json
dotnet run --project eval/Shadow.Eval -- v2 ported-score  # eval/v2/results/blind-spot-scores.json
```

Builds go to `eval/builds/` and full Shadow reports to `eval/reports/`. Neither folder is committed.
