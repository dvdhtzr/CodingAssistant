# CodingAssistant contributor and agent rules

Read README.md, docs/IMPLEMENTATION_PLAN.md, docs/SECURITY.md, docs/CURRENT_HANDOFF.md and docs/EXECUTION_PROMOTION_REQUIREMENTS.md before changing behavior.

- For Autonomous Engineering Team work, also read [recovered architecture v1.0](docs/AET_ARCHITECTURE_V1.md), [original AET-0–AET-11 roadmap](docs/AET_ROADMAP.md), and [living progress tracker](docs/AET_PROGRESS.md). The original milestone definitions and 20 mandatory scenarios take precedence over conflicting chat summaries or older handoff labels. Update the tracker with exact commits, evidence, blockers and next action at each substantive checkpoint; do not redefine milestones without explicit owner approval.
- The **v2 rewrite** lives in `v2/` (approved [ADR V2-001](v2/docs/ARCHITECTURE.md), progress in [v2/docs/SLICES.md](v2/docs/SLICES.md)). Read the ADR before changing anything under `v2/`; its architecture tests, warnings-as-errors and formatting rules are enforced by the build. v1 (everything outside `v2/`) remains the product until the owner authorizes cutover. A v1 behaviour change merged to `main` must be added to the "v1 changes to port" ledger in SLICES.md.
- Local-first validation: give the owner exact Windows commands (normally `Test-CodingAssistant.ps1 -Full` plus targeted checks). Do not manually trigger or rerun GitHub Actions unnecessarily. Existing automatic triggers remain unchanged. No CI/model-free result substitutes for owner-host runtime qualification.
- Do not merge into main without explicit owner authorization. Direction approval is not execution permission.

- The owner approved [Architecture Extension A1](docs/ARCHITECTURE_EXTENSION_A1.md) for portable Agent Skills, qualified multi-language runtime profiles, per-attempt isolated containers, independently evidenced build/test/repair and honest ZIP verification. Follow the phase mapping in that ADR; approval of the direction is **not authorization to execute arbitrary generated code**.
- Follow the approved [Development Plan v2.0](docs/DEVELOPMENT_PLAN_V2.md) **Phase 0 → 1 → 2 → 3 → 4 → 5** for new product work; finish each acceptance gate before the next phase. Preserve the historical M0 → M1 → M2 → M3 architecture/qualification and all binding security gates in [IMPLEMENTATION_PLAN.md](docs/IMPLEMENTATION_PLAN.md). Never mark a gate GREEN without reproducible evidence.
- Implementation requires owner authorization; future product-managed coding requires approval for exact plan version and hash.
- OpenClaw's default sandbox does not automatically isolate external ACP/OpenCode harnesses. OpenCode permission rules alone are not an OS sandbox.
- Run benchmarks that execute agent-generated code only in a disposable, independently isolated environment. Never grant a coding agent access to secrets, unrelated repos or operating-system administration.
- No cloud-model dependencies; no automatic model switching during an assignment.
- Preserve cross-platform .NET 10/React, SQLite, SignalR and worktree architecture. Prefer small changes and deterministic checks.
- The owner has authorized GitHub pushes, PR creation and merges for development of CodingAssistant in this conversation; that does not weaken the agent product's required approval policies.
