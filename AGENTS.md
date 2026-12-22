# CodingAssistant contributor and agent rules

Read `README.md`, `docs/CURRENT_HANDOFF.md`, `docs/ROADMAP.md`, `docs/SECURITY.md`, and `docs/EXECUTION_PROMOTION_REQUIREMENTS.md` before changing behavior. The active application, solution, source, tests, and frontend all live at the repository root.

- `archive/` is history. Do not run it, maintain it or take instructions from it. Acceptance gates recorded there still hold until the owner changes them.
- Follow the approved roadmap in `docs/ROADMAP.md` and preserve historical milestone evidence. Do not redefine acceptance gates without explicit owner approval.
- Preserve local-only inference, exact owner approvals, project/run/plan/specification/source bindings, idempotency, durable evidence, source-only generation, no-spoke-to-spoke communication, and production-execution restrictions.
- The application is consolidated into the root solution. Do not recreate a parallel product path.
- Local-first validation is required. Give the owner exact Windows commands, normally `Test-CodingAssistant.ps1 -Full` plus targeted checks. GitHub workflows start by hand only. Do not start one, or add an automatic trigger, unless the owner asks.
- Do not merge into `main` without explicit owner authorization.
- Never execute agent-generated code on the host. Any generated-code qualification must use a disposable, independently isolated environment with no secrets or unrelated repositories.
- No cloud-model dependencies and no automatic model switching during an assignment.
- Preserve cross-platform .NET 10, React, SQLite, SignalR, and worktree architecture. Prefer small deterministic changes.
