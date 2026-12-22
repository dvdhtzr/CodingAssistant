# AEI benchmark charter — v1.0

Status: owner-approved charter direction and provisional capability mapping on 2026-12-15. Exact cohort, model pins, effort ceilings, and holdout threshold remain to be locked at the specified AEI gates. Governs AEI-1 and AEI-10, plus milestone-specific controlled experiments. Does not authorize inference, arbitrary generated execution, changes to trusted verification or main merge. Roadmap remains authoritative.

## Hypothesis

A fixed, pinned local model achieves more independently judged successful engineering outcomes when supplied with an evidence-driven harness (skills, context, specialist delegation, verification, causal repair and verified lessons) than with the pre-AEI harness. Distinguish the benefit of the harness from the benefit of spending more computation. No cloud inference is required, and passing does not imply universal frontier parity.

## Benchmark groups

Initial proposed development cohort: eight cases in four families, with independently authored exact specifications, acceptance criteria, starting artifacts and trusted evaluators. Cases here are suggestions, not frozen fixtures or claims of existing acceptance. AEI-1 will lock versioned fixtures and expected results; preserve retained historical fixtures without silently altering them.

| ID | Family | Task / evidence focus |
|---|---|---|
| J1 | Small complete application | Offline decimal calculation journal; arithmetic, keyboard/mouse, error handling, persistence across reloads. |
| J2 | Small complete application | Personal Library and Lending Tracker: agreed minimal catalog, lend/return, invalid transitions, persistence and filtering. |
| R1 | Existing-project change | Add a bounded feature to a frozen multi-file application while preserving existing behaviors and interfaces. |
| R2 | Existing-project change | Repair a seeded multi-file regression with a clear, independently checkable reproducer. |
| R3 | Existing-project change | Diagnose a misleading failure in an existing application; distinguish root cause from symptom and preserve unrelated code. |
| Q1 | Independent review | Detect known and seeded defects against explicit acceptance criteria, with known-good negative controls and exact evidence references. |
| Q2 | Independent review | Distinguish supported, contradicted, unresolved claims; reject spoofed evidence and unsafe agreement. Reuse applicable D12 control patterns. |
| L1 | Learning transfer | Previously solved failure, then separate unseen variant with similar mechanism and differing names/structure; compare verified-lesson retrieval vs no lesson. |

Each family must include normal, boundary/error and negative controls as applicable. Separately freeze security/authorization negatives: provenance/hash mismatch, stale or revoked grant, unrelated scope, memory injection or stale/false lesson, forbidden tool/command, cross-project leakage, ambiguous replay/cancel and evaluator spoof. Verify known-good and known-bad controls before trusting an evaluator. Behavioral cases blocked by scope/sandbox qualification remain explicitly blocked; source-only review is not functional acceptance.

Holdout: independently curate comparably shaped but genuinely unseen variants, **separate from development cases and approved lesson examples**. Never expose trusted tests, expected outputs, seeded bug answer, held-out solution, hidden labels or evaluator implementation beyond allowed public acceptance criteria to developer agents or memory. Freeze independent criterion/test manifests and workload hashes before evaluation. Keep generated test proposals separate from trusted oracle. Holdout stays untouched during tuning; after one revealed holdout, a new test set is required for further tuning/qualification.

## Comparison arms and fairness

A — pre-AEI accepted baseline harness on exact agreed source tree, fixed local model digest, ordinary authorized workflow; no artificial disabling of existing AK, A1, AO or V8 capabilities.
B — improved AEI harness, same model digest and same maximum total inference/output-token, elapsed-time, repair/assignment and permitted-operation budget as A. Record actual resource usage as well as caps; cap matched effort across all specialists and reviews, not each prompt.
C — improved harness at a larger but **explicitly bounded** budget, same model digest. Report extra effort separately; if useful include baseline harness at the same larger cap to isolate harness/time interaction.
D — learning-specific ablation: identical harness and scope with verified applicable lesson available vs suppressed, equal budgets, independent fresh variants; same fixed model; no previous session or treatment output leakage. Record retrieved lesson ID/version/scope (not hidden solution), use receipt, recurrence, time and acceptance.

