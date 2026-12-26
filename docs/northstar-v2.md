# Northstar checkout contract · 2.0

These are the rules for the synthetic Northstar store. Each HTTP request is a single synchronous operation. All writes are local to the target's database. There are no real payment providers, taxes, shipping, stock movements or background tasks in this slice.

Version 2.0 replaces [1.0](northstar-v1.md), which is kept because the V1 evaluation was judged against it. 2.0 keeps every 1.0 rule and adds four things:

- **Request kinds.** Every request is a new order, an exact retry, an invalid request, a conflict or a failed checkout, and the contract says what each one must return and write. 1.0 judged only new orders and exact retries.
- **Customer names.** Each request carries the customer's name, which must be stored and returned exactly as sent.
- **Failed checkouts.** A checkout the store cannot complete must leave nothing behind.
- **The cutover.** Legacy's existing tickets are migrated into modern before any request, and the migration has rules of its own.

## Request

`POST /checkout` accepts a JSON object with these seven fields. Every field is required, and a field sent as JSON `null` counts as missing.

| Field | Valid when |
|---|---|
| requestId | It is an ID. The fixture sends a different one for every attempt. |
| orderId, paymentId, customerId | Each is an ID. These are stable business identifiers. |
| customerName | It is text of 1 to 100 UTF-16 code units. Any characters are allowed. |
| tier | It is exactly `Standard` or `Gold`. |
| subtotalCents | It is a whole number of US cents from 1 to 100,000,000. |

An ID is 1 to 48 characters, and every character is an uppercase letter from A to Z, a digit from 0 to 9, or a hyphen. 1.0 stated these limits for "the sample identifiers"; 2.0 states them field by field, with the same values.

A name's length counts UTF-16 code units, as JSON strings and .NET do. A character outside the Basic Multilingual Plane, such as most emoji, counts as two, and a letter written as a base letter plus a combining accent counts as two.

## Customer names

A name is stored exactly as sent: no trimming of spaces, no change of case and no Unicode normalization, so a precomposed "é" and an "e" followed by a combining accent are different names. Names are compared ordinally, code unit by code unit. The receipt and the stored order must both hold the name exactly as sent.

## Request kinds

Each request has exactly one expected kind. It is worked out from the request and the orders accepted before it, by taking the first rule that applies:

1. **Invalid:** a field is missing or breaks a rule in the table above. Validation comes first, so an invalid request is invalid even when it reuses a known ID.
2. **Exact retry:** its `orderId` belongs to an accepted order, and its `paymentId`, `customerId`, `customerName`, `tier` and `subtotalCents` all equal that order's. Only `requestId` may differ.
3. **Conflict:** its `orderId` or its `paymentId` belongs to an accepted order, but it is not an exact retry of that order.
4. **Failed:** it would be a new order, but the store cannot write its payment (see "Failed checkouts" below).
5. **New order:** anything else.

An accepted order is one placed by a new order. A rejected request is an invalid request or a conflict. Neither a rejected request nor a failed one accepts anything, so an ID first seen in one is still free, and the same order sent again later is a new order.

| Kind | Reply | Writes |
|---|---|---|
| New order | HTTP 200 with a receipt | One order and one capture |
| Exact retry | HTTP 200 with the original business receipt | Nothing |
| Invalid | HTTP 400 | Nothing |
| Conflict | HTTP 409 | Nothing |
| Failed | Any HTTP 5xx status | Nothing |

A rejected or failed request is judged on its status code and on writing nothing. Its body is neither judged nor compared between the two sides: it may be empty or describe the error. So for a rejected request the two replies match when their status codes do, and for a failed request when both are 5xx, because any 5xx status is right.

## Failed checkouts

A new order writes an order and its payment. When the store cannot complete a checkout, for example because writing the payment fails, it replies with a 5xx status and writes nothing: no order without its payment, and no payment without its order. Whatever it had written for that checkout must be undone.

A scenario can mark a request with a fault. The only fault is `payment-write-fails`: writing that request's payment fails on both sides. Shadow sets it up itself, without changing either app. Before the request it installs a temporary trigger on each side's payment table that refuses an insert for that payment ID, and it removes the trigger after reading that step's evidence. Each side's payment write is the row that holds the payment: legacy's `Tickets` row and modern's `Captures` row. A fault matters only to a request that would write a payment, a new order. An exact retry or a rejected request writes no payment, so a fault on it changes nothing.

## The cutover

A scenario can start with a **history**: tickets that legacy recorded before go-live. Shadow writes them straight into legacy's database, not through its checkout, then runs the migration, which copies legacy's data into modern once, then replays the scenario's requests on top. A scenario without history has no migration.

Legacy keeps amounts in dollars with four decimal places, because an older pricing rule left sub-cent discounts. Legacy's checkout still writes whole cents. Some history rows are dirty: legacy's checkout would refuse them today.

