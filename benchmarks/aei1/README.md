# AEI-1 cohort

`cohort.json` is the frozen cohort and `plan.json` its frozen running order. Revision 2, from
2026-12-25, is seven cases in three families: two applications built from nothing, three changes to a
frozen application, and two reviews. Forty-two trials — seven cases, three repeats, two arms.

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
