# V2 completion plan

Status: **approved as the single working sequence, 2026-12-03.** Work follows this order. Anything outside it waits until the step it depends on is done, unless the owner reorders it.

Active gate: **Step 3 — V8 review, repair and autonomous collaboration**, following AO3 final acceptance with the owner-approved evidence disposition (2026-12-06). Steps 1 and 2 are closed by disposition. PR #310 merged at `e6eaebbd`; PR #311 merged at `fc2e8a40` following Windows recovery regression. PR #312 merged at `49a9b804`; PR #313 merged at `5b5b5c95`; PR #314 merged at `7d24720e`; PR #315 merged at `54e05d43`; PR #316 merged at `67cf165a`; PR #317 merged at `00f321ab`; PR #318 merged at `a422c277`; PR #319 merged at `250e82df`; PR #320 merged at `d21ef7c7`; PR #321 merged at `d8ada883`; PR #322 merged at `382e8151`; PR #323 merged at `651eec41`; PR #324 merged at `c810a923`; V8 is active on `feature/v8-operational-acceptance`. See [coordinated roadmap](COORDINATED_ROADMAP.md).

Scope: finish the v2 port (V7 to V10) and the AET acceptance gates that sit alongside it. v1 remains the product until the V10 cutover, and cutover needs the owner's explicit authorization.

## Current state (last recorded counts)

- Endpoint parity: V7 disposition records 91 Ported/Replaced, 3 Staged and 30 V8 rows requiring reconciliation. These are historical classifications, not a current implementation count. Audit V8 rows against routes, contracts and evidence before reclassification.
- V7: formal disposition closed via PR #304; three restricted routes remain blocked by execution promotion or V8 delivery evidence. See [disposition](V7_CLOSEOUT_DISPOSITION.md).
- V8: substantial review, repair, recheck, disposition, work-plan and recovery code integrated through #290–#300, #306 and #307. Full route/behavioral acceptance remains open; historical counts are not current; 30-route registration audit completed in V8 continuation.
- V9: product frontend not started, scope undefined; separately authorized Observatory frontend foundation is not V9 acceptance.
- V10: not started, owner authorization required.
- AET acceptance: scenarios 2, 7, 8, 9 and 12 have model-free evidence. Live-model runs are AET-11 owner-host gates.

## Sequence

### Step 1. Land the open branch (closed 2026-12-03)
- Review `feature/aet6-scenario7-workplan` and its commits since `a42ea0b`.
- Verify locally (GitHub Actions is unavailable). There is no `tools\verify.ps1` in this repository, and `Test-CodingAssistant.ps1` is the v1 runner, so from `v2/` run: `dotnet format CodingAssistant.slnx --verify-no-changes`, `dotnet build CodingAssistant.slnx`, `dotnet test CodingAssistant.slnx`, and `dotnet ef migrations has-pending-model-changes --project src\CodingAssistant.Infrastructure --startup-project src\CodingAssistant.Infrastructure`.
- Merge to `main` on the owner's authorization.
- **Exit:** `main` contains the AET-6 work; the v2 test suite passes on `main`.
- **Closed:** PR #300 merged by owner authorization at `7eac7d5`; `main`'s tree is identical to the branch tree the owner verified locally (format, build, full v2 suite, EF no pending changes). Review fixes and deferred gaps are recorded in `SLICES.md`.
- **Estimate:** 1 session.

### Step 2. Close V7 (execution; formal disposition closed via #304)

Historical work items below are retained for provenance. The three explicit blocked routes are tracked in the V7 disposition; do not reopen V7 or lift the gate implicitly.
- Finish the 9 staged routes: execution adapter and lifecycle.
- Evaluator, delivery and platform containment as specified in the V7d roadmap.
- Owner-host Windows compatibility and negative qualification (V7d-4e).
- Recount `PARITY.md` and update `SLICES.md`.
- Progress 2026-12-03: the nine recorded M1 deliberate mutation checks were run, and all nine guards were detected (`V7_NEGATIVE_TESTS.md`, "Results"). One equivalent mutant survived, and one guard is detected by a parse exception rather than an assertion; both are noted there. Still open: the mutation targets recorded for V7c-2 through V7d-4, the M1 Linux route disposition, delivery evidence (depends on V8), and source-smoke and containment qualification (owner-host time).
- **Exit:** V7 rows are complete or explicitly deferred by the owner with a reason; the V7 integration tests pass on `main`.
- **Estimate:** 4–6 sessions, plus owner-host time.

