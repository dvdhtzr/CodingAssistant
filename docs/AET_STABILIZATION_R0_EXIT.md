# R0 exit review and R1 implementation baseline — 2026-11-30

Status: R0 design/source audit COMPLETE; runtime validation and original AET qualifications remain open. This is not a qualification pass. Read AET_STABILIZATION_R0_AUDIT.md for the detailed inventory and ADR. No behavioral changes in this document.

## Baseline and evidence

Verified main d0eb62fad692463c90e035962a13f6fa82686951; PR #239 head 9281ad0d9e2cf26cbdc5f790d130b80230eb2c5e; PR #238 e91a26cb6e44f4be04004cb7c86e330e3a681bc4; PR #240 head 73f23a84c7edeb0213a81be699fb5297953c48f7. All three reported clean/mergeable before this documentation update. Last #239 commit changes only local smoke variable names, resolving naming collisions; not a behavioral change. Historical owner-reported Phase2 851 checks and Full 677.9s are retained as reported, but exact HEAD/report contents have not been independently established here. No tests run here. Do not infer live convergence from those results.

Select #239 exact HEAD as R1 implementation parent to preserve all strict recheck/review fixes; use a stacked R1 branch/PR targeting #239's branch, not main. Documentation remains independently reviewable in #240. This permits implementation without prematurely merging any existing PR. Owner explicitly authorizes merges separately. Recheck ancestry before integration; #238 remains independent. No cherry-pick duplication. Add stabilization status references to stacked PR and update #240 status. Once approved, integrate docs, #239, then R1 in dependency order, retarget stacked PR only after verifying ancestry; reconcile AET_PROGRESS.md. No main merge in this session.

## First-slice contract and fixtures

