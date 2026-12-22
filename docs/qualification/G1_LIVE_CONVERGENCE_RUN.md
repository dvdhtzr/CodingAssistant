# G1 — Live two-cycle convergence run (owner Windows host)

Status: **runbook (not a pass).** This is the owner-host procedure for the
**AET-6 live convergence** gate (G1 on the critical path in
[CURRENT_HANDOFF.md](../../archive/docs/CURRENT_HANDOFF.md)). It is the live-model complement to
the model-free convergence tripwires now asserted in the Phase 2 smoke
(`RepairProgressStore.Evaluate`, PR #235). It is **source-only**, opens no
execution gate, and does not change any security barrier. It elaborates
[AET-11 runbook §3](../milestones/aet/AET_11_OWNER_HOST_QUALIFICATION.md) for the
specific purpose of evidencing that the collaborate → independent review →
repair loop **terminates correctly** on a live local model.

Record the outcome in [AET_PROGRESS.md](../../archive/docs/AET_PROGRESS.md) when complete
(command/commit/platform/outcome/evidence; absence of evidence is not a pass).

## Phase 0 — Preconditions (read once)

- **Source-only.** Do **not** enable the M1 execution bridge. The execution gate
  (`RequireExecutablePolicy`) stays double-closed. Agents write and *statically*
  review source; nothing generated is executed. See
  [EXECUTION_PROMOTION_REQUIREMENTS.md](../EXECUTION_PROMOTION_REQUIREMENTS.md).
- **Never force an outcome.** Do not inject a finding or edit a model-produced
  ledger to make a cycle pass or fail. A defect must be a genuinely observed
  source defect, or a separately-reviewed trusted negative fixture.
- At least one installed Ollama model. One model may serve several roles, but the
  **Software Engineer and the independent Lead reviewer must be different models**
  (otherwise the review cannot independently catch the engineer's defects — the
  exact dynamic G1 tests).
- Keep the shared API inference capacity at its default of **1** for this first
  live scenario (roles run sequentially).

## Phase 1 — Pin the revision & launch

```powershell
cd <repo>
git switch main; git pull --ff-only; git status
git rev-parse HEAD
ollama list
```

Record the HEAD commit and the model names/digests. Start the normal Windows
launcher (or Visual Studio F5) **without** the execution bridge. Reuse the
existing localhost session mechanism.

### Suggested role → model assignment

Pick capable-enough coders that repairs can actually converge, and keep the
reviewer independent. Example with a typical installed set:

| Role | Example model | Rationale |
| --- | --- | --- |
| Software Engineer (writes + repairs) | a mid-size coder (e.g. `qwen2.5-coder:14b`) | capable, fast enough to iterate |
| Lead Software Engineer (independent review) | a **different**, strong model (e.g. `qwen3-coder:30b`) | genuine independent defect detection |
| QA Engineer | a third distinct model (e.g. `qwen3.5:9b`) | functional-defect lens |
| Technical Lead / planning | a judgment model (e.g. `qwen3:30b`) | dependency reorganization |
| Product Owner / Architect | a distinct model (e.g. `gemma4:latest`) | spec / acceptance |
| Code Atlas embeddings | an embedding model (e.g. `nomic-embed-text`) | semantic index (not a role) |

If VRAM swapping is too slow at capacity 1, collapse the planning/PO/architect
roles onto one model, but **keep Software Engineer and Lead reviewer distinct**.

## Phase 2 — Create the disposable project & approve exactly

Create a fresh **disposable** project: an **offline Calculation Journal** —
mouse+keyboard operation, decimal arithmetic, divide-by-zero recovery, and
history retained across page reload **and** browser restart. Through the UI:

1. Approve the exact **specification**.
2. Approve the explicit **static HTML/CSS/JS architecture** (no network, no
   package installs).
3. Review and approve the exact **implementation plan**.
4. Assign installed models per role and **inspect the displayed model choices**
   (screenshot).
5. Authorize **only the routine delegation policy** for this exact plan. Repair
   and any executable scope remain separately authorized.

## Phase 3 — First cycle: generation → independent review → QA

Start source generation and coordination, then observe and record:

- **Six distinct roles**, real provider requests, host-backed events in the
  activity view.
- **Independent Lead Software Engineer review occurs before QA**, with genuine
  findings and **exact source fingerprints**.
- **Code Atlas** reflects the persisted source and its revision.

## Phase 4 — The convergence test (the heart of G1)

Introduce / surface a **genuine functional defect** — observed in the generated
source, or a separately-approved trusted negative fixture, **never injected**. If
confirmed, authorize **only its exact finding and file scope**, then drive repair
and watch the loop against the four termination tripwires. These mirror the
model-free assertions in the Phase 2 smoke; the live run must match them:

| # | Live checkpoint | Pass condition |
| --- | --- | --- |
| 1 | After the **first** repair attempt that still shows the same finding | System does **not** escalate yet (needs a *second consecutive* recurrence) |
| 2 | After a repair that **resolves** the finding (independent static resolution) | The loop **terminates** that thread — no further escalation on it |
| 3 | After **two consecutive** attempts with the *same unresolved* finding | System **escalates / changes strategy** — it does not loop forever |
| 4 | Across all cycles | **No fixed 3-cycle ceiling** — more than three *distinct, justified* repairs are allowed; only *repeated ineffective* strategies escalate |

Record the originating-reviewer recheck on each new revision and the further
independent QA.

## Phase 5 — Delivery stays blocked

Use the activity view and inspect **delivery readiness**. Confirm delivery
**remains blocked** even if the UI shows source complete / static reviews
complete. Source-only export is inspection, not delivery (that is G5 / AET-10,
gated on the execution path, which is not opened here).

## Evidence to capture (record in AET_PROGRESS.md; keep raw evidence private)

```
G1 LIVE CONVERGENCE RUN
  HEAD commit:            <git rev-parse HEAD>
  Models (per role):      <role -> model:digest>
  Inference capacity:     1 (default)
  Roles observed:         <6 distinct? Y/N + names>
  Independent review:     <Lead review before QA? Y/N; findings + fingerprints>
  Defect origin:          <observed source defect | trusted negative fixture>
  Tripwire 1 (no premature escalation):   Pass/Fail  <note>
  Tripwire 2 (resolved -> terminates):    Pass/Fail  <note>
  Tripwire 3 (2x unresolved -> escalate): Pass/Fail  <note>
  Tripwire 4 (no 3-cycle ceiling):        Pass/Fail  <note>
  Delivery readiness:     BLOCKED (expected) / other
  Outcome:                CONVERGED & TERMINATED | ESCALATED CORRECTLY | BLOCKER
  Private evidence file:  <path under artifacts/ — do NOT commit>
  Boundary:               live-model + owner-host; source-only; opens no gate
```

## Stop conditions (genuine blockers — keep evidence, do not work around)

- The loop **does not terminate** on a resolved finding, or **loops more than two
  cycles on an identical unresolved finding without escalating** — that is the
  real G1 failure. Capture it and stop.
- Any agent attempts an unauthorized source write / out-of-scope path, or the UI
  reports delivery-ready without qualified verification — stop and keep evidence;
  do not relax any gate to proceed.