### Step 3. Close V8 (review, repair, collaboration)
- Registration audit complete: 17 direct, 6 partial related, 7 missing full counterparts; behavioral acceptance and remaining contracts pending.
- Initial three recovery accounting corrections qualified and merged #311. Retain regression and verify the repair-recovery gaps carried from the step 1 review (see `SLICES.md`, "AET-6 scenarios 7 and 9"): `UnableToDetermine` counted as resolved, new child-review findings ignored, failed or interrupted cycles never escalating, unchecked `NarrowScope` paths (addressed by #306), and recovery failures inside review and recheck jobs (addressed by #307); verify rather than reimplement the latter two.
- Deliver collaboration, delegated Technical Lead classification, adaptive work plan, root-cause investigation and convergence to the scope the owner confirms in this step. Where a route belongs to AET milestone work rather than the v2 port, record that decision in `V2_COMPLETION_PLAN.md` and `DEVELOPMENT_PLAN_V2.md`.
- **Exit:** every V8 route is complete or deferred by owner decision; V8 owner-host validation is green.
- **Estimate:** 6–10 sessions.

### Step 4. Scenario-level acceptance
- Confirm the closure standard for each AET scenario in the acceptance audit.
- Fill any gap that stops a scenario from reaching its stated model-free evidence.
- **Exit:** each of the 20 audit scenarios is recorded as complete (model-free) or MF-partial with its AET-11 gate named.
- **Estimate:** 2–3 sessions.

### Step 5. Define and build V9 (frontend)
- **Decision first:** the owner defines what the V9 frontend must reach. Nothing is built until that decision is recorded here.
- Then build it test-first to that scope.
- **Exit:** V9 scope is recorded; V9 is complete against it.
- **Estimate:** 4–8 sessions after the scope decision; low confidence until then.

### Step 6. Live-model gates (AET-11)
- Owner-host runs: two-cycle convergence, live Technical Lead decisions, live Lead and QA runs on local models.
- These run on the owner's machine. Results are recorded in the AET-11 document.
- **Exit:** each gate has a recorded result, pass or fail.
- **Estimate:** owner-host time, not my sessions.

### Step 7. V10 cutover
- Only after steps 1–5 are complete and step 6 has no open failures.
- Replace v1 with v2 on the owner's explicit authorization.
- **Exit:** v2 is the product; v1 is retired per the cutover plan.
- **Estimate:** 2–3 sessions.

### Step 8. Documentation
- Amend `DEVELOPMENT_PLAN_V2.md` per decision D2 in `docs/ROADMAP_ALIGNMENT.md`.
- Update `SLICES.md` and `PARITY.md` counts at the end of each step.
- Can run alongside any step.

## Rules for this plan

- One coordinated gate is active at a time. Follow the owner-approved [coordinated roadmap](COORDINATED_ROADMAP.md); original exit requirements remain binding.
- Each step is test-first, with owner checkpoints as in `AGENTS.md`.
- A step closes only with its exit condition met and recorded in `SLICES.md`.
- Nothing merges to `main` or cuts over without the owner's explicit authorization.

## Open decisions for the owner

