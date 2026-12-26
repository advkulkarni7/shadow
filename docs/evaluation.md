# Evaluation plan

## Known checks

The five deliberately switched variants are development examples. They demonstrate the behavior of the harness. They provide no estimate of its ability to detect new defects. The wrong-owner example replaces the coupon example and stays separate from the duplicate retry.

## Freeze and independent evaluation

1. Freeze each reviewed version with an annotated Git tag. `week-1` marks the Week 1 code exactly as it was imported. To check the working tree against a tag, run `git diff --stat week-1` from the repository root. It lists every tracked file that differs, so no output means nothing changed. Before blind evaluation, tag a new reviewed version, `eval-v1`. The tag covers the specification, adapters, rules, normalization, engine, scoring, fixtures and package locks. Never move a tag once it is published. Tag a new version instead.
2. Use a reviewer outside the detector implementation. Give them the checkout contract, a clean modern target and isolated test infrastructure. They supply a separate candidate build per change, plus unchanged controls. They keep the labels and changed files private until verdicts are recorded. Never give unreviewed executables access to real infrastructure or secrets.
3. The reviewer runs the unchanged evaluator with each independent candidate in an isolated development environment and records the commit, dataset, run IDs and outputs. Week 1 currently uses a local source build. Rebuild the target in a separate source tree while leaving the detector files frozen. Choose the clean variant to disable all built-in demonstrations. Use the entire ordered fixture for each replay.
4. Publish true detections, missed violations, clean passes, false alarms and inconclusive attempts separately. Account for equivalent or unreachable mutations explicitly. Report once per candidate and scenario, not once per repeated symptom. If results influence implementation changes, use a new held-out set for the next evaluation.
5. If a reviewer is unavailable, use automated mutations with a predetermined protocol and report them as generated tests. Do not label developer-authored mutations as unseen.

## Status

- Done: a seeded 100-order scenario, the run summary with issue groups and New/Persisting tracking, and the Angular viewer over the recorded runs.
- The first evaluation used the automated path in step 5, frozen at the `eval-v1` tag. The results, misses included, are in [evaluation-results.md](evaluation-results.md).
- To rerun the first evaluation end to end, check out `eval-v1`, for example with `git worktree add ../shadow-eval-v1 eval-v1`. The live tree has moved on to contract 2.0, so its apps, rules and scenarios are no longer the ones that evaluation used. [`eval/v1/Program.cs`](../eval/v1/Program.cs) is a frozen copy of the modern checkout at `eval-v1`. The mutation tests read it, so they keep checking the V1 plan, all 67 candidates in seed order and the 12 committed patches against the source they were made from. A test pins its SHA-256 to the tag's.
- The second evaluation followed contract 2.0's rules for invalid input and conflicting reuse, with a new mutant set and seed. It is frozen at the `eval-v2` tag, and its results, misses included, are in [evaluation-results-v2.md](evaluation-results-v2.md).
- Not done, and outside the finished project: a reviewer-written set of mutants, and, before 1,000 or more orders, a starting checkpoint plus per-request ledger changes.

## Second evaluation (V2)

The plan in [`eval/mutation-plan-v2.json`](../eval/mutation-plan-v2.json) is fixed before any V2 mutant is built, and Shadow is frozen at the `eval-v2` tag before any mutant is scored. It uses the same seven operators and the same scope rules as the first evaluation, with a new seed, 20261227.

- **Scope.** Modern's checkout handler and its helpers, which now include validation, conflicts, names and the idempotency table, and the migrator: its migration loop, its write helper and its ticket checks. Lines that mention a variant, and the blocks such lines open, stay out, and so does startup code.
- **Candidates.** Every candidate from both files is listed, then shuffled once with the seed. They are built and started in that order until 15 have done both. A candidate that does not build or does not start is listed as invalid and never scored; any after the fifteenth are listed as not used.
- **Ground truth.** Recorded for every kept mutant before Shadow runs on any of them. Each of the seven scenarios is replayed against the unmutated twin builds and against the mutant. A scenario with a history seeds legacy's tickets, runs the migrator and dumps modern's database after the migration as step 0. A request that carries a payment fault gets the same temporary trigger Shadow uses. A modern mutant runs with the unmutated migrator, and a migrator mutant with the unmutated modern app.
- **Scoring.** The frozen Shadow runs every scenario against every mutant. A mutant is detected only if Shadow blocks at a step where its behaviour differed. The results report detected, missed, inconclusive, equivalent and invalid counts, false alarms on clean runs from the source tree and from the twin builds, a one-sided 95% lower bound, whether the first block is the first difference, and how many New violations appear at steps where the mutant did not differ.
- **The V1 blind spot.** The four V1 mutants that were equivalent (M01, M02, M03 and M06, which changed only validation or conflict paths) are ported to the V2 code, the same one-line change at the same logical site, and scored the same way. They are reported apart from the headline result.