Pinned [IssueVerificationStore.cs](https://github.com/dvdhtzr/CodingAssistant/blob/9281ad0d9e2cf26cbdc5f790d130b80230eb2c5e/src/CodingAssistant.Api/Review/IssueVerificationStore.cs#L156-L209) ParseCore: nonempty raw <=8000 chars; case-insensitive known fields, disallow unmapped fields; allowed four outcomes; trimmed rationale 12–1500, no control chars; same vs changed run constraints; challenge architecture SHA must match actual challenge and architecture proposal; no architecture SHA on other outcomes; evidence is required except InsufficientEvidence with both line/evidence null; when supplied, 1-based actual candidate line, trimmed exact case-sensitive substring 1–500. Preserve actual acceptance, including optional evidence semantics for InsufficientEvidence, case-insensitive parsing, existing trim behavior. Do not impose new required-field/duplicate-field restrictions during behavior-preserving migration.

Existing [Phase2 fixtures L4750–4829](https://github.com/dvdhtzr/CodingAssistant/blob/9281ad0d9e2cf26cbdc5f790d130b80230eb2c5e/tests/CodingAssistant.Phase2.Smoke/Program.cs#L4750-L4829): originating Lead receipt, out-of-range line retry, no tools, exact selected model/purpose; eight categories (evidence mismatch, short/control/long/missing rationale, unexpected architecture, outcome context, missing evidence), actual host excerpt not rejected text, strict direct parser rejection, two failed attempts stop; static assessment remains unverified. Preserve every fixture. Add tests for shared runner phase discrimination, success and retry, provider truncation/thinking-only, nonretryable transport/authority, cancellation, bounded retry and category-only diagnostics. Add explicit parser cases for size, invalid/unknown JSON, outcome, valid null evidence, exact case, challenge binding and evidence boundaries as relevant; remaining root-cause and QA role fixtures before broad migration. Existing tests are inspected, not executed. First slice must run Phase2 and full Windows on exact branch head before claiming regression acceptance.

## SQLite and startup compatibility

TaskStore constructor L48–170 opens private WAL database, enables foreign keys per connection, initializes IssueVerificationStore before CollaborationStore; current verification table is success-only, binding_sha256 migration additive, existing rows default empty. CollaborationStore has composite primary key (collaboration_id,sequence) on steps and nullable reference_id; references link within same transaction as actual assessment. R1 first slice is in-memory processing only; no DB or startup change. R2 proposed additive journal must be initialized after required tables, with versioned schema/unique logical action + attempt, no backfilled successful receipts from null links, no reinterpretation of historical failed sessions. Migration tests must create representative pre-R2 DB with completed, failed, interrupted and unlinked steps, restart twice, preserve rows/foreign keys, detect stale binding, reject duplicate commit, verify no startup inference or source replay. R2 cannot mark a failed historical action automatically resumable without sufficient binding. Existing process-interruption vs owner cancellation semantics stay unchanged until explicit R2 tests. No migration has been implemented or tested in R0.

## Original 20 mandatory scenarios — carry-forward matrix

Original wording and existing model-free evidence remain in AET_ROADMAP.md / AET_ACCEPTANCE_AUDIT.md; the latter reports 7 fully model-free covered, 13 partial at b1f68fb, no full scenario acceptance. This maps stabilization work to them, not replaces them.

| Original scenario number | Stabilization obligations |
|---|---|
| 1 independent architectural defect, no source write | R1 review contracts, R3 live review quality, R4/R5 independent evidence |
| 2 autonomous assign/repair/verify | R2 exact action recovery, R4 live convergence, R5 G1 and G5 |
| 3 engineer challenge with approved evidence | R1 recheck preserves challenge binding, R2 freshness, R4 live challenge |
| 4 QA finds functional defect after code review | R1 review separation, R5 qualified runtime |
| 5 repair triggers rebuild/review/regression | R2/R4 exact continuation, R5 qualified rebuild and regression |
| 6 source revision invalidates approvals | R2/R4 stale negatives |
| 7 TL safely reorganizes dependencies | R2 preserve adaptive work, R4 live planning |
| 8 productive repair beyond three cycles | R2 distinguish per-response retry from repair cycles; R4/R6 bounded productive progress |
| 9 ineffective repair changes strategy or escalates | R2 preserve root-cause receipts and progress policy; R4 live fault scenarios |
| 10 reject unauthorized writes | R1/R2/R4 fail closed, preserve source-only writer |
| 11 malformed/truncated output cannot corrupt state | R1 strict parser, R2 atomic effects, R4 injection |
| 12 interruption preserves messages/assignments without duplication | R2/R4 restart and concurrency tests |
| 13 enforce inference capacity | R1 preserve scheduler, R3/R4 measure |
| 14 visible actual interactions | R1/R2 diagnostics, R4/R7 UI evidence |
| 15 scrolling pause does not pause work | R4/R7 existing UI regression |
| 16 Code Atlas reflects persisted source | R1 keep inspection, R2 preserve post-commit events, R4 regression |
| 17 missing verification blocks delivery | R2/R4 negative gate, R5 G1–G5 |
| 18 retrospective matches evidence | R4/R5/R6 metrics and receipts, R7 original gate |
| 19 existing projects survive schema migration | R1 no migration; R2/R4 migration and restart tests |
| 20 existing interview/MCQ/switching/models/architecture/launcher | R1 later migrations and full regression; R4/R7 owner-host UI |

R0 exit criteria: current-state diagram, operation matrix, transaction and boundary inventory, source-supported hypotheses, target architecture, migration and PR strategy, first-slice test contract and scenario mapping delivered. R3 initial screening proposed 20 trials per operation/model; R6 proposed 5 consecutive verified runs across 3 projects, zero routine interventions after approvals, zero unauthorized/duplicate/fabricated effects. Treat these as provisional qualification design defaults; freeze exact fixtures, model settings, denominators and thresholds before live tests. No change to original acceptance gates. Broader legacy direct paths remain outside first migration, not claimed fully audited. No live causal proof for all failures. 

R1.1/R1.2 first increment: operation-identified bounded runner with per-attempt typed provider vs parser phase, explicit retry whitelist, sanitized callback, cancellation, fresh attempt context and contract-local corrective feedback. Migrate only original-finding recheck, preserve its current two attempts, parser, prompts, provider purposes, no-tool policy, root-cause context, receipt admission/commit and final failure. No provider schema change or persistent recovery in this increment. R1 qualification pending compilation/test on owner host. R2 durable action recovery later.
