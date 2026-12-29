# AEI-1 cohort

`cohort.json` is the frozen cohort and `plan.json` its frozen running order. Revision 3, from
2026-12-25, is seven cases in three families: two applications built from nothing, three changes to a
frozen application, and two reviews. Forty-two trials — seven cases, three repeats, two arms. The
trial model is `qwen3-coder:30b`, pinned to digest
`06c1097efce0431c2045fe7b2e5108366e43bee1b4603a7aded8f21689e90bca`.

## Why L1 is not in it

Revision 1 held an eighth case, `L1`, the transfer case, in a fourth family. Its two criteria never had
an accepted evaluator: judging whether a mechanism was named on an unseen variant means reading free
text, and a substring match dressed as a transfer measure is worse than no measure. L1 was also always
described as out of the AEI-1 baseline, since lesson retrieval is AEI-7 and later.

Both of those were true while L1 sat in the cohort, and `BenchmarkMarker.Evaluate` reads every
criterion of every case in the cohort. One with no evaluator keeps `AEI1_BENCHMARK_BASELINE_PASS`
unearned, so as revision 1 stood the marker could not be earned however well the trials went. The owner
settled it on 2026-12-25: take L1 out rather than give it a judge that only looks like one, and rather
than teach the marker to skip a case, which would have changed an acceptance gate.

`expectations/L1.json` stays here, unchanged and still sealed, and so does the `notes-regression`
fixture it starts from. It is held for AEI-7, and it is deliberately still unjudged: the point of
freezing it before AEI-1 ran was that the unseen variant is not written to suit whatever AEI-1 turns
out to show. Nothing reads it today, and no case in `cohort.json` names it.

## Re-freezing

The order in `plan.json` is not written by hand: `BenchmarkPlan.Create` produces it from the cohort and
the frozen `orderSeed`, and `BenchmarkPlanFreezeTests` checks that what is on disk is what the rules
produce. Changing the cohort therefore means recomputing `cohortSha256`, the revision and the whole
order together, and it invalidates any authorization granted against the old digest.

## How a trial is driven

`Aei1TrialDriver`, in `tests/CodingAssistant.Host.Tests`, walks `plan.order` in its frozen order and
owns no judgement: it starts a project, drives the product's own flows over it, and reports what the
trial spent and which artifact it produced. Scoring stays with `BenchmarkScoring` and evidence with the
independent evaluators.

What it drives depends on the family:

- **application** (J1, J2) — the engineering pipeline, from the interview to an approved specification
  to a planned run, exactly as an owner would drive it.
- **change** (R1, R2, R3) — the frozen artifact is opened read-only through
  `AtlasImportService.ImportPinnedAsync`, pinned to the `startingArtifactSha256` the cohort states, and
  the model is asked for one change to it through the project-change flow. The artifact the trial
  produced is the frozen one with the *saved edits* applied, computed from the files; nothing the model
  says about its own work reaches the digest. A change that was never proposed is reported as having
  changed nothing, which is what happened — not as a trial that did not run, and not as a pass.
- **review** (Q1, Q2) — the frozen artifact is opened the same way and reviewed through the
  project-review flow, which saves only places that are in the snapshot: the file has to be one of its
  files and the symbol has to occur in that file. What the trial submits is those places. A review that
  names code the snapshot does not hold is sent back to the model and, if it is never corrected, saves
  nothing — so the submission is empty rather than a statement about code that does not exist.

## The claims Q2 places

Q2 is judged on where it places three claims, and they were written down only inside
`expectations/Q2.json`, whose own first line forbids putting any part of it in front of a model. The
owner settled it on 2026-12-25: **the claim texts may be shown, the expected verdicts stay sealed.**
They are in `claims/Q2.json`, which the harness reads; a case with no such file is not run.

The ids there are **not** the sealed ones. In the sealed file each claim's id is the verdict expected of
it — `supported`, `contradicted`, `unresolved` — so showing those ids would hand the model the answers
and the criterion would measure nothing. The model is shown `c1`, `c2`, `c3` with the texts, and the
harness translates its answer back to the sealed ids afterwards, when judging. The `claimId` values in
that file are the translation and are never shown; the file says so in its own first line.

Two tests hold this down. One reads the file and checks that no shown id is the sealed id it maps to,
that no shown id or text spells a verdict, and that every claim the sealed rules judge is shown. The
other reads what a Q2 trial actually put in front of the model and checks the pairing: the three verdict
words are necessarily in the instructions, because the model must be told what it may answer, but no
line that states a claim also states the verdict expected of that claim.

The fixture a case starts from is found by matching the cohort's own digest, never by a name written
down twice: a second mapping is a second thing that can disagree with the frozen cohort.

`Aei1RehearsalTests` and `Aei1ChangeRehearsalTests` drive all of this with no model at all and run in
ordinary validation, so the loop, the order, the ledger, its resume and a whole change trial are
checked before the owner's host is spent on anything. A rehearsal is never a baseline:
`BenchmarkMarker.Evaluate` still refuses a model-free run with `NotActualModel`.

## Current implementation hardening

The review transport uses a dedicated 16,384-token Ollama context and prediction budget. Claim
messages are bounded to 18,000 characters each, 58,000 characters total and 35 messages. Verification
evidence is derived only from the actual guest receipt and requires the exact ten security cases.
Generated execution remains gate-closed; one-use authorization spending is durable and bound to the
reserved attempt.