### Clean and dirty rows

A history row is clean when every rule below holds. Otherwise it is dirty, and the first rule it breaks is its reason.

1. Its order ID is an ID, as defined for requests.
2. Its payment ID is an ID.
3. Its customer ID is an ID. An empty one is not.
4. Its customer name is 1 to 100 UTF-16 code units.
5. Its subtotal is a whole number of cents from $0.01 to $1,000,000.00.
6. Its discount is from $0 up to the subtotal. It may hold fractions of a cent.
7. Its payment equals the subtotal minus the discount exactly.

### The migration

- Every clean row becomes exactly one order and one capture in modern. The order, payment and customer IDs, the tier and the customer name are copied exactly, the name character for character. The subtotal is converted to cents. The discount is converted to cents and rounded half up to a whole cent, so $10.005 becomes 1,001 cents. The capture belongs to that order and equals the subtotal minus that rounded discount; legacy's stored payment is not copied.
- Every dirty row is left out of modern and listed in modern's `MigrationExceptions` table, with its legacy order ID and a reason. A dirty row is never dropped silently and never fixed.
- Nothing else is written to modern, and nothing at all to legacy.

The reason is written for people. Shadow checks which legacy order IDs are listed, not the reason text.

### Step 0

Before the migration, legacy must hold exactly the history and modern must be empty. Otherwise Shadow cannot judge the run, and it stops with an error. Shadow then checks the migration as step 0, before the first request:

- Legacy still holds exactly the history, and the migration changed nothing there.
- Every history row is either migrated exactly or listed as an exception, never both and never neither.
- Modern holds nothing else: no extra order, capture or exception.

Step 0 has no request and no reply. Its classification follows the same table as any step.

### After the cutover

The two ledgers now differ on purpose: dirty rows exist only in legacy, and sub-cent amounts are rounded in modern. So each side is judged against its own expected ledger. Legacy's holds every history row exactly as written; modern's holds the migrated rows and the exceptions. Every new order is added to both. To compare legacy with modern, Shadow first applies the migration rules to legacy's ledger. Legacy's amounts are read exactly, never rounded, so a conversion error stays visible.

## Price and payment rules

1. Standard receives no discount. Gold receives 10% of the subtotal, with the discount rounded once to the nearest cent. A half cent rounds up. Subtract that discount from the original subtotal. A subtotal of 1,005 cents yields a 101-cent discount and 904 cents due.
2. Each new order creates one order and one simulated capture. The stored payment must have the requested payment ID, the *requested order* as owner and the exact amount due. It cannot modify a previous order or attach a new capture to that order.
3. An exact retry returns the same business receipt as the original and makes zero new writes. The experiment is sequential. Concurrency is outside this contract.
4. A reply with a receipt uses HTTP 200 and contains exactly these top-level fields. The first seven must have the correct value and type.

| Field | Required representation |
|---|---|
| orderId, paymentId, customerId | Stable string IDs |
| customerName | The name exactly as sent |
| subtotalCents, discountCents, totalCents | Whole cents |
| receiptId | Generated UUID string |
| processedAtUtc | UTC timestamp |

Only values at `/receiptId` and `/processedAtUtc` are excluded from comparison. Their presence and format still matter. Generated physical database keys remain in the evidence but do not participate in business equality. Additional or missing receipt properties fail the contract.

## Evidence policy

A single process writes to each fresh, dedicated database. Compare the complete committed order and payment state after each request, retaining duplicate captures. Collect changed keys from every user table with SQL Server Change Tracking in a snapshot transaction. A previously existing row must still be identifiable after deletion. Use the previous snapshot to recover its owner. Track both owners if a relationship moves. Keep the generated keys out of semantic comparison.

A disagreement is evidence of a difference. Approval also requires both targets to satisfy the independent expectations. Report proven violations as Blocked and missing evidence as Inconclusive. Only a fully observed and compliant scenario can pass. No experiment establishes overall production readiness.

Read both databases after every request, whatever the HTTP outcome, and keep a step for every request that is replayed. Record each step's expected kind, and each reply's status, raw body and any transport error. An empty or malformed body violates the contract where a receipt is expected. A reply that never arrives, because of a timeout or a dropped connection, is missing evidence, and only the database can decide that step:

- Rows that are present but wrong prove a violation: a wrong owner or amount, an extra or duplicate capture, or an unexpected change. The step is classified like any other violation.
- If rows that a new order should have written are missing, nothing is proven. The request may never have arrived, or its write may still be in flight. The step is Inconclusive and the run stops there, because later steps would be judged against the wrong state.
- If the ledger matches the contract, the step is Inconclusive and the run continues. This is always the case for a correct ledger after an exact retry, a rejected request or a failed one, because they expect no new rows.

