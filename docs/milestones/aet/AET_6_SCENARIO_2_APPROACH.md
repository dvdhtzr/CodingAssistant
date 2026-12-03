# AET-6 — Scenario 2 approach: review finding is autonomously assigned, repaired and independently verified

Status: **PROPOSED 2026-12-03. For owner selection. No code or tests are written until the owner selects an approach and approves a test-first plan.** Untracked.

## 1. What the scenario requires

Audit row 2 (`docs/AET_ACCEPTANCE_AUDIT.md`): *"Review finding is autonomously assigned, repaired and independently verified."* Status MF-partial: the model-free assign → repair → verify state machine is covered; live model repair and independent verification remain owner-host gates.

The word "autonomously" needs a decision (section 5, question 1).

## 2. What v2 already has

- **Review findings.** Lead and QA reviews save findings per exact source (`LeadReviewWorkflowTests`, `QaReviewWorkflowTests`). A completed lead review can trigger a child proposal (`RepairRecoveryService.ReviewCompletedAsync`).
- **Repair proposals.** `RepairProposalService` creates a proposal from a review, and the owner classifies its findings (`RepairProposalWorkflowTests`).
- **Repair cycles.** `RepairCycleService.AdmitAsync` admits one cycle from an exact classified proposal; `RepairCycleHandler` writes the repair under the exact-scope source writer (`RepairCycleWorkflowTests`).
- **Independent verification.** `RepairRecheckGate` and `RepairRecheckHandler` check the cycle's grounded findings with a Lead recheck; `QaReviewWorkflowTests` covers a separate QA verdict.
- **Issue dispositions.** The AET-4 disposition ledger records each finding's owner decision (`IssueDispositionEndpointTests`).

## 3. What is missing or unproven

- **No single end-to-end assign → repair → verify test.** Each stage is tested alone or in pairs. Nothing runs one lead-origin finding through admission, repair and an independent recheck verdict in one host test.
- **No automatic assignment.** Admission and classification are owner steps by design. Whether "autonomously assigned" requires the system to assign without the owner is a product decision, not a gap in tests.

## 4. Approaches

**A. Owner-admitted end-to-end state machine (recommended).**
One host test per path, using the scripted chat: a lead review produces a grounded finding; the owner classifies it and admits the cycle; the repair writes the exact-scope source; a recheck with an independent Lead verdict marks the finding addressed. Add negatives: an unclassified finding cannot be admitted, and an unaddressed recheck leaves the finding open.
- Pros: uses existing stores and gates; no new authority; matches the owner-governed design already in use for scenarios 8 and 9.
- Cons: "autonomously assigned" means the system routes the finding and the owner decides admission. If the owner wants no owner step, A does not satisfy the wording.

**B. Automatic admission under a delegation policy.**
Add a `RepairRoute` delegation so that a grounded lead finding is admitted to a repair cycle without the owner's classification, within the policy's scope and budget.
- Pros: matches the literal wording.
- Cons: new authority surface, new delegation operation, and a policy the owner has not approved. It needs its own approach proposal and owner sign-off.

**C. Policy-only tests.**
Unit tests on the disposition and proposal state transitions, with no host run.
- Pros: cheapest.
- Cons: does not prove the stores connect; I would not stop here.

## 5. My recommendation and owner decisions

**A.** It closes the state machine at the depth the audit asks for, without adding authority. Before the plan is written, the owner needs to decide:

1. **Meaning of "autonomously assigned".** Is owner classification and admission acceptable (A), or must the system admit a grounded lead finding without the owner (B)?
2. **Verification source.** Should the independent verdict come from the Lead recheck, the QA review, or both?

## 6. What I have not verified

- Whether a grounded lead finding always has a path to a classified proposal in the current code. The end-to-end test would show this.
- Whether the recheck verdict is recorded against the same finding identity the proposal used. Finding identity is the path today, so multi-file repairs with two findings on one path are untested.

## 7. Owner selection (2026-12-03)

- **Approach:** A selected.
- **Meaning of "autonomously assigned":** owner classification and admission, as A assumes. Nothing in this slice adds automatic admission.
- **Verification source:** not answered by the owner. I take the default: the independent verdict comes from the Lead recheck, which is a different agent from the Software Engineer who repaired the file. QA stays out of closure.

## 8. Proposed plan (test-first, owner approval required before the red run)

Production change expected: none, unless the red run shows a gap.

