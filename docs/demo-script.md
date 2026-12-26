# Demo script · about 2 minutes

A walkthrough of the [live viewer](https://advkulkarni7.github.io/shadow/) to record. The **On screen** lines say what to click; the **Say** lines are the narration. Every number below comes from the recorded runs in `examples/`.

Before recording, open the viewer in a fresh browser window at the run list, about 1280 pixels wide.

---

**0:00 · The hook** (about 20 seconds)

On screen: in the run list, click **sample-100-mispost**.

Say: "This is a fictional store being migrated: a legacy checkout and its modern replacement. Shadow replayed the same 107 checkout requests against both. Look at the money. Every side holds exactly $47,645.37. The totals match to the cent, and yet all 100 orders hold the wrong amount."

On screen: point at the yellow line "Totals match, but the allocation doesn't", then at the first rows of the cents table. ORD-0001 should hold $6.14 and holds $47,645.37.

**0:20 · What went wrong** (about 20 seconds)

On screen: point at the **Issue groups** box (2), then the first group: `CAPTURE_OWNER` on `orderId`, 99 keys, first at REQ-0002.

Say: "Shadow doesn't stop at totals. It checks where each payment landed, against a written contract. This is one defect, the payment recorded on the wrong order, hitting 99 orders. Shadow groups them, so it reads as one problem, not 99. It started at the second request."

**0:40 · The moment it happened** (about 30 seconds)

On screen: click **REQ-0002** in the group's First step column. The step inspector opens with the PAY-0002 capture highlighted.

Say: "Here's request 2. Both apps sent the same receipt; Shadow says the receipts match, apart from two generated fields. But in the ledger, legacy put payment 0002 on order 0002, and modern put it on order 0001."

On screen: scroll to **Changed keys**. Modern shows two inserts: a purchase owned by ORD-0002 and a capture owned by ORD-0001.

Say: "SQL Server Change Tracking shows the evidence: modern inserted the capture under the wrong order. A receipt comparison alone would have called this migration a pass."

**1:10 · A hundred orders, still readable** (about 20 seconds)

On screen: click **Next New issue**. It goes to REQ-0003. Then set the step list's **Show** filter to *Migration regression (106)*.

Say: "Every later request repeats the problem. Shadow marks each violation as New when it first appears and Persisting after that, so I can jump from new problem to new problem instead of scrolling through 107 steps."

**1:30 · Finding one order** (about 15 seconds)

On screen: click **Issues** in the header and type `PAY-0042` in the search box. One issue remains. Click it to open REQ-0044.

Say: "Support asks about payment 42? Search for it and you land on the exact request where it went wrong."

**1:45 · The close** (about 15 seconds)

On screen: open the run picker and choose **sample-100 / clean**. It passed, and every order matches.

Say: "The clean migration passes. I also tested Shadow against 12 generated mutants of the modern code. It caught all 8 that changed behavior, at the first request each one changed it, including one whose receipts were perfect and only the stored amount was wrong. With 8 mutants, that's consistent with a detection rate as low as about 69 percent, and the other 4 touched code these scenarios never run. The method and the limits are in the repo."

---

If there's time for a second take, the duplicate run is a good contrast. On **sample-100-duplicate** the totals differ: $47,645.37 expected and $50,793.28 in modern, with 7 orders off, all from retries that were charged twice.
