# Original AET roadmap — November 24, 2026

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
