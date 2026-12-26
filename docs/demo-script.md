# Demo script · about 2 minutes

A walkthrough of the [live viewer](https://advkulkarni7.github.io/shadow/) to record. The **On screen** lines say what to click; the **Say** lines are the narration. Every number below comes from the recorded runs in `examples/`.

Before recording, open the viewer in a fresh browser window at the run list, about 1280 pixels wide.

---

**0:00 · The hook** (about 20 seconds)

On screen: in the run list, click **Start here**. It opens *Payment on the wrong order* on 100 generated orders.

Say: "This is a fictional store being migrated: a legacy checkout and its modern replacement. Shadow replayed the same 107 checkout requests against both. Look at the money. Every side holds exactly $47,645.37. The totals match to the cent, and yet all 100 orders hold the wrong amount."

On screen: point at the red **Blocked** stamp and the sentence "Totals match, but all 100 orders hold the wrong amount." Then point at the money bars: the expected money is spread over 100 slices, and modern's sits in one red slice. Below the bars: ORD-0001 should hold $6.14 and holds $47,645.37.

**0:20 · What went wrong** (about 20 seconds)

On screen: point at the first of the two findings, **Payment recorded on the wrong order**: 99 payments, from REQ-0002. Its rule, `CAPTURE_OWNER` on `orderId`, is in the small print.

Say: "Shadow doesn't stop at totals. It checks where each payment landed, against a written contract. This is one defect, the payment recorded on the wrong order, hitting 99 orders. Shadow groups them, so it reads as one problem, not 99. It started at the second request."

**0:40 · The moment it happened** (about 30 seconds)

On screen: click **REQ-0002** in the first finding. The step opens with one line: "Modern recorded payment PAY-0002 on order ORD-0001 instead of ORD-0002." Point at the table below it: both receipts say ORD-0002, ticked; modern's database says ORD-0001, struck through in red, should be ORD-0002.

Say: "Here's request 2. Both apps sent the same receipt. But in the database, legacy put payment 0002 on order 0002, and modern put it on order 0001."

On screen: open **Changed keys** under Evidence. Modern shows two inserts: a purchase owned by ORD-0002 and a capture owned by ORD-0001.

Say: "SQL Server Change Tracking shows the evidence: modern inserted the capture under the wrong order. A receipt comparison alone would have called this migration a pass."

**1:10 · A hundred orders, still readable** (about 20 seconds)

On screen: click **Next new finding**. It goes to REQ-0003. Then set the step list's **Show** filter to *Migration regression (106)*.

Say: "Every later request repeats the problem. Shadow marks each finding as new when it first appears and carries it after that, so I can jump from new problem to new problem instead of scrolling through 107 steps."

**1:30 · Finding one order** (about 15 seconds)

On screen: click **Issues** in the header and type `PAY-0042` in the search box. One issue remains. Click it to open REQ-0044.

Say: "Support asks about payment 42? Search for it and you land on the exact request where it went wrong."

**1:45 · The close** (about 15 seconds)

On screen: open the run picker and choose **sample-100 / clean**. It passed, and every order matches.

Say: "The clean migration passes. I also tested Shadow against 12 generated mutants of the modern code. It caught all 8 that changed behavior, at the first request each one changed it, including one whose receipts were perfect and only the stored amount was wrong. With 8 mutants, that's consistent with a detection rate as low as about 69 percent, and the other 4 touched code these scenarios never run. The method and the limits are in the repo."

---

If there's time for a second take, the duplicate run is a good contrast. On **sample-100-duplicate** the totals differ: $47,645.37 expected and $50,793.28 in modern, with 7 orders off, all from retries that were charged twice.
