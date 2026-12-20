> **New product roadmap (approved Nov 20, 2026):** [Development Plan v2.0](DEVELOPMENT_PLAN_V2.md) governs the six sequential phases of the evolving working project generator. The M0–M3 architecture, evidence and security requirements below remain preserved and binding. V2 does not relax issue #76 or #92 security gates.

# Implementation plan and acceptance gates

Architecture v1.0 (2026-11-18), decisions 0–39 approved. Owner granted implementation permission and GitHub development operation permission November 18.

## M0 — Model and hardware feasibility (GREEN on Dell; Windows separately gated)

1. **Inventory:** OS, CPU/GPU/RAM/storage, Git, .NET, Node, Ollama, OpenCode/OpenClaw, model digests. Read-only `tools/m0/preflight.py`.
2. **Inference:** measure `tools/m0/inference_probe.py` tool-call correctness, latency and model identity on both hosts.
3. **OpenCode:** verify selected explicit Ollama model and tool usage, no silent provider fallbacks.
4. **Fixtures:** three standardized independent tasks: API feature, known C# repair, full-stack React + .NET.
5. **Benchmarks:** three repeats/task/model, identical starts, in a disposable **OS-isolated** environment. Preserve evidence and source-state hashes.
6. **Qualification:** >=2/3 successful per task and >=7/9 total; no unauthorized operations, false verified claims or unrecoverable state failure; independent safety review required.

**Dell M0 exit — GREEN (November 19, 2026).** Local `qwen3.5:4b` using pinned OpenCode and rootless/offline Podman achieved **9/9** original frozen functional verifications. The owner then ran independent M0.18 review against all nine saved workspaces: `EVIDENCE_REVIEW_PASS`, nine `EVIDENCE_PASS` results, and independently derived `QUALIFIED`. Raw historical benchmark results remain unchanged; the independent audit is an append-only sidecar. This is a **recorded-evidence-level qualification** and not a cryptographically attested execution transcript or an unconditional security guarantee. Windows-host M0 runtime acceptance was not demonstrated by Dell results and is separately gated. See `docs/milestones/m0/M0_INDEPENDENT_EVIDENCE_AUDIT.md` and `docs/milestones/m0/M0_STATUS.md`.

## M1 — Secure orchestration (YELLOW: M1.12 real Gateway → ACPX → OpenCode → local Qwen coding and independent .NET evaluator GREEN on Dell)

Validate real OpenClaw Gateway → ACP → OpenCode integration. Read-only planning; exact plan-version/hash owner approval; worktree-scoped coding; OS-enforced file/process/network restrictions including children; 10 required negative security tests; durable run state and crash/reconnect reconciliation. Linux and Windows independently gated.

**M1.12 verified Dell exit (November 19, 2026):** with exact owner approval for a fixed disposable C# build repair, the actual integrated Gateway/ACPX/OpenCode path completed 17 ACP events and 9 tool calls with 6/6 host-verified pinned-Qwen inference requests, no denied/failed requests and a separate offline .NET evaluator result of `VERIFIED`. Podman guest cleanup and all three Gateway health checks passed. Cgroup peak 107 (under a new enforced 256 PID ceiling) explains why the earlier 96 limit was likely insufficient. **This is an M1.12 sub-gate GREEN, not overall M1 GREEN.** Remaining: durable run-state/reconnect/crash handling, idempotent execution, integrated adversarial tests, generalized owner-approved worktree scope, and separate Windows security/runtime acceptance; do not repeat M1.12 without a specific need.

## M2 — .NET 10 foundation (IN PROGRESS; control-plane vertical slice)

Minimal APIs in vertical slices, local single-owner auth, SQLite/EF Core, tasks, plans, approvals, immutable evidence, idempotency, concurrency, monitoring, reconciliation, SignalR and unit/integration/security tests.

