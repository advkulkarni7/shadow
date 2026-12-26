# Evaluation plan

## Known checks

The five deliberately switched variants are development examples. They demonstrate the behavior of the harness. They provide no estimate of its ability to detect new defects. The wrong-owner example replaces the coupon example and stays separate from the duplicate retry.

## Freeze and independent evaluation

1. Freeze each reviewed version with an annotated Git tag. `week-1` marks the Week 1 code exactly as it was imported. To check the working tree against a tag, run `git diff --stat week-1` from the repository root. It lists every tracked file that differs, so no output means nothing changed. Before blind evaluation, tag a new reviewed version, `eval-v1`. The tag covers the specification, adapters, rules, normalization, engine, scoring, fixtures and package locks. Never move a tag once it is published. Tag a new version instead.
2. Use a reviewer outside the detector implementation. Give them the checkout contract, a clean modern target and isolated test infrastructure. They supply a separate candidate build per change, plus unchanged controls. They keep the labels and changed files private until verdicts are recorded. Never give unreviewed executables access to real infrastructure or secrets.
3. The reviewer runs the unchanged evaluator with each independent candidate in an isolated development environment and records the commit, dataset, run IDs and outputs. Week 1 currently uses a local source build. Rebuild the target in a separate source tree while leaving the detector files frozen. Choose the clean variant to disable all built-in demonstrations. Use the entire ordered fixture for each replay.
4. Publish true detections, missed violations, clean passes, false alarms and inconclusive attempts separately. Account for equivalent or unreachable mutations explicitly. Report once per candidate and scenario, not once per repeated symptom. If results influence implementation changes, use a new held-out set for the next evaluation.
5. If a reviewer is unavailable, use automated mutations with a predetermined protocol and report them as generated tests. Do not label developer-authored mutations as unseen.

## Next milestones

- Week 2 expands fixtures and stores a starting checkpoint plus per-request ledger changes. Replay a full scenario from its seed. Keep previous-owner information for moved and deleted keys.
- Week 3 adds a small Angular viewer over recorded JSON. Begin with the run verdict, then the discrepancy list and side-by-side evidence. Distinguish a persistent discrepancy from a newly observed change.
- Later, evaluate the frozen version against separate, independently authored candidates. A live public environment is unnecessary for the initial demonstration.
