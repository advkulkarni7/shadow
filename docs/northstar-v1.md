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

- Rows that are present but wrong prove a violation: a wrong owner or amount, an extra or duplicate capture, or an unexpected change. The step is Blocked.
- If rows that the new order should have written are missing, nothing is proven. The request may never have arrived, or its write may still be in flight. The step is Inconclusive and the run stops there, because later steps would be judged against the wrong state.
- If the ledger matches the contract, the step is Inconclusive and the run continues.

A retry's rows were written by an earlier request, so a missing one is always a violation. Apart from the case above, stop a run early only when Shadow itself cannot gather evidence: a failed setup, an unreadable database or an invalid Change Tracking window.

## Reproducibility

A scenario is an ordered list. Start with empty tables and replay the entire list. Never reset between the initial payment and its retry. Use a new database pair for a rerun. No shared state crosses scenarios. A test with missing or invalid tracking evidence cannot pass.
