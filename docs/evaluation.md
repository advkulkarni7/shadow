# Evaluation plan

## Known checks

The five deliberately switched variants are development examples. They demonstrate the behavior of the harness. They provide no estimate of its ability to detect new defects. The wrong-owner example replaces the coupon example and stays separate from the duplicate retry.

## Freeze and independent evaluation

1. Keep the Week 1 source inventory in `docs/baseline.sha256`. From the repository root on a system with sha256sum, run `sha256sum -c docs/baseline.sha256`. This is an integrity manifest of the initial version. Freeze a new, reviewed version before blind evaluation, including the specification, adapters, rules, normalization, engine, scoring, fixtures and package locks.
2. Use a reviewer outside the detector implementation. Give them the checkout contract, a clean modern target and isolated test infrastructure. They supply a separate candidate build per change, plus unchanged controls. They keep the labels and changed files private until verdicts are recorded. Never give unreviewed executables access to real infrastructure or secrets.
3. The reviewer runs the unchanged evaluator with each independent candidate in an isolated development environment and records the commit, dataset, run IDs and outputs. Week 1 currently uses a local source build. Rebuild the target in a separate source tree while leaving the detector files frozen. Choose the clean variant to disable all built-in demonstrations. Use the entire ordered fixture for each replay.
4. Publish true detections, missed violations, clean passes, false alarms and inconclusive attempts separately. Account for equivalent or unreachable mutations explicitly. Report once per candidate and scenario, not once per repeated symptom. If results influence implementation changes, use a new held-out set for the next evaluation.
5. If a reviewer is unavailable, use automated mutations with a predetermined protocol and report them as generated tests. Do not label developer-authored mutations as unseen.

## Next milestones

- Week 2 expands fixtures and stores a starting checkpoint plus per-request ledger changes. Replay a full scenario from its seed. Keep previous-owner information for moved and deleted keys.
- Week 3 adds a small Angular viewer over recorded JSON. Begin with the run verdict, then the discrepancy list and side-by-side evidence. Distinguish a persistent discrepancy from a newly observed change.
- Later, evaluate the frozen version against separate, independently authored candidates. A live public environment is unnecessary for the initial demonstration.
