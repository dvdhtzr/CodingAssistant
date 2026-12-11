# Original AET roadmap — November 24, 2026

**AO4 implementation checkpoint — 2026-12-11 (supersedes earlier AO4 active-work notes):** Draft [PR #333](https://github.com/dvdhtzr/CodingAssistant/pull/333), branch `feature/ao4-six-role-observability`; source checkpoint `c576a6d6bbe560abc78cf5bbdab29bd2cb7d0426`. Added fail-closed observation/receipt joins, bounded terminal authority classifications and observer-isolation tests, exact historical lineage recheck/handoff readback, observed contract limits and policy identity, role inspector tests, and a draft consolidated owner-local runner with paired six-role overhead fixture. AO4 remains **implementation incomplete; acceptance not run**. The runner deliberately emits `AO4_ACCEPTANCE_BLOCKED` before validation until mandatory remaining coverage is implemented; no owner-local execution requested. Remaining: exact ordinary and staged/delegated repair receipt correlation, complete role-specific semantic context/policy inspection, exhaustive registered operation/authority/terminal matrix, recovery and observer saturation/storage failure, and complete browser/security/retention/reconnect/quantitative gate coverage. Authored tests are unexecuted; no compilation, acceptance, inference, production activation or generated source execution claimed. Continue the existing AO4 plan, not AO5; merge only after successful acceptance and explicit owner disposition. Preserve G1/G2, independent Lead/QA reviews, all twenty original AET scenarios, #76/#111, D12.4 E3/F, V8 runtime qualification and execution-promotion obligations, and the separate V10 root application/solution consolidation with its existing safeguards.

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