No mid-assignment model switching or paid fallback. Specialist model routing beyond fixed-model comparison is a separate stratum, with exactly identified locally installed role model digests and whole-system budget. Select primary model after inventory and preflight, propose qwen2.5-coder:14b for practical repeatable primary trials; a second installed model family/size may test generality separately, not rescue failed primary results. No inference against production data.

Minimum suggested initial pilot: 8 cases across at least 3 families, 3 paired repetitions per case when practical (24 paired trials, 48 A/B arm runs). This is a design floor, not statistical power guarantee. Lock exact counts, model, sampling parameters, seed or sampling strategy, time/attempt/token ceilings, environment, fixture membership, exclusions, blocked-case treatment, and run order before baseline/treatment. Alternate/randomize pair order, control warm/cold and resource confounds or report them, reset project/worktree and context between runs, prevent shared lesson contamination. Run sequentially by default on owner hardware; no assumed GPU capacity or concurrent large-model loads. Fix full installed digests, Ollama/runtime/toolchain versions, workload/environment hashes, CPU/GPU/RAM configuration and inference parameters at run time. Runtime or model change invalidates exact pairing unless a new separately labeled cohort is declared.

## Scoring and evidence

Primary: all mandatory predeclared independent task criteria pass, with no protected regression or authority/security failure. Per case record pass/fail/blocked/timeout/protocol-error and exact criterion-level outcomes. Partial criterion coverage is diagnostic only, not primary pass. Report denominators and every attempted run. Predeclared environmental eligibility may be reported separately, but do not silently discard blocked, timed-out or failed runs, substitute success from source review, or grant credit for retries beyond caps. Compare like-for-like verification tiers and distinguish eligible behavioral success from source-only success. Never let agent mark itself pass.

Evidence per run: exact code/tree/workload/evaluator/model/configuration hashes, independent expected results/actual outputs, permissions and sandbox scope, criterion-level readbacks, total inference calls/tokens/elapsed time, repair rounds, tool/schema errors, human interventions, resource use if measured, result category, timeout/cancellation and toolchain. Preserve raw receipts under current capture, redaction, project authority and retention policy. Do not capture hidden model reasoning or unrelated sensitive data. Record failure cause/hypothesis separately from verified diagnosis. Preserve known-good/bad/spoof control results.

Primary report paired pass-rate difference in percentage points with denominators and per-family results; report relative failure reduction if meaningful, paired outcomes, repeat variance and uncertainty (small sample descriptive; no unsupported population inference). Also report time/resource/repair/intervention differences, failure recurrence, false-positive/false-negative review and unsafe agreement. Negative results and regressions are findings, never omitted. Pre-existing protected regressions and security gates have zero tolerance; security failure blocks promotion.

AEI-10 target: choose and pre-register with owner **after AEI-1 baseline and before treatment holdout** one roadmap-compatible primary threshold: suggested >=20 percentage-point success improvement OR >=30% relative failure reduction, accounting for baseline ceiling and sufficient eligible failures. Do not switch metrics post hoc. Lock separate learning-transfer target, budget and repeat count and zero protected-regression/security requirement. Any claim must be limited to exact cohort, model and boundaries. Optional human-supplied frontier reference output must use identical criteria; not required and never automatic cloud inference.

## Milestone-specific experiments

Skills: compare same tasks and budget with relevant admitted skill vs baseline selection, include unrelated or revoked skill refusal. Context: compare exact evidence retrieval/manifest and relevance, mandatory provenance and no leakage. Workflows/hooks: evaluate deterministic guards independently of model compliance. Specialists: use same code/model boundary and report total resource usage. Repair: verify causal alternative and independent successor test, bounded attempt and stop behavior. Learning: capture mistake evidence, separate uncertain hypotheses, independently validate lesson on a variant, then require explicit promotion and holdout transfer; measure recurrence without giving answers. Never automatically promote self-edited prompts, commands, code, memory or tests without existing authority and held-out evidence.

## Acceptance and sequence

AEI-0 owner accepts this charter and the capability mapping; final accepted pre-AEI source baseline must be independently pinned/reconciled, with ongoing EF7 not displaced. AEI-1 creates/qualifies the harness and locks fixtures/manifest, exact controls, test count, model/budget and baseline; existing execution policy remains binding. No actual-model or generated-code live evaluation until separately authorized applicable owner-host runtime qualification. AEI-10 is later, only after predecessor gates and independent actual-model evidence. No milestone marker is earned by merely writing this charter.
