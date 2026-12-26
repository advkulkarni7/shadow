# Demo script · about 2 minutes

A walkthrough of the [live viewer](https://advkulkarni7.github.io/shadow/) to record. The **On screen** lines say what to click; the **Say** lines are the narration. Every number below comes from the recorded runs in `examples/`.

Before recording, open the viewer in a fresh browser window at the run list, about 1280 pixels wide.

---

**0:00 · The hook** (about 20 seconds)

On screen: in the run list, click **Start here**. It opens *Payment on the wrong order* on 100 generated orders after a cutover.

Say: "This is a fictional store being migrated: a legacy checkout and its modern replacement. Legacy's existing orders were migrated first, then Shadow replayed the same 130 checkout requests against both. Modern holds exactly the $60,908.18 it should, and every receipt matched legacy's. Yet 101 orders hold the wrong amount."

On screen: point at the red **Blocked** stamp and the sentence "Totals match, but 101 orders hold the wrong amount." Then point at the money bars: the expected money is spread over the orders, and modern's sits in one red slice. Below the bars: ORD-0001 should hold $46.11 and holds $48,996.28.

**0:20 · The moment it happened** (about 25 seconds)

On screen: point at the first finding, **Payment recorded on the wrong order**: 100 payments, from REQ-0001. Click **REQ-0001**. The step opens with one line: "Modern recorded payment PAY-0001 on order ORD-H-0001 instead of ORD-0001." Point at the table below it: both receipts say ORD-0001, ticked; modern's database says ORD-H-0001, struck through in red, should be ORD-0001.

Say: "Here's the first new order after go-live. Both systems sent the same receipt. But modern put the payment on an order it had migrated from legacy. A receipt comparison would have called this migration a pass."

**0:45 · The cutover** (about 30 seconds)

On screen: open the run picker and choose **cutover / no-backfill**, then **Steps**. The first step is **MIGRATION**: "Passed. The migration copied 5 orders and listed 5 dirty rows as exceptions, as the contract says." Point at ORD-H3, whose $10.005 discount became $10.01, and at the dirty tickets listed with their reasons.

Say: "Before any request, Shadow checks the migration itself, row by row: every clean ticket copied exactly, every dirty one listed with a reason, nothing dropped. It passes every data check."

On screen: click **Next new finding**. It goes to REQ-4: "Modern answered ORD-H2 with HTTP 500 instead of a receipt."

Say: "Then a customer retries an order from before go-live, and modern fails. The migration never filled in modern's idempotency table, so modern doesn't recognize its own old order. Only replaying traffic on top of the migrated data shows that."

**1:15 · What the customer sees** (about 20 seconds)

On screen: choose **names / garbled-name** and open **REQ-7**. Point at the name: "Łukasz Wiśniewski" should be, "Lukasz Wisniewski" found, with Ł and ś marked. Then open **REQ-14**: "Modern answered ORD-H with HTTP 409 instead of a receipt."

Say: "Not every defect is about money. Modern's name column can't hold these characters, so it replaces them, though the first receipt still looked right. When the customer retries their order, they get a 409: the store no longer recognizes them."

**1:35 · The close** (about 25 seconds)

On screen: open the run picker and choose **sample-100 / clean**. It passed, step 0 included.

Say: "The clean migration passes. I tested Shadow against 15 generated mutants of the modern checkout and the migrator. It caught all 11 that changed behavior, each at the first step where it changed. With 11, that's consistent with a detection rate as low as about 76 percent. The first evaluation caught 8 of 8, and three of the four mutants it couldn't see are now caught. The method and the limits are in the repo."

---

If there's time for a second take, the duplicate run is a good contrast. On **sample-100 / duplicate** the totals differ: $60,908.18 expected and $67,739.68 in modern, with 15 orders off, all from retries that were charged twice.
