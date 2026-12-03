# V2 completion plan

Status: **approved as the single working sequence, 2026-12-03.** Work follows this order. Anything outside it waits until the step it depends on is done, unless the owner reorders it.

Active step: **Step 2, close V7.** Step 1 closed 2026-12-03.

Scope: finish the v2 port (V7 to V10) and the AET acceptance gates that sit alongside it. v1 remains the product until the V10 cutover, and cutover needs the owner's explicit authorization.

## Current state (last recorded counts)

- Endpoint parity: 85 fully ported, 26 staged, 13 not started (`v2/docs/SLICES.md`). Recount `v2/docs/PARITY.md` at the start of step 2.
- V7: 10 of 19 complete, 9 staged. Execution adapter and lifecycle pending.
- V8: 17 of 30 routes staged, 13 not started (recounted 2026-12-03; the earlier figures were swapped). The independent repair recheck (`037e4c8`) and AET-4 disposition are already on `main`.
- V9: not started, scope undefined.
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

### Step 2. Close V7 (execution)
- Finish the 9 staged routes: execution adapter and lifecycle.
- Evaluator, delivery and platform containment as specified in the V7d roadmap.
- Owner-host Windows compatibility and negative qualification (V7d-4e).
- Recount `PARITY.md` and update `SLICES.md`.
- Progress 2026-12-03: the nine recorded M1 deliberate mutation checks were run, and all nine guards were detected (`V7_NEGATIVE_TESTS.md`, "Results"). One equivalent mutant survived, and one guard is detected by a parse exception rather than an assertion; both are noted there. Still open: the mutation targets recorded for V7c-2 through V7d-4, the M1 Linux route disposition, delivery evidence (depends on V8), and source-smoke and containment qualification (owner-host time).
- **Exit:** V7 rows are complete or explicitly deferred by the owner with a reason; the V7 integration tests pass on `main`.
- **Estimate:** 4–6 sessions, plus owner-host time.

### Step 3. Close V8 (review, repair, collaboration)
- Port the remaining 17 staged and 13 not-started routes.
- Fix the repair-recovery gaps carried from the step 1 review (see `SLICES.md`, "AET-6 scenarios 7 and 9"): `UnableToDetermine` counted as resolved, new child-review findings ignored, failed or interrupted cycles never escalating, unchecked `NarrowScope` paths, and recovery failures inside review and recheck jobs.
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

- One step is active at a time. Work outside the active step waits.
- Each step is test-first, with owner checkpoints as in `CLAUDE.md`.
- A step closes only with its exit condition met and recorded in `SLICES.md`.
- Nothing merges to `main` or cuts over without the owner's explicit authorization.

## Open decisions for the owner

1. ~~Authorize the merge in step 1.~~ Granted 2026-12-03 (#300).
2. Confirm the scope of V8 in step 3, including which routes are AET milestone work.
3. Define the V9 frontend scope in step 5.
4. Confirm when owner-host time is available for steps 2 and 6.
