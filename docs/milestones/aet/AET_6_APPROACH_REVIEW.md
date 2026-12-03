# AET-6 — Autonomous collaborative orchestration: approach review

Status: **PROPOSED 2026-12-03. For owner selection. No code is written until the owner selects an approach and approves a test-first plan (CLAUDE.md, development workflow steps 2 and 4).**

## 1. Scope (from the canonical roadmap)

`docs/AET_ROADMAP.md`, AET-6: *Autonomous collaborative orchestration, Technical Lead decisions, direct communications and progress-based repair recovery.*

Mandatory scenarios that AET-6 primarily owns (`docs/AET_ROADMAP.md`, `docs/AET_ACCEPTANCE_AUDIT.md`):

- **7.** Technical Lead safely reorganizes work dependencies.
- **9.** Ineffective repair triggers a different strategy or safe escalation.
- **12.** Durable messages and assignments survive interruption without duplicate execution.
- Plus the repair-recovery scenarios: productive repair beyond three cycles, and the autonomous assign-repair-verify loop.

The audit marks 7, 9 and 12 as *model-free partial*. Live-model Technical Lead decisions and owner-host runs remain open. Those are gated by AET-11 (`D5`: the owner-host machine is available).

## 2. Verified state

**v1 (reference only; not to be modified):**
- `src/CodingAssistant.Api/Collaboration/CollaborationCoordinator.cs`, 1,154 lines: the collaboration lead (`MafCollaborationLead`), the store (`CollaborationStore`) and the coordinator (`StartAsync`, `ResumeAsync`).
- `src/CodingAssistant.Api/Repair/RepairCycleCoordinator.cs`, 210 lines.
- Routine repair convergence (#210) is implemented **on an isolated AET branch**, with model-free acceptance only. Its own milestone note says: *not qualified*, live-model convergence is blocked by #111 and #76, and *do not merge AET into main without owner approval* (`docs/milestones/aet/AET_ROUTINE_REPAIR_CONVERGENCE.md`).

**v2 (the port vehicle, per D2):**
- Present: delegation propose/approve/revoke (`DelegationService`), engineering runs, Lead and QA reviews, owner repair triage, durable repair cycles and recheck, the new owner disposition ledger, and an engineering-messages read endpoint.
- Absent: no collaboration coordinator, no Technical Lead decision record, no dependency-reorganization path, no progress-based recovery policy. `grep` for `Collaboration` in `v2/src` finds only an activity catalog entry.

**Constraints that bind the choice:**
- Standing rule: do not modify v1.
- Architecture budget: v2 source files must stay under 400 lines. The v1 coordinator alone exceeds that, so it cannot be copied as one file.
- D3: merges to `main` need explicit owner authorization per PR.
- D4: AET-6 approach review may run in parallel with AET-8; implementation is sequential where files overlap.

## 3. Options

**A. Port the v1 collaboration coordinator into v2 with its structure.**
- Pros: fastest route to parity; keeps v1 behaviour the owner has already seen run.
- Cons: a 1,154-line class must be split to meet the budget; behaviour is copied without review; the model-free scenarios would test v1 semantics, not the v2 contracts.

**B. Build AET-6 as v2-native domain and application contracts, using v1 as a read-only behavioural reference.** *(Recommended.)*
- A `TechnicalLeadDecision` is a deterministic record. It is validated in code (allowed decision kinds, cited source, same delegation and review).
- Work reorganization is a domain operation on the existing adaptive plan (AET-5), not a model action.
- Progress-based recovery is a pure policy: count productive cycles against a budget; detect no progress; choose a different strategy or escalate.
- Execution still goes only through the existing repair cycle and recheck. The model proposes; the application disposes.
- Pros: fits the boundaries in CLAUDE.md; each rule is testable without a model.
- Cons: more work than A; behaviour may drift from v1 unless the scenarios pin it.

**C. Continue the v1 AET branch and merge to main later.** *Not recommended.* It needs v1 changes, which the standing rule forbids. It also requires owner approval to merge the AET branch, and it moves AET-6 away from the v2 port that D2 governs.

**Recommendation: B.** Slice by scenario, in this order, each one test-first:
1. Scenario 7 (Technical Lead reorganizes dependencies on the existing adaptive plan).
2. Scenario 9 (no-progress detection, strategy change, safe escalation). It depends on the budget and on the recheck from the last slice.
3. Scenario 12 (durable messages and assignments across interruption, no duplicate execution). It reuses the job and lease machinery.

## 4. Dependencies and risks

- **AET-8.** Repair outcomes are "independently verified" only for static findings until AET-8 exists. A correctness repair cannot be closed by AET-6 alone. This matches the AET-4 closure rule.
- **AET-7.** Inference leases and cancellation are needed for scenario 12. v2 already has the lease machinery, so the dependency is reuse rather than new work. I have not verified that the v2 lease covers a Technical Lead call.
- **Live models.** Scenarios 7 and 9 have a live-model part. It is not testable until AET-11 on the owner host. Model-free tests use the scripted chat fake.
- **Scope creep.** The v1 coordinator also handles direct communications and the Engineering Floor. Those belong to AET-2 and AET-9, not AET-6. The slices above exclude them.

## 5. Decisions needed from the owner

1. **Approach.** Confirm B (recommended), or choose A. C is ruled out by the standing rule unless you lift it.
2. **Closure standard.** Will AET-6 close on model-free evidence with its live part recorded as an AET-11 gate (the audit's *MF-partial* convention), or must the live part pass before AET-6 closes?
3. **"No progress" threshold.** Proposed: a cycle makes no progress when the count of grounded blocking findings does not fall and no new grounded blocking concern appears. Confirm, or give a different rule.
4. **Budget.** Keep the #210 limit of 1–8 repairs per authorization, or change it?
5. **Escalation target.** When progress stops, should the system stop and wait for the owner, or may it try one different strategy first? The proposal is one different strategy, then escalate.

## 6. What happens next

After your selection, I will write the test-first plan for the first slice (scenario 7) and show its red run before implementing, as CLAUDE.md requires.

## 7. Not verified in this review

- I read the v1 coordinator's structure, not its full logic. Option A's cost estimate is therefore rough.
- I did not confirm whether v2's lease covers a Technical Lead model call. That check belongs to the scenario 12 plan.
- The #210 branch's current head and its CI state were not checked in this review.
