# Original AET roadmap — November 24, 2026

**AO4 implementation checkpoint — 2026-12-11 (supersedes earlier AO4 active-work notes):** Draft [PR #333](https://github.com/dvdhtzr/CodingAssistant/pull/333), branch `feature/ao4-six-role-observability`; validation source checkpoint `1b1f1392e745cd2e604deb9ba8ef11345b267eee` (subsequent documentation-only commit is the exact owner-validation head). Ordinary independent recheck receipts, staged/delegated repair source-write lineage, exact historical recheck/repair readback, bounded role context and contract pointers, operation matrix evidence, SQLite observer failure isolation, cancellation/restart/revocation fixtures, six-role filters and paired overhead fixtures are committed. `v2/Test-AO4Acceptance.ps1` is now runnable on the clean consolidated Windows checkout with explicit installed local-model authorization. It checks formatting/build, full backend/EF, per-operation evidence for all 23 enumerated IDs, locked frontend/audits/browser, real Host/browser budgets, five-pair six-role model-free overhead and actual-local six-role/MCP evidence. **No tests or inference have been executed here; owner-local validation is required now.** A successful run emits `AO4_VALIDATION_PASS_PENDING_ACCEPTANCE`, not milestone PASS. Exact ordinary discovery/planning/draft/preview accepted-lease-to-persisted-artifact correlation and complete operation-specific terminal/handoff evidence reconciliation remain open; the model-free paired workload does not establish actual-model or browser-connected overhead. Preserve original quantitative criteria, prior AO3 limitations, G1/G2, all original AET scenarios, independent reviews, V8 outstanding promotion gates and V10 root consolidation. No generated application execution, production activation, merge or AO5 advancement.

**Current checkpoint — 2026-12-11 (supersedes prior active-work/status notes, which remain historical):** Owner reported `AK3_ACCEPTANCE_PASS` for exact qualified head `38649ec7df3622ac9a5655b489e1c176bb2e1e76` and explicitly authorized formal closure and merge. [PR #332](https://github.com/dvdhtzr/CodingAssistant/pull/332) merged at `38d0430d619492c66472072205c7c344eeba3a98`; direct comparison reports zero differing files. Final raw report, evidence directory and numerical counts not independently inspected; retained intermittent FullProtocol capture failure remains documented. AK1–AK3 development acceptance closed. AO4 is the next active milestone, following the original Observatory plan; inventory actual operations and terminal paths, implement genuine six-role observation and provenance/role views, then one consolidated owner-local acceptance gate. No AO5 advancement before AO4 acceptance and disposition. Preserve all twenty original AET scenarios, independent reviews, G1/G2, #76/#111, D12.4 E3/F, product acceptance, authorization boundaries and execution-promotion gates. Use installed local Ollama models exclusively; production execution disabled. No generated source execution authorized.

**Explicit V10 deliverable (owner-approved 2026-12-11):** Consolidate into one active root CodingAssistant application and solution on main as part of the separately owner-authorized cutover, not AO4. Retain recoverable v1 history and both stores/credentials/evidence until qualified migration, backups, isolation, rollback and owner approval; reconcile build, test, launchers, CI, paths and docs; verify all existing regression/security/parity and cutover obligations. Do not relocate or retire source or data early; production execution remains disabled unless separately promoted.

**Canonical recovered milestone definitions.** The following roadmap and mandatory acceptance scenarios are copied verbatim from the November 24 implementation handoff `Pasted text(20261124-172312).txt`. The owner subsequently explicitly approved the reconciled six-agent team, baseline `b306203ecc33990691f407af615064e07087c490`, and AET-0 through AET-11. Do not renumber or reinterpret these milestones based on later chat summaries.

## RECONCILED ROADMAP

Use AET prefix to avoid confusion with historical M0/M1 milestone names.

AET-0: Complete baseline validation and compatibility assessment. Confirm branch ancestry, CI, existing six-agent roster reconciliation and unresolved security/runtime blockers.

AET-1: Durable agent communication, role capabilities and delegated authority.

AET-2: Early live engineering activity foundation. Extend SignalR and structured telemetry so new collaboration can be observed during development.

AET-3: Independent Lead Software Engineer, model assignment, skills and review contracts.

AET-4: Unified engineering issue lifecycle, challenge handling, repair ownership and independent verification.

AET-5: Adaptive engineering planning, work-package dependencies and revision-aware review checkpoints.

AET-6: Autonomous collaborative orchestration, Technical Lead decisions, direct communications and progress-based repair recovery.

AET-7: Resource-aware inference scheduling, work leases, checkpoints, cancellation and restart recovery.

AET-8: Qualified build and functional verification integration. Preserve all execution authorization and security gates.

AET-9: Polished Engineering Floor with six agent workstations, live handoffs, contextual inspection, work-plan views and Code Atlas integration.

AET-10: Evidence-backed automatic delivery and engineering retrospective.

AET-11: Full end-to-end qualification, real local models, regression tests, browser usability, security and recovery.

## MANDATORY ACCEPTANCE SCENARIOS

- Independent reviewer finds a deliberately introduced architectural defect without modifying source.
- Review finding is autonomously assigned, repaired and independently verified.
- Engineer challenges an invalid finding using approved architecture evidence.
- QA discovers a functional defect after successful code review.
- QA repair triggers rebuild, independent review and regression verification.
- New source revision invalidates affected previous approvals.
- Technical Lead safely reorganizes work dependencies.
- Productive repair proceeds beyond three cycles.
- Ineffective repair triggers a different strategy or safe escalation.
- Unauthorized agent source writes are rejected.
- Malformed or truncated model output cannot corrupt source or project state.
- Durable messages and assignments survive interruption without duplicate execution.
- Configured inference capacity is enforced.
- Actual agent interactions and operational events are visible during execution.
- Pausing terminal scrolling does not pause engineering.
- Code Atlas reflects real persisted source changes.
- Delivery is blocked when mandatory verification is missing.
- Retrospective matches actual persisted evidence.
- Existing saved projects survive schema migration.
- Existing interview, multiple-choice interaction, project switching, role model assignments, architecture recovery and Windows launcher behavior remain functional.

## Maintenance and acceptance discipline (November 28 clarification)

- See [AET_ARCHITECTURE_V1.md](AET_ARCHITECTURE_V1.md) for recovered architecture and [AET_PROGRESS.md](AET_PROGRESS.md) for mutable status, evidence, blockers and next actions. The roadmap itself is not a status report.
- Proceed in milestone order, reusing existing implementations. Subdivide work only when traceable to the original scope; do not invent replacement milestone definitions.
- AET-6 owns autonomous collaboration and repair; AET-9 is the Engineering Floor; AET-10 is delivery and retrospective; AET-11 is real-model end-to-end qualification. Later handoffs that assigned these different meanings are not authoritative.
- Security, runtime and exact-scope approval gates in [SECURITY.md](SECURITY.md), [EXECUTION_PROMOTION_REQUIREMENTS.md](EXECUTION_PROMOTION_REQUIREMENTS.md), and [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md) remain binding.
- Run regression tests locally by default; historic CI evidence is not owner-host qualification. Do not infer a milestone pass from code presence, mocks or a prior fixture run.
- Update the progress tracker when commits, merges, validation, blockers or next tasks change. Preserve prior evidence and note the exact tested revision and platform. Escalate only genuine blockers, material deviations and required owner approvals.

### Owner-approved AO4 performance acceptance amendment — 2026-12-11

The owner explicitly approves closing AO4-C4 as **closed by disposition, target not consistently met**; no further performance optimization or repeated benchmark attempts to obtain a pass. This supersedes only earlier instructions making the paired timing threshold blocking or requiring further C4 investigation. Preserve the original max(100 ms, 5% of baseline median) difference-of-medians formula as a monitored nonblocking target; retain every failed and successful measurement, including the profiled diagnostic as diagnostic only. No performance pass is inferred from this decision. Ten balanced unprofiled pairs, the exact durable-job completion boundary, all six roles, exact source fingerprints and lease states, 45 observations and six ordinary artifact receipts per enabled sample, zero disabled, no inference/browser, all samples and artifact/handoff checks remain mandatory. Missing/malformed evidence, any non-timing assertion failure, and all other quantitative browser budgets remain blocking.

Latest owner attempt at `b8c462ec21f76c5fd208a892bf325336e706dd13`, directory `CodingAssistant-AO4Acceptance/b8c462ec21f7-a887300cdca345839247fb782d775aba`, reached the paired benchmark and stopped with exit 2, "AO4 paired median overhead exceeds the approved budget." Retain that failure unmodified; exact raw medians/counts not independently inspected here. The acceptance runner now distinguishes the exact isolated timing assertion from all other failures, recomputes the original metric from all samples, checks the retained workload evidence and records target met/missed separately. Historical strict correction/diagnostic tools and reports remain unchanged and are not acceptance gates.

Resume the exact retained attempt with `v2/Test-AO4Acceptance.ps1 -ExpectedCommit <amendment head> -ResumeEvidenceDirectory <exact retained directory> -AuthorizeActualLocalInference`. Reuse only the verified successful stage records and logs, hash-bound matrix and browser reports, and exact unprofiled paired report from that attempt; the runner checks source ancestry and allows only this acceptance-script/documentation change, revalidates matrix/receipt/handoff/browser and paired evidence, and rebuilds locally for the remaining actual-local test. The paired report was not hash-bound by the failed historical runner; record a new readback hash without claiming a historical binding. Retained files are copied to a separate evidence directory, original files never rewritten. If any evidence/provenance check fails, stop; do not silently bypass it or relabel old results. Fresh full validation remains available but is not requested when retained evidence is valid.

AO4 remains open pending actual-local six-role/MCP qualification on the amended head, independent raw evidence review and complete operation-specific terminal/handoff reconciliation, then explicit formal owner acceptance and PR #333 merge. No AO5 advancement before closure. Local installed Ollama models exclusively; production and generated-source execution disabled; no change to correctness, security, consent, durability, provenance, independent Lead/QA review, authorization, G1/G2, #76/#111, D12.4 E3/F, all twenty original AET scenarios or execution-promotion requirements. V10 single root application and solution consolidation remains an explicit separate deliverable.
