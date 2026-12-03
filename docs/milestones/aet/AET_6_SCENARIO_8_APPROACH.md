# AET-6 — Scenario 8 approach: productive repair proceeds beyond three cycles

Status: approach A selected. The four-cycle host test was added and passes against the existing code; no production change was needed. Owner steps are scripted in the test, and the budget boundary stays covered by the domain and application tests. Not committed.
## 1. What the scenario requires

Roadmap: *"Productive repair proceeds beyond three cycles."* The audit (row 8) marks it MF-partial: model-free covers cycle accounting, and live multi-cycle convergence is an owner-host gate (#210). Under the closure standard decided for AET-6 (option A), the model-free part is enough to close the scenario, with the live run recorded as an AET-11 gate.

A productive cycle is one whose recheck shows progress under the rule already decided for Scenario 9: the count of grounded blocking findings falls and no new grounded blocking finding appears. A productive cycle continues. The budget is 1 to 8 repairs per authorization.

## 2. What already exists

- `RepairRecovery.Decide` returns `Continue` for a `Progress` outcome, and `Escalate` once the budget of 8 is exhausted. Domain tests cover both, and a productive run past three cycles is pinned as `Continue`.
- `RepairRecoveryService` writes nothing on `Continue`.
- The lineage walk (`EfRepairRecoveryStore.LineageAsync`) follows child runs up to the budget.
- Each completed recheck triggers recovery, and each completed child review creates the child proposal (last two slices).

## 3. What is missing

- **No end-to-end chain beyond two cycles.** Every host test stops at one completed cycle plus one alternate. Nothing proves four or more cycles through the real stores, the real lineage walk and the real recheck.
- **Cycle N+1 needs the owner's next step.** The original proposal's run goes stale after each cycle (`StaleSourceRun`), so each next cycle needs a new child review, a new proposal, owner classification and admission. Nothing starts that after a `Continue`. This is governance-correct, but it means "proceeds" depends on the owner driving each cycle.
- **The fake chat holds one recheck reply.** A multi-cycle test needs a different recheck verdict per cycle to show progress and then the budget.

## 4. Approaches

**A. Model-free chain test, owner-driven continuation (recommended).**
Extend the test host with a queue of recheck replies, then write host tests that run four productive cycles through the real stores. Each cycle: child review, owner-style classification, admission, recheck with fewer grounded blocking findings, recovery returns `Continue`. Add a test that the budget of 8 escalates once exhausted.
- Pros: proves the chain at the depth the scenario names, with no new governance surface; the only production change may be none.
- Cons: the test script is long; the owner-style steps are scripted, not human.

**B. Automatic next-proposal creation on `Continue`.**
When a cycle is productive, the preparer also starts the child review and creates its proposal, as it does for `ChangeStrategy`. The owner still classifies and admits each cycle.
- Pros: "proceeds" becomes closer to automatic; the owner only classifies and admits.
- Cons: more production surface and another trigger path to test; it fires on every productive cycle, which may create unwanted reviews. It also changes the meaning of `Continue`, which today writes nothing.

**C. Policy-only test.**
Extend the domain tests to cover sequences of 4 to 8 `Progress` outcomes and the budget boundary, and stop there.
- Pros: cheapest; no new host plumbing.
- Cons: does not exercise the lineage walk, stale-run guard or recheck across cycles. This is the risk that caused the earlier lineage surprise, so I would not stop here.

## 5. My recommendation

**A.** The chain logic is already in place, and what is unproven is that it holds across more cycles. A proves it through the real stores. B adds automatic reviews that the scenario does not require; I'd revisit it only if the owner wants the next cycle to start without a manual step.

## 6. Decisions needed from the owner

1. **Approach.** A (recommended), B, or C.
2. **Owner steps per cycle.** Under A, each cycle is driven by the owner's classification and admission, scripted in the test. Confirm that is acceptable for the model-free closure.
3. **Budget boundary.** Confirm the escalation test should use the existing budget of 8 (escalate on the eighth exhausted repair), and not a different number.

## 7. What I have not verified

- Whether the lineage walk, which is bounded by the budget, reaches a fourth or later child run without hitting its own limit. A's test would show this.
- Whether the strategy flag stays correct across several cycles. Each child run is `Primary` unless it was an alternate.
