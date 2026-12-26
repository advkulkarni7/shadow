# Northstar checkout contract · 1.0

These are the rules for the synthetic Northstar store. Each HTTP request is a single synchronous operation. All writes are local to the target's database. There are no real payment providers, taxes, shipping, stock movements or background tasks in this slice.

## Request

`POST /checkout` accepts JSON. The fixture sends an independent `requestId` for every attempt. `orderId`, `paymentId` and `customerId` are stable business identifiers. The sample identifiers consist of uppercase letters, digits and hyphens, from 1 to 48 characters. `tier` is Standard or Gold. `subtotalCents` is an integer in USD between 1 and 100,000,000. All fields are required. Invalid inputs return 400 without writes.

## Price and payment rules

1. Standard receives no discount. Gold receives 10% of the subtotal, with the discount rounded once to the nearest cent. A half cent rounds up. Subtract that discount from the original subtotal. A subtotal of 1,005 cents yields a 101-cent discount and 904 cents due.
2. Each accepted new order creates one order and one simulated capture. The stored payment must have the requested payment ID, the *requested order* as owner and the exact amount due. It cannot modify a previous order or attach a new capture to that order.
3. Repeating the same business payload with a different request ID returns the same business receipt and makes zero new writes. Reusing either business ID with conflicting data returns 409 with no changes. The experiment is sequential. Concurrency is outside Week 1.
4. Successful replies use HTTP 200 and contain exactly these top-level fields. The first six must have the correct value and type.

| Field | Required representation |
|---|---|
| orderId, paymentId, customerId | Stable string IDs |
| subtotalCents, discountCents, totalCents | Whole cents |
| receiptId | Generated UUID string |
| processedAtUtc | UTC timestamp |

Only values at `/receiptId` and `/processedAtUtc` are excluded from comparison. Their presence and format still matter. Generated physical database keys remain in the evidence but do not participate in business equality. Additional or missing receipt properties fail the contract.

## Evidence policy

A single process writes to each fresh, dedicated database. Compare the complete committed order and payment state after each request, retaining duplicate captures. Collect changed keys from every user table with SQL Server Change Tracking in a snapshot transaction. A previously existing row must still be identifiable after deletion. Use the previous snapshot to recover its owner. Track both owners if a relationship moves. Keep the generated keys out of semantic comparison.

A disagreement is evidence of a difference. Approval also requires both targets to satisfy the independent expectations. Report proven violations as Blocked and missing evidence as Inconclusive. Only a fully observed and compliant scenario can pass. No experiment establishes overall production readiness.

Read both databases after every request, whatever the HTTP outcome, and keep a step for every request that is replayed. Record each reply's status, raw body and any transport error. An empty or malformed response body violates the contract. A reply that never arrives, because of a timeout or a dropped connection, is missing evidence, and only the database can decide that step:

- Rows that are present but wrong prove a violation: a wrong owner or amount, an extra or duplicate capture, or an unexpected change. The step is classified like any other violation.
- If rows that the new order should have written are missing, nothing is proven. The request may never have arrived, or its write may still be in flight. The step is Inconclusive and the run stops there, because later steps would be judged against the wrong state.
- If the ledger matches the contract, the step is Inconclusive and the run continues.

A retry's rows were written by an earlier request, so a missing one is always a violation. Apart from the case above, stop a run early only when Shadow itself cannot gather evidence: a failed setup, an unreadable database or an invalid Change Tracking window.

## Violations and classification

Each violation records its side (Legacy or Modern), a rule ID, the business key it concerns (an order or payment ID), the field compared, the expected and actual values, a readable message and the orders it touches.

| Rule | Violated when |
|---|---|
| HTTP_STATUS | The reply is not HTTP 200. |
| RECEIPT_CONTRACT | The body is empty, not valid JSON or not an object, or a business field is missing, wrong or extra. |
| RECEIPT_METADATA | `receiptId` is not a UUID string, or `processedAtUtc` is not a UTC timestamp. |
| ORDER_STATE | An order is missing, unexpected or has a wrong field. |
| CAPTURE_COUNT | A payment does not have exactly one capture. |
| CAPTURE_OWNER | A capture belongs to the wrong order. |
| CAPTURE_AMOUNT | A capture has the wrong amount. |
| UNEXPECTED_CAPTURE | A capture exists for a payment that was never requested. |
| RETRY_WROTE | An exact retry changed the ledger. |
| UNEXPECTED_CHANGE | A row changed in any way other than an insert for the requested order. |

A violation's fingerprint is its side, rule, key and field. It leaves out the values, so a defect whose amount changes from step to step stays one issue. Every step compares the full ledger, so a defect at one step shows up again at every later step. A violation is New when the previous step on the same side lacked its fingerprint, and Persisting when it had it. The exception is event rules, which describe what happened at one step: its reply (HTTP_STATUS, RECEIPT_CONTRACT, RECEIPT_METADATA) or its writes (RETRY_WROTE, UNEXPECTED_CHANGE). A match at the next step is a new occurrence, so these are always New. Only rules about ledger state can persist.

Each step gets one classification:

| Classification | When | Effect on the run |
|---|---|---|
| Passed | Both sides satisfy the contract and match each other. | None |
| MigrationRegression | Modern violates the contract and legacy does not. | Blocks |
| LegacyDefectFixed | Legacy violates the contract and modern does not. | Reported, never blocks |
| SharedViolation | Both sides violate the contract. | Blocks |
| NeedsReview | Both sides satisfy the contract but differ, so the rules do not cover the difference. | Blocks |
| Inconclusive | Evidence is missing and nothing is proven. | The run cannot pass |

A proven modern violation is a regression even when legacy's reply was lost. Every other classification needs the evidence it claims, so it is Inconclusive while that evidence is missing. With this contract, every field has exactly one correct value, so NeedsReview cannot occur yet. It guards against a future rule that allows more than one correct answer.

The run is Blocked if any step is a migration regression, a shared violation or needs review. Otherwise it is Inconclusive if any step is. Otherwise it passes. Legacy defects that modern fixes are listed separately. The runner exits with 0 for Passed, 2 for Blocked and 3 for Inconclusive.

Each report ends with a summary. Its headline is the issue groups. A group gathers the issues with the same side, rule and field, because one defect usually hits many orders and each order is a separate issue. Each group lists its affected keys, its number of issues and its first step. Below the groups, the summary lists every unique issue by fingerprint with its first step, last step and number of steps, the affected orders, the number of steps in each classification, and cents by order (expected, legacy and modern) after the last step.

## Reproducibility

A scenario is an ordered list. Start with empty tables and replay the entire list. Never reset between the initial payment and its retry. Use a new database pair for a rerun. No shared state crosses scenarios. A test with missing or invalid tracking evidence cannot pass.