A retry's rows were written by an earlier request, so a missing one is always a violation. Apart from the case above, stop a run early only when Shadow itself cannot gather evidence: a failed setup, an unreadable database or an invalid Change Tracking window.

## Violations and classification

Each violation records its side (Legacy or Modern), a rule ID, the business key it concerns (an order or payment ID, or the request ID when the request has no order ID), the field compared, the expected and actual values, a readable message and the orders it touches.

| Rule | Violated when |
|---|---|
| HTTP_STATUS | The reply's status is not the one the request's kind requires: 200, 400, 409 or any 5xx. |
| RECEIPT_CONTRACT | A receipt is expected, and the body is empty, not valid JSON or not an object, or a business field is missing, wrong or extra. |
| RECEIPT_METADATA | A receipt is expected, and `receiptId` is not a UUID string or `processedAtUtc` is not a UTC timestamp. |
| ORDER_STATE | An order is missing, unexpected or has a wrong field, including a customer name that differs in any code unit. |
| CAPTURE_COUNT | A payment does not have exactly one capture. |
| CAPTURE_OWNER | A capture belongs to the wrong order. |
| CAPTURE_AMOUNT | A capture has the wrong amount. |
| UNEXPECTED_CAPTURE | A capture exists for a payment that was never accepted. |
| RETRY_WROTE | An exact retry changed the ledger. |
| REJECTED_WROTE | An invalid request or a conflict changed the ledger. |
| PARTIAL_WRITE | A failed request changed the ledger: it left some or all of its rows behind. |
| EXCEPTION_MISSING | A dirty history row is not listed in `MigrationExceptions`. |
| EXCEPTION_UNEXPECTED | `MigrationExceptions` lists a legacy order ID that is clean, unknown or listed more than once. |
| UNEXPECTED_CHANGE | A row changed in any way other than an insert for the requested order. At step 0, modern's inserts are what the migration writes and are judged by the ledger rules; any update or delete there, and any change to legacy, is unexpected. |

The rows a wrongly accepted request leaves behind are judged by the ledger rules as well. For example, an invalid request that writes an order and a capture breaks HTTP_STATUS and REJECTED_WROTE at its own step, and ORDER_STATE and UNEXPECTED_CAPTURE for as long as the rows stay.

A violation's fingerprint is its side, rule, key and field. It leaves out the values, so a defect whose amount changes from step to step stays one issue. Every step compares the full ledger, so a defect at one step shows up again at every later step. A violation is New when the previous step on the same side lacked its fingerprint, and Persisting when it had it. The exception is event rules, which describe what happened at one step: its reply (HTTP_STATUS, RECEIPT_CONTRACT, RECEIPT_METADATA) or its writes (RETRY_WROTE, REJECTED_WROTE, PARTIAL_WRITE, UNEXPECTED_CHANGE). A match at the next step is a new occurrence, so these are always New. Only rules about ledger state can persist.

Each step gets one classification:

| Classification | When | Effect on the run |
|---|---|---|
| Passed | Both sides satisfy the contract and match each other. | None |
| MigrationRegression | Modern violates the contract and legacy does not. | Blocks |
| LegacyDefectFixed | Legacy violates the contract and modern does not. | Reported, never blocks |
| SharedViolation | Both sides violate the contract. | Blocks |
| NeedsReview | Both sides satisfy the contract but differ, so the rules do not cover the difference. | Blocks |
| Inconclusive | Evidence is missing and nothing is proven. | The run cannot pass |

A proven modern violation is a regression even when legacy's reply was lost. Every other classification needs the evidence it claims, so it is Inconclusive while that evidence is missing. With this contract, every receipt field has exactly one correct value, and a reply without a receipt is compared only on what the contract fixes, its status code or, for a failed request, its status class. So NeedsReview cannot occur yet. It guards against a future rule that allows more than one correct answer.

The run is Blocked if any step is a migration regression, a shared violation or needs review. Otherwise it is Inconclusive if any step is. Otherwise it passes. Legacy defects that modern fixes are listed separately. The runner exits with 0 for Passed, 2 for Blocked and 3 for Inconclusive.

Each report ends with a summary. Its headline is the issue groups. A group gathers the issues with the same side, rule and field, because one defect usually hits many orders and each order is a separate issue. Each group lists its affected keys, its number of issues and its first step. Below the groups, the summary lists every unique issue by fingerprint with its first step, last step and number of steps, the affected orders, the number of steps in each classification, and cents by order (expected, legacy and modern) after the last step.

## Reproducibility

A scenario is an ordered list. Each request in it has its own `requestId`, which names its step. Start with empty tables and replay the entire list. Never reset between the initial payment and its retry. Use a new database pair for a rerun. No shared state crosses scenarios. A test with missing or invalid tracking evidence cannot pass.
