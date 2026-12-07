# Coordinated V2 / Agent Observatory roadmap

Owner-approved sequence, 2026-12-06. Verified integration baseline: `00f321abfbdec82bda6d8b7bbd03a301e545ce4d` (PR #317). This is a navigation and status ledger, not a replacement for milestone definitions or security policy.

| Order | Deliverable | State / exit |
|---|---|---|
| 1 | Reconcile integration baseline | Complete for sequence and integration; V8 route audit carried into V8 |
| 2 | AO3 Final Acceptance | Accepted and merged #310 at e6eaebbd; explicit owner-approved controlled replay alternative |
| 3 | V8 | Active on feature/v8-exact-child-continuation; #311 recovery, #312 persistence, #313 TL decisions, #314 independent review dispatch, #315 delegated repair and #316 delegated planning and #317 lineage authorization/rechecks merged; 30-route registration audit complete; complete collaboration, adaptive planning/root cause, bounded repair convergence and behavioral delivery evidence; behaviorally qualify all 30 routes |
| 4 | AO4 | Genuine six-role coverage after stable V8 contracts |
| 5 | AET scenario acceptance | All 20 original scenarios accounted for with evidence boundaries |
| 6 | AO5 | Workflow Explorer per Observatory plan |
| 7 | V9 | Owner-defined product frontend scope and acceptance |
| 8 | AET-11 | Owner-local live-model qualification |
| 9 | AO6 | Investigation, comparison, export and release acceptance |
| 10 | V10 | Explicit owner-authorized cutover after all dependencies |

## Baseline disposition

V0–V6 complete per slice ledger. V7 formally disposed through #304; actual execution start and runtime source smoke remain blocked by execution promotion; verified delivery evidence remains blocked by V8 acceptance. V1 remains the product. V8 review/repair/recheck/work-plan/recovery changes integrated in #290–#300, #306, #307, #311, #312, #313, #314, #315, #316 and #317, not full V8 acceptance. V9 product frontend remains pending; G0 Observatory foundations are separate.

AO1 (#305) and AO2 (#308) integrated. AO3 qualification closeout has recorded native confirmation and historical Combined evidence in the Observatory ledger. Owner reports AO3_OPERATIONAL_ACCEPTANCE_PASS; original operational report is not available for this reconciliation, so no timings or exact local commit are inferred. PR #309 integration was verified before #310 and #311. AO3 final acceptance is accepted by review with the explicit G2 performance evidence disposition (see #310 and G2 ADR). Do not repeat the qualification sweep or operational gate solely because of this handoff.

## AO3 final gate (closed by review and owner disposition)

Historical required evidence: paired model-free and comparable actual-model performance, live/reconnect and viewport budgets, retention/resource quotas, security negatives, complete backend and EF regression, locked frontend install/audits/tests/build/browser and a reviewable evidence ledger. Preserve G2 thresholds, exact model/provider identities, and G1 deferred wrong-account DPAPI gate for G3. No production activation, generated execution, model pull or automatic substitution. An incomplete report cannot become a PASS marker.

## Authority

- [V2 completion plan](V2_COMPLETION_PLAN.md), [slice tracker](SLICES.md), [parity inventory](PARITY.md), [architecture](ARCHITECTURE.md), [V7 disposition](V7_CLOSEOUT_DISPOSITION.md)
- [Observatory plan](AGENT_OBSERVATORY_PLAN.md), [G1 ADR](AGENT_OBSERVATORY_G1_ADR.md), [G2 ADR](AGENT_OBSERVATORY_G2_ADR.md)
- [AET roadmap](../../docs/AET_ROADMAP.md), [progress](../../docs/AET_PROGRESS.md), [scenario audit](../../docs/AET_ACCEPTANCE_AUDIT.md)
- [Security](../../docs/SECURITY.md), [execution promotion](../../docs/EXECUTION_PROMOTION_REQUIREMENTS.md), [development plan](../../docs/DEVELOPMENT_PLAN_V2.md)

All original exit criteria, authorization and execution restrictions survive this sequencing decision. No subsequent milestone starts merely because a PR was merged. Local Windows qualification and explicit merge approval remain required.


V8 begins with the route/behavior audit and the existing four coherent deliverables: durable communications and delegated TL authority; bounded classification/root cause/adaptive planning; repair/recheck/convergence/recovery; truthful delivery evidence and behavioral acceptance. No new numbered milestones. Preserve local-only inference, Windows gates, V7 restricted routes, and no activation/cutover. Each subsequent PR needs separate merge authority.


Current V8 work: PR #316 durable delegated classification and adaptive remediation planning passed owner-host regression and merged. PR #317 lineage-wide approval (1–8 admissions), immutable consumption history, guarded first admission/atomic source commit, automatic exact-child independent recheck and receipt-bound progress/escalation readback merged at `00f321abfbdec82bda6d8b7bbd03a301e545ce4d`. Owner-generated additive migration reviewed; Windows format/build/EF consistency passed at `287a04659e53d3c19b6c76def779033d507eeee7`. Initial full regression: 1327 total, 1299 passed, 1 restart-recovery failure, 27 skipped. Exact failing test passed in isolation; owner subsequently reported V8_LINEAGE_RECHECK_PASS for guarded full regression; final counts not separately reported. Intermittent recovery failure remains recorded. Active branch feature/v8-exact-child-continuation targets durable exact-child epoch handoff and bounded autonomous continuation. Further child admissions are deliberately refused until exact-child coordination epoch handoff, fresh independent review/triage and TL decision orchestration are connected; AutomaticContinuationEnabled remains false. A static recheck is not verification or complete issue closure. Root-cause investigation and actionable operational graph continuation, autonomous multi-cycle behavioral acceptance, and delivery acceptance remain open. No production activation, execution promotion or cutover.


**Exact-child coordination implementation (owner Windows qualification pending):** the first successful receipt-bound recheck with remaining concerns and budget can now atomically retire its prior session as Continued, insert the exact-child session and append an immutable coordination receipt. Historical root approval is reconstructed separately; the existing source-write and first-admission guards are unchanged. Idempotent replay, stale/revoked evidence refusal, child invalidation on stop/revoke, cascade coverage and scripted host regression added. Restart still interrupts active sessions and does not replay inference. A new generated migration is required for the receipt table and session-state constraint; use `v2/Test-V8ExactChildCoordination.ps1`. Fresh independent child reviews, operational investigation, subsequent automatic admission and multi-cycle convergence remain open; `AutomaticContinuationEnabled` remains false. No execution or verification promotion.
