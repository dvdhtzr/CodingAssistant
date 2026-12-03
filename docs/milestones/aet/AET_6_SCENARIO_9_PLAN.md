# AET-6 — Scenario 9 plan: ineffective repair triggers a different strategy or safe escalation

Status: **plan for owner approval. No code written.** Owner decisions recorded 2026-12-03:
- No-progress rule: a cycle makes no progress when the count of grounded blocking findings does not fall and no new grounded blocking concern appears.
- Budget: keep the #210 limit of 1 to 8 repairs per authorization. Productive repair may run beyond three cycles (scenario 8), up to 8.
- Escalation: one different strategy, then escalate to the owner if that also makes no progress.

Mandatory scenario (`docs/AET_ROADMAP.md`): *Ineffective repair triggers a different strategy or safe escalation.*

## 1. Open point that blocks the red run

**What "a different strategy" means.** The owner chose the rule, but not the content. Two candidates:

- **(a) Scope change.** The next cycle may only touch files named by the grounded finding, and it must use the Technical Lead's triage to re-scope the repair (for example, a narrower path list or a `PlanChangeRequired` route). Deterministic; no new model behaviour.
- **(b) Model change.** The next cycle uses a different software engineer or repair model. This needs model-role configuration and is not testable without live models.

Recommendation: **(a)**. It is deterministic, testable with the scripted fake, and keeps the model out of the recovery decision. Owner to confirm or choose (b).

## 2. Design (pure policy first)

The recovery decision is deterministic code. The model never decides whether to continue, change strategy or escalate.

**9a. Progress policy (pure).** `RepairProgress.Evaluate(previous, current)` over grounded blocking findings:
- `Progress` when the count falls.
- `NoProgress` when the count does not fall, or a new grounded blocking concern appears.
- Ungrounded findings are ignored. They cannot count as progress or regress.

**9b. Recovery policy (pure).** `RepairRecovery.Decide(cycleOutcomes, budget = 8, strategiesUsed)`:
- `Continue` while the latest cycle made progress and the budget is not spent.
- `ChangeStrategy` on the first `NoProgress`, if no alternate strategy has been used on this authorization.
- `Escalate` on a second `NoProgress`, or when the budget is spent. Escalation records a reason code and stops. It never admits another cycle.

**9c. Application wiring.** After each recheck, `RepairRecoveryService` applies `Decide` and does exactly one of: admit the next cycle (with the alternate scope when `ChangeStrategy`), or record `RepairEscalated` and stop. The decision is recorded as an activity event.

**9d. Readback.** A host readback of the current recovery state for a proposal (cycles, progress per cycle, strategies used, outcome). No new execution route.

## 3. Red tests (written before any implementation)

Domain (pure, no model):
- Count falls: `Progress`.
- Count holds: `NoProgress`.
- Count rises: `NoProgress`.
- New grounded blocking concern with a falling count: `NoProgress`.
- Ungrounded finding appearing or disappearing: no effect on the outcome.
- First `NoProgress` with no strategy used: `ChangeStrategy`.
- Second `NoProgress` after the change: `Escalate`.
- Budget of 8 spent while progressing: `Escalate` with `BudgetExhausted`.
- Productive run past three cycles: `Continue` (scenario 8 guard).

Application:
- `ChangeStrategy` admits exactly one next cycle, with the alternate scope.
- `Escalate` writes `RepairEscalated` once and admits nothing.
- A refused or malformed triage decision writes nothing.

Host:
- Readback reports the cycles, strategies used and the escalation reason.
- Anonymous request refused.

## 4. Checkpoints

1. Owner approves this plan, including the answer to section 1.
2. Red run shown, before any implementation.
3. Green run and full suite shown, before any commit.

## 5. Not in this slice

- Scenario 8 as a separate acceptance (productive repair beyond three cycles). The policy guard above covers the rule, not the full scenario.
- Model-driven strategy choice (option b in section 1, unless chosen).
- Live model behaviour. It is part of the AET-11 gate.
- Closure standard for AET-6 (owner decided, option A): scenarios 7 and 9 close on model-free evidence, recorded MF-partial. The live two-cycle run is an AET-11 gate, not a condition of closure.
## 7. Revision after the adapter investigation (2026-12-03)

**Finding.** `EfRepairCycleStore.AdmitAsync` admits a cycle only when the proposal's run is still the latest run (`StaleSourceRun` otherwise). A completed cycle makes its child run the latest, so one proposal cannot admit a second cycle. The alternate-strategy cycle in section 2 therefore cannot be admitted from the original proposal.

**Decision (owner, Option 1).** The alternate cycle is admitted from a **new proposal raised on the child run's own review**. The normal flow is: the Lead reviews the repaired child, a new proposal is created, its findings are classified, and cycle 2 is admitted from that proposal. The stale-run guard is unchanged.

**Consequences for the plan.**

- The history adapter follows the lineage. A proposal's cycles are read from its run, and each later proposal links back to its parent run through the engineering source inheritance record. The history is the ordered chain of cycles across those proposals.
- `RepairCycleStore.AdmitAsync` gains a strategy argument. The primary strategy is the default. The alternate strategy is recorded on the child engineering run in a new `strategy` column, with default `Primary` for existing runs.
- The alternate cycle must still be scoped to the grounded finding paths, as section 2 requires. The scope comes from the new proposal's classified findings.
- The fixture builds one completed cycle through the real store and a second cycle through a new proposal on the child run. The recheck verdicts are written directly to the recheck row, because the recheck job is not in a running state in the fixture.

**Still open.** Scenario 8 (productive repair beyond three cycles) will need the same lineage. It is not part of this slice.

**Checkpoint.** The owner approves this revision before the red run.

## 8. Owner decisions and results (2026-12-03)

- Section 1: owner approved option (a), a scope change. The alternate cycle is admitted from the child proposal, per section 7.
- Section 3 red tests: the domain policy (9a, 9b) and application tests already exist (`RepairProgress`, `RepairRecovery`, `RepairRecoveryServiceTests`). The strategy-change and child-proposal host tests also exist (`RepairRecoveryWorkflowTests`).
- Added `Repeated_no_progress_after_the_strategy_change_escalates_with_its_reason_in_the_readback`: the alternate cycle makes no progress, and the readback reports `Escalate` with `NoProgressAfterStrategyChange`. It passes on existing code, so no red and no production change.
- Host 321/321.
- Remaining checks: the anonymous readback refusal and the readback view already exist. Live two-cycle convergence is an AET-11 gate.