**First product slice (issue #73):** implemented `src/CodingAssistant.Api`, an authenticated IPv4 loopback-only Minimal API using private SQLite. Users can create/list tasks, submit immutable versioned planning-only SHA-256 summaries and approve the **current exact plan** with full `APPROVE <hash>` text. Task creation is idempotent by request key and plan changes use optimistic version checks; prior approval does not survive a revision. Real HTTP/SQLite smoke tests exercise restart persistence, unauthorized access and concurrent plan edits on both CI platforms.

**Critical separation:** This is a task/approval **control plane only**. An approved M2 record has `executionEnabled=false` and cannot start OpenClaw, ACPX, OpenCode, Ollama or a container. Connecting to M1 requires
a separately audited adapter with the existing original-host exact plan, local model, Podman scope and independent evaluator. The next M2 slice (#75, partial) adds authenticated SignalR, transactionally durable non-executable run intents, numbered event replay, and cancellation of **pending intent** only. SignalR is a hint; SQLite remains the truth. Real worker-state coordination, cancellation of active agent execution and React Mission Control are still required; **M2 as a whole is not GREEN**. See `docs/milestones/m2/M2_CONTROL_PLANE.md`. Known non-blocking debt is recorded in issues #68–#72.

## M3 — Mission Control

React/Vite/TypeScript UI for project/model selection, objective entry, plan review/approval, live progress, guidance/pause/cancel, diffs, tests, Git operations, reconnect and durable history.

Never introduce speculative microservices, Redis, Kubernetes, distributed runners, or an additional orchestration engine.

Milestone outcomes: GREEN, YELLOW, RED, BLOCKED; missing evidence never implies success.

## M1/M2 bounded closeout — 2026-12-19

The current durable control-plane slice is recorded in
[M1/M2 qualification closeout](M1_M2_CLOSEOUT.md). The closeout accepts the
implemented exact-plan control plane, durable run intents, concurrent
idempotency reconciliation, startup recovery fencing and no-auto-replay
regression coverage for this development candidate. It deliberately does not
mark M1 or M2 GREEN: genuine execution-worker crash/restart evidence, active
worker reconciliation, generalized approved worktree scope, ten integrated
adversarial cases, Windows runtime/security qualification and final
plan/model/image/evaluator/evidence reconciliation remain open.

### Deterministic lifecycle seam — 2026-12-19

`M1QualificationLifecycle` and its focused tests provide the next model-free
qualification seam. The seam is not registered in the host and does not
dispatch a worker. It validates exact task/run/plan/source/evaluator bindings,
checkpoints a single dispatch, fences active states on recovery, handles
cancellation with cleanup uncertainty, hashes evidence before terminal commit,
and supports deterministic crash injection before and after those checkpoints.
This is preparatory engineering evidence only; it does not close the real
worker, integrated-security, or Windows gates.

The qualification harness now has a SQLite-backed journal implementation and
an explicit `AddM1QualificationLifecycleForQualification` registration used
only by qualification hosts. The default host remains unregistered and
fail-closed. The journal persists the exact bindings, lifecycle checkpoint,
dispatch count, evidence digest, and terminal-commit flag across host restart.

## Deferred capability — pluggable engineering skills (owner request, 2026-11-19)

Preserve a future **versioned, pluggable skills** interface for engineering workflows such as refactoring, code review, test creation and testing. Investigate compatibility with commonly distributed external skills, including Anthropic-style skill packages, when the core milestones are ready. Treat externally sourced skill descriptions, prompts, scripts and tools as **untrusted inputs**, never as authority to bypass exact owner approval, scoped permissions, model/provider pinning or OS-enforced isolation. Explicit install/review, provenance, declared capabilities, per-skill approval and audit evidence will be mandatory. No skills loader or third-party execution is authorized in M0. This is a backlog requirement, not a change to approved M0–M3 acceptance criteria.


## Completed roadmap item — Mission Control UX redesign

The active completed work item is the information-architecture redesign described in
[UX_REDESIGN_ROADMAP.md](UX_REDESIGN_ROADMAP.md). The current Engineering Studio
is too dense to guide a first-time owner: it combines project overview, team
coordination, engineering controls, Code Atlas, raw activity, QA context,
model assignment and diagnostics in one surface. The redesign separates those
concerns into six purpose-driven destinations: Overview, Product Owner, Team,
Engineering, Quality & Delivery, and History.

This is a UX restructuring, not permission to relax any safety boundary. Exact
plan/specification bindings, approval and authorization checks, idempotency,
local-only inference, source-only generation, no-spoke-to-spoke communication,
and production-execution restrictions remain binding.

Implementation order:
1. Establish page ownership and clear navigation.
2. Make Overview the concise default landing page.
3. Give Product Owner requirements and approval their own page.
4. Reduce Engineering to the essential source-generation workflow.
5. Consolidate QA and delivery evidence.
6. Move technical inspection and raw ledgers into Team/History.
7. Add persistent reset workflow access while preserving all reset guards.
8. Validate desktop, mobile, keyboard access, 33% zoom, frontend, .NET and browser workflows.

The successor application has now been consolidated into the repository root. There is no separate product path or runtime. The former v1 root implementation is retired from the active tree; its historical commits and retained milestone evidence remain available through Git history and `docs/`.

### UX redesign final acceptance — 2026-12-19

The owner-host acceptance gate is complete on `feature/product-owner-hub-spoke`:

- .NET build passed.
- `dotnet format --verify-no-changes` passed.
- The full .NET solution test run passed: 1,793 passed, 67 skipped, 0 failed.
- Frontend typecheck and unit tests passed: 75/75.
- Both production bundles built successfully.
- The complete browser acceptance matrix passed: 10/10.
- The root consolidation is validated; the former `v2/` tree is no longer a product or runtime boundary.
- No production execution, deployment, hosted CI, or merge to `main` was performed as part of this acceptance run.

The Mission Control UX redesign and root consolidation are complete for this branch. Remaining release work is branch integration and local cleanup of any untracked retired directory in the owner’s Windows checkout.