1. ~~Authorize the merge in step 1.~~ Granted 2026-12-03 (#300).
2. Confirm the scope of V8 in step 3, including which routes are AET milestone work.
3. Define the V9 frontend scope in step 5.
4. Owner-host time for remaining execution-promotion and AET-11 gates.


V8 collaboration persistence (#312) is owner-host qualified and merged. Explicit bounded Technical Lead decision jobs now invoke the existing local MAF/Ollama path, bind assignment/review evidence and publish validated messages using exact lease receipts. Owner-host decision regression passed and #313 merged. Independent Lead/QA dispatch and exact-parent repair contract qualified and merged #314. #315 durable exact-parent repair authority, atomic consumption/admission and source-commit protection qualified and merged. PR #316 durable delegated classification and adaptive remediation planning passed owner-host regression and merged. PR #317 lineage-wide approval (1–8 admissions), immutable consumption history, guarded first admission/atomic source commit, automatic exact-child independent recheck and receipt-bound progress/escalation readback merged at `00f321abfbdec82bda6d8b7bbd03a301e545ce4d`. Owner-generated additive migration reviewed; Windows format/build/EF consistency passed at `287a04659e53d3c19b6c76def779033d507eeee7`. Initial full regression: 1327 total, 1299 passed, 1 restart-recovery failure, 27 skipped. Exact failing test passed in isolation; owner subsequently reported V8_LINEAGE_RECHECK_PASS for guarded full regression; final counts not separately reported. Intermittent recovery failure remains recorded. PR #318 exact-child coordination handoff qualified by owner-reported V8_EXACT_CHILD_HANDOFF_PASS at `ccb1fb71af77b51f054c2ee996209c886b864bef` and explicitly merged at `a422c277d4f4e268188ed19e3ab42ba5d73ed5e6`; all 22 changed blobs match qualified source including the EF migration. Initial regression 1330 total, 1302 passed, 1 failed, 27 skipped; Host rerun and final guarded regression reported green, final full counts not separately supplied. Initial failure cause remains unknown. PR #319 fresh independent reviews, sequential receipt-bound child classification and adaptive remediation readback qualified and merged. PR #320 exact operational continuation and bounded subsequent admission qualified and merged. PR #321 serial multi-proposal operational convergence qualified and merged. PR #322 integrated recovery, concurrency, delivery readback and browser approval qualified and merged; active branch feature/v8-closeout targets final route dispositions and evidence acceptance. Approved implementation graph mutation remains disabled. Static evidence is not runtime verification or complete issue closure. Autonomous multi-cycle behavioral and delivery acceptance remain open. No production activation, execution promotion or cutover.


### V8 exact-child coordination handoff — historical implementation checkpoint (qualified and merged #318)

Committed the first exact-child coordination handoff: successful receipt-validated independent recheck, current lineage source and remaining budget/concerns authorize the host to atomically retire the previous epoch as Continued and create its child session and hashed append-only receipt. Historical owner approval and the old write/admission guards remain separate. Current readback reconstructs the original root, persisted cycle/recheck, and active child; revocation or cancellation invalidates current coordination. Startup interrupts active child sessions without automatic inference replay. Domain, host, and project-cascade regression cases added, not yet executed. Generate and publish the EF migration (new receipt table and expanded session-state check) using `v2/Test-V8ExactChildCoordination.ps1`, then require `V8_EXACT_CHILD_HANDOFF_PASS`. Fresh independent review dispatch, operational investigation, subsequent autonomous admission and multi-cycle behavioral acceptance are not implemented by this batch. V8 remains open; no AO4, execution activation, cutover or main merge authorized.


### V8 fresh exact-child reviews and investigation — historical implementation checkpoint (qualified and merged #319)

PR #318 is owner-qualified and merged as recorded above. New branch `feature/v8-exact-child-reviews` reuses existing Lead and QA review jobs, independently pinned models and per-file accepted receipts. A successful durable handoff admits one fresh Lead review; its persisted success authorizes the fresh QA review; no synthetic TL communication or manual review substitution. Both bind the original authorization, handoff, child session/revision, exact source/lineage and successful predecessor. Existing job payloads omit a null lineage origin; no EF schema change. Reconstruct authority at admission, invocation and report commit. Failed/interrupted/stale jobs do not progress; restart does not replay inference. After both reviews succeed, create one advisory proposal per role with findings and run bounded sequential TL triage using existing accepted receipt contracts; the prompt adds exact parent/child comparison, residual recheck evidence and both report identities and bounded same-path findings. Remediation readback exposes both proposal plans and a conservatively gated path set: absent full accepted classification, missing evidence, specification/plan blockers, outside-scope implementation concern or unsuccessful job prevents automatic candidates. No root-cause hypothesis is proof of causation, no approved plan/graph mutation, no second source-write admission, no execution promotion or verified delivery. A post-success crash before a successor is durably admitted leaves the operation stopped; no auto-resume. Host/domain regressions added (including missing QA receipt, late revocation, invalid triage and failed review); not yet compiled or run here. Run `v2/Test-V8ExactChildReviews.ps1` on the pinned Windows branch and require `V8_EXACT_CHILD_REVIEWS_PASS`. V8 stays open; no merge of this branch without explicit owner authorization. Next after qualification: operational exact-child TL decision/work assignment binding, bounded subsequent repair admission/commit and multi-cycle behavioral acceptance, then route/delivery closeout. No AO4 advancement.


### V8 bounded autonomous convergence — historical implementation checkpoint (qualified and merged #320)

PR #319 qualified at `79d15952cb6e62521b32b4fd5410221ca1556d22` with owner-reported V8_EXACT_CHILD_REVIEWS_PASS, and explicitly merged at `250e82df69ff6ba5b74fab2d3732fcee63a043d7`; all 26 changed file blobs match the qualified head. Final numerical counts not supplied. Active branch `feature/v8-bounded-convergence`. Existing exact-child reviews and delegated triage now feed a host-selected, digest-bound operational continuation intent. The existing TL decision job uses the exact original assignment receipt and inherited completed task, current child epoch/source, both fresh review receipts, all accepted triage and adaptive plan digests, original authorization, remaining budget, strategy and exact paths. No invented assignment or owner approval. A successful receipt-bound RepairRequested decision to SoftwareEngineer admits the next repair atomically with a single budget consumption, and rechecks scope/policy/epoch/decision/reviews/triage/source/model at admission, invocation, source commit and independent recheck. The existing post-success hooks can repeat the handoff, fresh review, triage, decision, repair and recheck chain. Historical receipt reconstruction verifies prior epochs and accepted reviews/classifications/decisions without reviving their authority. Competing grants on lineage child epochs refused. Failed/declined decisions, stale evidence, revocation, budget and deterministic no-progress escalation stop automatic progression; no restart replay. Readback separates eligible, in-flight, accepted and escalated coordination from source-write or verified delivery.

Conservative limitation: the existing independent recheck accepts one proposal. Automatic continuation requires one fresh classified proposal covering exactly the outstanding stable blocking concern IDs and one inherited approved work assignment; conflicting additional repair proposals, different/new concern identities, scope expansion, missing evidence or owner/spec/plan blockers stop and are visible instead of being silently merged. The approved implementation graph is not mutated; the persisted intent operationalizes the existing adaptive plan. Broader multi-proposal/multi-assignment coordination and route/delivery acceptance remain open. Host tests cover an actual second repair from fresh evidence without repeated owner intervention, alternate strategy, static success, no-progress escalation, TL refusal/malformed response and late revocation; domain test covers two historical epochs. More-than-two-cycle Host acceptance, restart/race qualification and complete V8 route/delivery acceptance remain open. No schema change, protected capture expansion, runtime execution, verification promotion or cutover. Run `v2/Test-V8BoundedConvergence.ps1` on pinned owner Windows branch and require V8_BOUNDED_CONVERGENCE_PASS. No local SDK/PowerShell here; compilation and tests are not yet executed. No main merge of this new branch without explicit approval; AO4 stays deferred.


### V8 broader serial operational convergence — historical checkpoint (qualified and merged #321)

PR #320 qualified at `32648a18f49a21514a0d2025fed5b78ce63caa82` with owner-reported V8_BOUNDED_CONVERGENCE_PASS and explicitly merged at `d21ef7c7442154b4d096c79a480379e0ab008c93`; direct compare of qualified head to merge reports zero differing files. Final numerical counts not supplied. Active branch `feature/v8-operational-convergence` replaces the single-proposal/single-assignment selection restriction with deterministic serial selection over all current independent review proposals, completed classification receipts and inherited approved assignments. A package selects one proposal and one assignment, prioritizing the largest count of still-open stable concerns and breaking ties by ordinal work-item/proposal identity; one exact TL decision, one atomic admission and one bounded source write. Unselected concerns stay open. Coverage must reconcile every outstanding stable concern, every selected path remains in the immutable owner scope and all classification/owner/evidence blockers still stop progression. No parallel source writes or approved plan mutation.

Newly discovered grounded blocking concerns on already owner-approved paths require an explicit `allowInScopeAdditionalConcerns: true` in the lineage preview/approval request; this is included in the immutable scope hash and defaults false, with omitted default preserving legacy JSON/hash compatibility. It never extends paths, policy or budget. The receipt-bound intent pins additional concern identities, and historical reconstruction independently validates both reports, classifications, selected proposal/assignment, and additional concerns. Only a successful reconstructed repair/recheck carries newly classified concerns into the outstanding set; unselected proposals do not count as addressed. New concerns count against the existing deterministic progress rule. If an original concern is missing from fresh grounded evidence or scope/dependencies are unresolved, stop rather than infer closure. Current API supports opt-in; UI for that approval option is not delivered here.

New domain cases cover multiple assignments, exact stable selection and refusal of missing/outside-scope/duplicate/additional concerns without opt-in. New scripted Host cases cover three cycles crossing Lead/QA proposals, budget exhaustion at two cycles, four simultaneous exact replays of the already consumed second admission, competing decision/grant refusal, and in-process startup recovery during a child decision or subsequent repair with late provider release and no refund/replay. These fixtures are not yet compiled or run; QA fixture now distinguishes its lineage recheck protocol from fresh QA review. This is not a full process-reopen/crash or simultaneous first-admission race qualification, and multi-assignment selection has domain rather than full Host acceptance. Run `v2/Test-V8OperationalConvergence.ps1` on exact pinned owner Windows branch and require V8_OPERATIONAL_CONVERGENCE_PASS. No schema change or runtime execution/verification promotion; approved plan remains unchanged. V8 remains open for full multi-assignment Host, race/reopen and integrated route/delivery acceptance, then formal closeout. AO4 deferred, no new milestone number, no merge without explicit authorization.


### V8 integrated acceptance — historical checkpoint (qualified and merged #322)

PR #321 qualified by owner-reported V8_OPERATIONAL_CONVERGENCE_PASS at `4f06f4afa618cad10bee3e5951815b5f13ac8bd9`; explicitly merged at `d8ada883720ccf60fdd7e4e3ccdad60e19c22c3f`, direct comparison zero differing files. Final numerical counts not supplied. Active branch `feature/v8-integrated-acceptance` adds project-scoped bounded repair history and session lineage references, metadata-only delivery reconstruction of exact independent current reviews and lineage rechecks, a separate owner lineage approval workspace with default-denied additional-concern opt-in and immutable scope confirmation, Host cross-assignment and concurrent first-admission acceptance, and a new-host reopen on the same temporary database after a committed unscheduled admission. New tests also cover missing QA receipt, cross-project readback and a built browser approval fixture. No schema changes. No approved plan mutation, execution permission, protected capture changes or delivery promotion. Startup reopen is a distinct Host instance, not an OS process crash test; browser approval is fixture acceptance, not a real-browser integrated API execution. Read-only Observatory is preserved; initial repair admission remains a separate owner workflow. The delivery readback does not claim verified/product-accepted/deliverable source. Full 30-row reconciliation and exact remaining scope decisions in `v2/docs/V8_INTEGRATED_ACCEPTANCE.md`; no route marked Ported/Replaced solely from registration or pending tests. Run `v2/Test-V8IntegratedAcceptance.ps1` for exact Windows format/build/full backend/EF and locked frontend unit/build/browser tests. Require V8_INTEGRATED_ACCEPTANCE_PASS. Final V8 closeout still requires remaining route replacements/dispositions, particularly resume semantics, operational graph, aggregate authorization, historical progress/Atlas evidence and independent verification/product acceptance boundaries. AO4 remains deferred; no new numbered milestone. No merge without explicit authorization.


### V8 closeout route reconciliation — owner Windows qualification pending

PR #322 explicitly merged at `382e81511db14dfc41d76654a220dbf62eeda907`; combined backend qualification at `9ad5e6fc027450d8d7f8ec8ea80b134a060880ba` and frontend-only V8_FRONTEND_ACCEPTANCE_PASS at `b95dfd42479c93c17b49399232dd4a38ff4282b2`. Intervening two frontend files only, exact head-to-merge tree equality confirmed. Final numerical pass counts not supplied. See V8_INTEGRATED_ACCEPTANCE.md for split acceptance provenance. Active branch `feature/v8-closeout` records the 24 qualified bounded route replacements and adds five staged exact counterparts: project aggregate adaptive work graph/remediation, team authorization references, exact-run Atlas/review overlay, historical repair progress prefix, and explicit completed ordinary repair coordination admission (no lineage replay or budget refund). Same-source unresolved Major/Critical issues remain delivery blockers after a clean replacement review. No schema changes or execution/product acceptance promotion. See `v2/docs/V8_CLOSEOUT_LEDGER.md` for all 30 V8 rows, exact scope differences, outstanding issue-to-candidate verification, behavioral-contract review producer, roster and product acceptance requirements, and required explicit owner decisions; V8 remains active, AO4 deferred. No original route retired by assumption. Run `v2/Test-V8Closeout.ps1` on exact pinned owner Windows branch; V8_CLOSEOUT_PASS qualifies this branch's changes, not formal closure by itself. No numbered sub-milestones.


## V8 behavioral acceptance — qualification pending

Owner reported `V8_CLOSEOUT_PASS` for exact PR #323 head `b772e6ca13d5d9ba2e6554f3f7a39916bcca5a98`. Explicitly authorized merge `651eec41c417ce6d03b1daae37bc0e5beefbcfc9`; comparison against qualified head shows zero differing files. Numerical totals were not separately supplied. The five bounded route replacements are now qualified (29/30 V8; 120/124 overall). Active branch `feature/v8-behavioral-acceptance` implements the last standalone issue-to-candidate route, durable independent QA behavioral-contract reviews, fixed owner-local roster and delivery readiness. See `v2/docs/V8_BEHAVIORAL_ACCEPTANCE.md` for scope and blockers. Run `v2/Test-V8BehavioralAcceptance.ps1` against the exact candidate commit on owner Windows. Model-free qualification is not actual-model acceptance. V8 stays active pending local qualification, real QA semantic evidence, trusted native binder integration, qualified runtime results and product acceptance; no execution promotion, AO4 or cutover authorized.


## V8 operational acceptance — owner validation pending

Owner reported `V8_BEHAVIORAL_ACCEPTANCE_PASS` for PR #324 at `1c4620cc74abc4c2ee72cf860fcfb3f2c4de8d13`. Explicitly authorized merge `c810a9236ee2b6b4755145fc8afeaced62610569` has zero differing files against the qualified head. Numerical totals were not separately supplied. All 30 historical V8 routes are now qualified bounded replacements; overall 121/124 Ported/Replaced, three V7 routes remain Staged. Model-free acceptance is not actual-model or generated runtime qualification. Active branch `feature/v8-operational-acceptance` integrates the actual pinned metadata-only native binder via a host-only owner lease, exact approved source/contract recapture, existing Windows Job Object, closed evaluation ledger and delivery acceptance-preparation history. Actual QA test exercises seven mapped positive criteria and one structurally valid but semantically unsupported CSV export control through actual local qwen3.6:35b-a3b, then the real pinned binder on disposable saved source; no synthetic verdicts or preview. Run `v2/Test-V8OperationalRegression.ps1` followed by `v2/Test-V8ActualBehavior.ps1` on the exact candidate head. The latter selects an explicitly named or newest matching historical trusted integrated fixture receipt, validates its pins and current Docker metadata, never downloads or dispatches generated source. Separate markers V8_OPERATIONAL_REGRESSION_PASS and V8_ACTUAL_BEHAVIOR_PASS. No production native session registration or execution adapter, no promotion, no protected capture changes, no schema change. See V8_OPERATIONAL_ACCEPTANCE.md for qualifications and remaining runtime/product acceptance boundaries. V8 remains active; AO4 waits.