1. **Assign → repair → verify, end to end (positive).** One host test: a grounded lead review finding is classified by the owner and admitted as a repair cycle; the Software Engineer repairs the exact file; a Lead recheck returns an addressed verdict for that finding; the owner closes it through the disposition ledger. Assert the finding ends verified, the verifier role is LeadSoftwareEngineer, and the repairer role is SoftwareEngineer.
2. **Owner gate before closure (negative).** The same chain with an addressed recheck but no owner disposition: the finding stays open. Already partly covered by `Recheck_addressed_verdict_never_closes_the_finding_without_owner_disposition`; the new test adds the lead-origin path.
3. **Unclassified finding cannot be admitted (negative).** Covered by `Repair_cycle_admission_refuses_without_owner_authorization_unclassified_findings_or_out_of_scope_paths`; reference it, do not duplicate.
4. **Identity boundary (boundary).** Two findings with the same path: the recheck must not close the second with the first's verdict. This is the finding-identity gap in section 6 of the proposal; if it fails, it is a real gap and the fix is a separate slice.

Helpers to reuse from `RepairCycleWorkflowTests`: `ClassifiedProposalAsync`, `AdmitRepairAsync`, `RepairRequest`, `RecheckToCompletionAsync`. They are private, so the new test lives in that partial class or the helpers become internal.

Stop point: I show the red run for steps 1, 2 and 4, then stop before any implementation. Steps 1 and 2 may already pass on existing code, as in Scenario 12; if so I report that and ask whether a single chain test is enough to close the scenario.

## 9. Red run (2026-12-03)

Test added: `Lead_finding_is_repaired_rechecked_addressed_and_then_closed_by_the_owner` in `RepairCycleWorkflowTests.cs`.

- **Passes:** the repair runs, and the Lead recheck returns an Addressed verdict for the finding.
- **Red:** the owner's disposition of the finding returns **NotFound**, not OK.

Cause (read from code, not yet changed): `EfRepairProposalStore.IssuesAsync` with no run id lists only the **latest** run's issues. After a repair is admitted, the latest run is the repair's child, so the original lead finding is outside the list that the disposition lookup (`EfIssueDispositionStore.FindIssueAsync`) searches. The disposition path therefore cannot reach a finding that a repair cycle has addressed.

A second constraint, from `IssueDispositionPolicy`: owner disposition refuses **Critical and Major** findings (`SEVERITY_NOT_DISPOSITIONABLE`) and any non-static finding. The fixture's lead finding is Major, so even on the latest run it could not be closed this way.

So in v2 a repaired, rechecked finding has no closure path. This is a design decision, not a test fix. Options for the owner:
1. Let the disposition look up issues by their origin run (the finding's source), so the owner can close a repaired finding after its child run exists.
2. Let an Addressed recheck, confirmed by the owner, close the finding through a new verified state, separate from the disposition ledger.
3. Keep the current behaviour and record that scenario 2 closes only up to "repaired and rechecked", with closure out of scope.

Scenario 2 stays open until you choose. Not done: the identity-boundary test (plan step 4).

## 10. Origin-run lookup (2026-12-03)

- Changed `EfIssueDispositionStore.FindIssueAsync` to search the project's runs, newest first, instead of only the latest run. An owner can now dispose a finding from the run it came from.
## 11. Severity allowance and chain test (2026-12-03)

- Owner decision: "Allow Major and Critical". `IssueDispositionPolicy` no longer refuses by severity. Any Lead Architecture or Maintainability finding is eligible at any severity.
- This is broader than "repaired and addressed findings only". The owner's answer named severity, not repair status. Narrowing to repair-addressed findings needs the recheck verdict to reach the disposition decision; that is not built. Open for the owner.
- The chain test's fixture finding was category `Correctness`, which the AET-4 rule (Architecture and Maintainability only) still refuses (`NOT_STATIC`). The owner's decision covered severity only, so the category rule is unchanged. The chain test now uses an Architecture-category Lead finding (`RepairLeadArchitectureFinding`), and selects that issue by category, because the seed run also produces a Correctness issue.
- Results: Domain 370/370, Application 85/85, Infrastructure 118/118, Host 319/319 (includes the chain test). `Recovery_after_no_progress_starts_one_child_lead_review_and_then_the_child_proposal` failed once in one full Host run, did not reproduce in that run or in three isolated runs, and its failure message was not captured.
- Nothing is committed.

Owner decision (2026-12-03): keep the rule as it is. Any Lead Architecture or Maintainability finding is closable by the owner at any severity, whether or not a repair addressed it. No narrowing to repair-addressed findings.
- Plan step 4 (identity boundary) is done: `Recheck_of_one_finding_never_closes_a_second_finding_on_the_same_path` passes on existing code. Two Lead findings on `index.html`; a recheck of the classified Architecture finding leaves the Correctness finding Open. No production change.
- Host 320/320 with this test. Scenario 2's model-free chain is complete; live-model verification stays an AET-11 gate.
