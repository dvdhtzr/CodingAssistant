# v1 → v2 parity inventory

Every HTTP endpoint in v1 (`src/CodingAssistant.Api/Hosting/ApiHost.cs` at `a42ea0b`), grouped by the v2 module and porting slice that owns it. Owner decision (2026-12-02): **port everything**, so every row must reach `Ported` (or `Replaced` with the replacing v2 route named) before cutover. v2 routes may be redesigned; the v2 column records the new route.

Total: 124 endpoints. Unmapped: 0. Historical V7 closeout classification (see [V7_CLOSEOUT_DISPOSITION.md](V7_CLOSEOUT_DISPOSITION.md)): 91 Ported/Replaced, 3 Staged (`POST /runs/{runId}/start`, `POST /source-smoke`, `GET /delivery-evidence`), 30 V8 rows then recorded as Not started. **V8 route registration audit (2026-12-06, main at e6eaebbd):** 17 direct registered counterparts, 6 related but partial replacements, 7 missing full counterparts. The 23 mapped/partial rows are Staged, not accepted; the seven missing rows remain Not started. Registration and source inspection are not behavioral qualification. Keep the historical V7 tally distinct; no V8 route is reclassified Ported/Replaced by this audit. See [coordinated roadmap](COORDINATED_ROADMAP.md). **Merged #312 V8 continuation:** five previously absent collaboration routes now have partial session-lifecycle counterparts; agent-communications has dedicated durable readback. These passed owner-host persistence/lifecycle regression. All remain Staged pending full autonomous behavior. #313 explicit Technical Lead decision job POST/GET qualified and merged; #314 independent Lead/QA dispatch and linked readback qualified and merged. #315 owner-approved exact-parent grant and guarded single-use repair admission/source commit qualified and merged. Delegated planning branch adds session-bound durable TL triage, accepted receipt provenance and source-bound adaptive remediation plan readback; Windows qualification pending. No full automatic repair continuation, operational graph mutation or behavioral reclassification. Historical baseline counts above are preserved.

| Slice | Module | Method | v1 route | v2 route | Status |
|---|---|---|---|---|---|
| V0 | Host | POST | `/api/local-session` | `/api/local-session` | Ported |
| V0 | Host | HUB | `/api/progress` | `/api/activity-hub` + `GET /api/projects/{projectId}/activity` | Replaced (one project activity stream with sequence replay) |
| V0 | Host | GET | `/api/status` | `/api/status` | Ported (payload redesigned: product, generation, localOnly, executionEnabled) |
| V0 | Host | GET | `/api/studio/http-activity` | `GET /api/http-activity` | Ported (V1) |
| V0 | Host | GET | `/healthz` | `/healthz` | Ported |
| V1 | Inference | GET | `/api/inference-capacity` | `GET /api/inference/capacity` | Ported |
| V1 | Inference | GET | `/api/models` | `GET /api/models` | Ported |
| V1 | Inference | GET | `/api/tasks/{id}/agent-models` | `GET /api/projects/{projectId}/agent-models` | Ported (inherited model from Discovery arrives in V2) |
| V1 | Inference | POST | `/api/tasks/{id}/agent-models/{role}` | `PUT /api/projects/{projectId}/agent-models/{role}` | Ported |
| V1 | Inference | GET | `/api/tasks/{id}/inference-leases` | `GET /api/projects/{projectId}/inference-leases` | Ported (V5b-2 adds the Software Engineer digest observation: `modelDigest` and `responseSha256`) |
| V1 | Projects & Activity | GET | `/api/tasks` | `GET /api/projects` | Ported |
| V1 | Projects & Activity | POST | `/api/tasks` | `POST /api/projects` | Ported (idempotent per request ID) |
| V1 | Projects & Activity | DELETE | `/api/tasks/{id}` | `DELETE /api/projects/{projectId}` | Ported (refused while a job is unfinished; cascade delete) |
| V1 | Projects & Activity | GET | `/api/tasks/{id}` | `GET /api/projects/{projectId}` | Ported (the M1 plan part of the v1 view moves to V7) |
| V8 | Collaboration | GET | `/api/tasks/{id}/agent-communications` | `GET /api/projects/{projectId}/agent-communications` | Staged (merged #312: durable receipt-bound inbox/outbox qualified; explicit TL decision producer #313 qualified and merged) |
| V2 | Discovery & Skills | GET | `/api/tasks/{id}/agent-handoffs` | `GET /api/projects/{projectId}/handoffs` | Replaced (view over handoff activity events; later slices add their handoff kinds) |
| V1 | Projects & Activity | GET | `/api/tasks/{id}/engineering-activity` | `GET /api/projects/{projectId}/activity` | Replaced (typed events, v1 kinds and labels, `category` filter) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-messages` | `GET /api/projects/{projectId}/engineering-messages` | Ported (V5b-1) |
| V2 | Discovery & Skills | GET | `/api/agents/roster` | `GET /api/agents/roster` | Ported |
| V2 | Discovery & Skills | GET | `/api/agents/skills` | `GET /api/agents/skills` | Ported |
| V2 | Discovery & Skills | GET | `/api/tasks/{id}/interview` | `GET /api/projects/{projectId}/interview` | Ported |
| V2 | Discovery & Skills | POST | `/api/tasks/{id}/interview/approve` | `POST /api/projects/{projectId}/interview/approval` | Ported (records the SpecificationHandoff once) |
| V2 | Discovery & Skills | POST | `/api/tasks/{id}/interview/specification` | `POST /api/projects/{projectId}/interview/specifications` | Ported |
| V2 | Discovery & Skills | POST | `/api/tasks/{id}/interview/turn` | `POST /api/projects/{projectId}/interview/turns` | Ported |
| V2 | Discovery & Skills | GET | `/api/tasks/{id}/skill-reviews` | `GET /api/projects/{projectId}/skill-reviews` | Ported |
| V2 | Discovery & Skills | POST | `/api/tasks/{id}/skill-reviews/{name}` | `POST /api/projects/{projectId}/skill-reviews/{name}` | Ported |
| V2 | Discovery & Skills | GET | `/api/tasks/{id}/skill-uses` | `GET /api/projects/{projectId}/skill-uses` | Ported (one table for every role's skill uses) |
| V3 | Architecture & Planning | GET | `/api/runtime-profiles` | `GET /api/runtime-profiles` | Ported |
| V3 | Architecture & Planning | GET | `/api/runtime-profiles/{id}` | `GET /api/runtime-profiles/{id}` | Ported |
| V8 | Review, Repair, Collaboration | GET | `/api/tasks/{id}/adaptive-work-plan` | `GET /api/projects/{projectId}/work-plan; POST /api/projects/{projectId}/work-plan/proposals` | Staged (Partial — revisioned graph and TL proposals; session-bound adaptive remediation plan/static root-cause hypothesis branch awaiting qualification, operational graph continuation remains) |
| V3 | Architecture & Planning | GET | `/api/tasks/{id}/architecture-decisions` | `GET /api/projects/{projectId}/architecture-decisions` | Ported |
| V3 | Architecture & Planning | POST | `/api/tasks/{id}/architecture-decisions` | `POST /api/projects/{projectId}/architecture-decisions` | Ported |
| V3 | Architecture & Planning | POST | `/api/tasks/{id}/architecture-decisions/recommend` | `POST /api/projects/{projectId}/architecture-decisions/recommend` | Ported (invalid model content is `MODEL_OUTPUT_REJECTED`, not `INVALID_INPUT`) |
| V3 | Architecture & Planning | GET | `/api/tasks/{id}/architecture-decisions/{topic}/history` | `GET /api/projects/{projectId}/architecture-decisions/{topic}/history` | Ported |
| V3 | Architecture & Planning | POST | `/api/tasks/{id}/architecture-decisions/{topic}/review` | `POST /api/projects/{projectId}/architecture-decisions/{topic}/review` | Ported |
| V3 | Architecture & Planning | GET | `/api/tasks/{id}/implementation-plan` | `GET /api/projects/{projectId}/implementation-plan` | Ported (also returns architecture readiness) |
| V3 | Architecture & Planning | POST | `/api/tasks/{id}/implementation-plan/approve` | `POST /api/projects/{projectId}/implementation-plan/approve` | Ported (a wrong phrase is `APPROVAL_MISMATCH`; the up-front `teamRepair` authorization moves to V4) |
| V3 | Architecture & Planning | POST | `/api/tasks/{id}/implementation-plan/generate` | `POST /api/projects/{projectId}/implementation-plan/generate` | Ported |
| V4 | Delegation | GET | `/api/tasks/{id}/engineering-delegation` | `GET /api/projects/{projectId}/engineering-delegation` | Ported |
| V4 | Delegation | POST | `/api/tasks/{id}/engineering-delegation/approve` | `POST /api/projects/{projectId}/engineering-delegation/approve` | Ported |
| V4 | Delegation | GET | `/api/tasks/{id}/engineering-delegation/history` | `GET /api/projects/{projectId}/engineering-delegation/history` | Ported |
| V4 | Delegation | POST | `/api/tasks/{id}/engineering-delegation/propose` | `POST /api/projects/{projectId}/engineering-delegation/propose` | Ported (the `routineRepair` scope moves to V8: it is validated against repair-cycle state and used only by collaboration, repair and root cause) |
| V4 | Delegation | POST | `/api/tasks/{id}/engineering-delegation/revoke` | `POST /api/projects/{projectId}/engineering-delegation/revoke` | Ported |
| V8 | Review, Repair, Collaboration | GET | `/api/tasks/{id}/upfront-team-authorization` | `GET /api/projects/{projectId}/engineering-delegation` | Staged (Partial — delegation exists; no upfront collaboration admission/stop/recovery binding) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/atlas-imports` | `GET /api/projects/{projectId}/atlas-imports` | Ported (V5c) |
| V5 | Engineering & Code Atlas | POST | `/api/tasks/{id}/atlas-imports` | `POST /api/projects/{projectId}/atlas-imports` | Ported (V5c) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/atlas-imports/drift` | `GET /api/projects/{projectId}/atlas-imports/drift` | Ported (V5c) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/atlas-imports/{importId}` | `GET /api/projects/{projectId}/atlas-imports/{importId}` | Ported (V5c) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/atlas-imports/{importId}/file` | `GET /api/projects/{projectId}/atlas-imports/{importId}/file` | Ported (V5c) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/atlas-imports/{importId}/path` | `GET /api/projects/{projectId}/atlas-imports/{importId}/path` | Ported (V5c) |
| V5 | Engineering & Code Atlas | POST | `/api/tasks/{id}/engineering-runs` | `POST /api/projects/{projectId}/engineering-runs` | Ported (V5b-1; runs as a durable job; resume, adaptive work plans and up-front authorization follow in V5b-2/V5c) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/latest` | `GET /api/projects/{projectId}/engineering-runs/latest` | Ported (V5b-1) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}` | `GET /api/projects/{projectId}/engineering-runs/{runId}` | Ported (V5b-1; `job` is now `run`) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas` | `GET /api/projects/{projectId}/engineering-runs/{runId}/atlas` | Ported (V5b-1) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas-events` | `GET /api/projects/{projectId}/engineering-runs/{runId}/atlas-events` | Ported (V5b-1) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas/drift` | `GET /api/projects/{projectId}/engineering-runs/{runId}/atlas/drift` | Ported (V5b-1) |
| V8 | Review, Repair, Collaboration | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas/evidence` | `GET /api/projects/{projectId}/engineering-runs/{runId}/verification-scope; GET /api/projects/{projectId}/engineering-runs/{runId}/atlas` | Staged (Partial — source/Atlas readback exists; consolidated Lead/QA/repair Atlas evidence missing) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas/path` | `GET /api/projects/{projectId}/engineering-runs/{runId}/atlas/path` | Ported (V5b-1) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas/replay` | `GET /api/projects/{projectId}/engineering-runs/{runId}/atlas/replay` | Ported (V5b-1) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas/replay/{sequence:int}` | `GET /api/projects/{projectId}/engineering-runs/{runId}/atlas/replay/{sequence}` | Ported (V5b-1) |
| V5 | Engineering & Code Atlas | POST | `/api/tasks/{id}/engineering-runs/{runId}/cancel` | `POST /api/projects/{projectId}/engineering-runs/{runId}/cancel` | Ported (V5b-1) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/source-readiness` | `GET /api/projects/{projectId}/engineering-runs/{runId}/source-readiness` | Ported (V5b-1) |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/zip` | `GET /api/projects/{projectId}/engineering-runs/{runId}/zip` | Ported (V5b-1) |
| V6 | Drafts & Previews | GET | `/api/task-builds/{id}` | `GET /api/task-builds/{buildId}` | Ported (V6b; owner-host tests and EF check passed) |
| V6 | Drafts & Previews | POST | `/api/task-builds/{id}/cancel` | `POST /api/task-builds/{buildId}/cancel` | Ported (V6b; owner-host tests and EF check passed) |
| V6 | Drafts & Previews | GET | `/api/task-builds/{id}/events` | `GET /api/task-builds/{buildId}/events` | Ported (V6b; owner-host tests and EF check passed) |
| V6 | Drafts & Previews | POST | `/api/task-builds/{id}/scope-acknowledgement` | `POST /api/task-builds/{buildId}/scope-acknowledgement` | Ported (V6b; owner-host tests and EF check passed) |
| V6 | Drafts & Previews | POST | `/api/task-builds/{id}/start` | `POST /api/task-builds/{buildId}/start` | Ported (V6b; owner-host tests and EF check passed) |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/agent-contract-preview` | `GET /api/projects/{projectId}/agent-contract-preview` | Ported (V6b; owner-host tests and EF check passed) |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/agent-contract-preview/json` | `GET /api/projects/{projectId}/agent-contract-preview/json` | Ported (V6b; owner-host tests and EF check passed) |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/draft-build` | `GET /api/projects/{projectId}/draft-build` | Ported (V6a) |
| V6 | Drafts & Previews | POST | `/api/tasks/{id}/draft-build` | `POST /api/projects/{projectId}/draft-build` | Ported (V6a) |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/draft-build/architecture` | `GET /api/projects/{projectId}/architecture-readiness` | Replaced (V3; `LEGACY_UNBOUND` is now `NoDecisions`) |
| V6 | Drafts & Previews | POST | `/api/tasks/{id}/draft-build/{jobId}/cancel` | `POST /api/projects/{projectId}/draft-build/{draftId}/cancel` | Ported (V6a) |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/draft-build/{jobId}/zip` | `GET /api/projects/{projectId}/draft-build/{draftId}/zip` | Ported (V6a) |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/html` | `GET /api/projects/{projectId}/html` | Ported (V6a) |
| V6 | Drafts & Previews | POST | `/api/tasks/{id}/html` | `POST /api/projects/{projectId}/html` | Ported (V6a) |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/task-build` | `GET /api/projects/{projectId}/task-build` | Ported (V6b; owner-host tests and EF check passed) |
| V6 | Drafts & Previews | POST | `/api/tasks/{id}/task-build` | `POST /api/projects/{projectId}/task-build` | Ported (V6b; owner-host tests and EF check passed) |
| V7 | Execution: M1 runner | GET | `/api/runs/{id}` | `GET /api/runs/{runId}` | Ported (V7a-2; owner-host reports green) |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/cancel` | `POST /api/runs/{runId}/cancel` | Ported (V7a-2; owner-host reports green) |
| V7 | Execution: M1 runner | GET | `/api/runs/{id}/events` | `GET /api/runs/{runId}/events` | Ported (V7a-2; owner-host reports green) |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/execution-authorization` | `POST /api/runs/{runId}/execution-authorization` | Ported (honest unavailable; live run consumption is execution promotion per EXECUTION_PROMOTION_REQUIREMENTS.md; see V7_CLOSEOUT_DISPOSITION.md) |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/execution-cancel` | `POST /api/runs/{runId}/execution-cancel` | Ported (honest unavailable; in-flight cancellation is execution promotion per EXECUTION_PROMOTION_REQUIREMENTS.md; see V7_CLOSEOUT_DISPOSITION.md) |
| V7 | Execution: M1 runner | GET | `/api/runs/{id}/execution-plan` | `GET /api/runs/{runId}/execution-plan` | Ported (honest unavailable; live preview is execution promotion per EXECUTION_PROMOTION_REQUIREMENTS.md; see V7_CLOSEOUT_DISPOSITION.md) |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/execution-plan` | `POST /api/runs/{runId}/execution-plan` | Ported (honest unavailable; M1LinuxPreviewSource enables preview when owner-configured, else DisabledM1PreviewSource fails closed; execution promotion per EXECUTION_PROMOTION_REQUIREMENTS.md; see V7_CLOSEOUT_DISPOSITION.md) |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/execution-recover` | `POST /api/runs/{runId}/execution-recover` | Ported (honest unavailable; durable startup interruption shipped in PR #287; qualified Linux M1 cleanup adapter is execution promotion per EXECUTION_PROMOTION_REQUIREMENTS.md; see V7_CLOSEOUT_DISPOSITION.md) |
| V7 | Execution: M1 runner | GET | `/api/runs/{id}/result` | `GET /api/runs/{runId}/result` | Ported (honest unavailable; exact saved plan and explicit unavailable result shipped in PR #287; qualified result reader is execution promotion per EXECUTION_PROMOTION_REQUIREMENTS.md; see V7_CLOSEOUT_DISPOSITION.md) |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/start` | `POST /api/runs/{runId}/start` | Staged (unconditional 503 by design; lifting the StartAsync throw is execution promotion per EXECUTION_PROMOTION_REQUIREMENTS.md; see V7_CLOSEOUT_DISPOSITION.md) |
| V7 | Execution: M1 runner | POST | `/api/tasks/{id}/approvals` | `POST /api/projects/{projectId}/approvals` | Ported (V7a-2; owner-host reports green) |
| V7 | Execution: M1 runner | POST | `/api/tasks/{id}/plans` | `POST /api/projects/{projectId}/plans` | Ported (V7a-2; owner-host reports green) |
| V7 | Execution: M1 runner | GET | `/api/tasks/{id}/runs` | `GET /api/projects/{projectId}/runs` | Ported (V7a-2; owner-host reports green) |
| V7 | Execution: M1 runner | POST | `/api/tasks/{id}/runs` | `POST /api/projects/{projectId}/runs` | Ported (V7a-2; owner-host reports green) |
| V7 | Execution: verification & delivery | GET | `/api/tasks/{id}/delivery-evidence` | `GET /api/projects/{projectId}/delivery-evidence` | Staged (transactional source/lineage/plan/smoke readback shipped in PR #287 with explicit verified/executionEnabled=false; blocked on V8 behavioral review, repair closure and product acceptance; see V7_CLOSEOUT_DISPOSITION.md) |
| V7 | Execution: verification & delivery | POST | `/api/tasks/{id}/engineering-runs/{runId}/source-smoke` | `POST /api/projects/{projectId}/engineering-runs/{runId}/source-smoke` | Staged (V7c-2 consent and durable receipt store; closed start by design; runtime sandbox and independent evidence producer are execution promotion per EXECUTION_PROMOTION_REQUIREMENTS.md; see V7_CLOSEOUT_DISPOSITION.md) |
| V7 | Execution: verification & delivery | GET | `/api/tasks/{id}/engineering-runs/{runId}/source-smoke-evidence` | `GET /api/projects/{projectId}/engineering-runs/{runId}/source-smoke-evidence` | Ported (V7c-2; owner-host tests and EF consistency green) |
| V7 | Execution: verification & delivery | GET | `/api/tasks/{id}/engineering-runs/{runId}/static-web-preflight` | `GET /api/projects/{projectId}/engineering-runs/{runId}/static-web-preflight` | Ported early (V5b-1: source readiness needs the same pure inspection) |
| V7 | Execution: verification & delivery | GET | `/api/tasks/{id}/engineering-runs/{runId}/verification-scope` | `GET /api/projects/{projectId}/engineering-runs/{runId}/verification-scope` | Ported (V7b; owner-host tests green; complete lineage required) |
| V8 | Collaboration | POST | `/api/tasks/{id}/collaboration` | `POST /api/projects/{projectId}/collaboration` | Staged (merged #312: owner-only session lifecycle qualified; automatic downstream dispatch and behavioral acceptance pending) |
| V8 | Collaboration | GET | `/api/tasks/{id}/collaboration/latest` | `GET /api/projects/{projectId}/collaboration/latest` | Staged (merged #312: owner-only session lifecycle qualified; automatic downstream dispatch and behavioral acceptance pending) |
| V8 | Collaboration | GET | `/api/tasks/{id}/collaboration/preview` | `GET /api/projects/{projectId}/collaboration/preview` | Staged (merged #312: owner-only session lifecycle qualified; automatic downstream dispatch and behavioral acceptance pending) |
| V8 | Collaboration | POST | `/api/tasks/{id}/collaboration/{jobId}/cancel` | `POST /api/projects/{projectId}/collaboration/{sessionId}/cancel` | Staged (merged #312: owner-only session lifecycle qualified; automatic downstream dispatch and behavioral acceptance pending) |
| V8 | Collaboration | POST | `/api/tasks/{id}/collaboration/{jobId}/resume` | `POST /api/projects/{projectId}/collaboration/{sessionId}/resume` | Staged (merged #312: owner-only session lifecycle qualified; automatic downstream dispatch and behavioral acceptance pending) |
| V8 | Repair | GET | `/api/tasks/{id}/engineering-runs/{runId}/repair-progress` | `GET /api/projects/{projectId}/repair-proposals/{proposalId}/recovery` | Staged (Partial — proposal recovery readback exists; run-scoped lineage and full convergence acceptance pending) |
| V8 | Repair | GET | `/api/tasks/{id}/repair-cycles` |  | Not started (no equivalent full v2 lifecycle route registered) |
| V8 | Repair | POST | `/api/tasks/{id}/repair-cycles` | `POST /api/projects/{projectId}/repair-cycles` | Staged (Owner-authorized scoped repair, durable provenance and independent recheck integrated; autonomous continuation and behavioral acceptance pending) |
| V8 | Repair | GET | `/api/tasks/{id}/repair-cycles/latest` | `GET /api/projects/{projectId}/repair-cycles/latest` | Staged (Owner-authorized scoped repair, durable provenance and independent recheck integrated; autonomous continuation and behavioral acceptance pending) |
| V8 | Repair | GET | `/api/tasks/{id}/repair-cycles/{cycleId}` | `GET /api/projects/{projectId}/repair-cycles/{cycleId}` | Staged (Owner-authorized scoped repair, durable provenance and independent recheck integrated; autonomous continuation and behavioral acceptance pending) |
| V8 | Repair | POST | `/api/tasks/{id}/repair-cycles/{cycleId}/cancel` | `POST /api/projects/{projectId}/repair-cycles/{cycleId}/cancel` | Staged (Owner-authorized scoped repair, durable provenance and independent recheck integrated; autonomous continuation and behavioral acceptance pending) |
| V8 | Repair | POST | `/api/tasks/{id}/repair-cycles/{cycleId}/resume-collaboration` |  | Not started (no equivalent full v2 lifecycle route registered) |
| V8 | Repair | POST | `/api/tasks/{id}/repair-proposals` | `POST /api/projects/{projectId}/repair-proposals` | Staged (Immutable review-bound proposal and owner triage integrated; session-bound delegated TL triage branch awaiting qualification) |
| V8 | Repair | GET | `/api/tasks/{id}/repair-proposals/latest` | `GET /api/projects/{projectId}/repair-proposals/latest` | Staged (Immutable review-bound proposal and owner triage integrated; session-bound delegated TL triage branch awaiting qualification) |
| V8 | Repair | GET | `/api/tasks/{id}/repair-proposals/{proposalId}/triage` | `GET /api/projects/{projectId}/repair-proposals/{proposalId}/triage` | Staged (Immutable review-bound proposal and owner triage integrated; session-bound delegated TL triage branch awaiting qualification) |
| V8 | Repair | POST | `/api/tasks/{id}/repair-proposals/{proposalId}/triage` | `POST /api/projects/{projectId}/repair-proposals/{proposalId}/triage` | Staged (Immutable review-bound proposal and owner triage integrated; session-bound delegated TL triage branch awaiting qualification) |
| V8 | Review | GET | `/api/tasks/{id}/engineering-issues` | `GET /api/projects/{projectId}/engineering-issues` | Staged (Role-bound findings and owner dispositions integrated; source-only, full V8 acceptance pending) |
| V8 | Review | POST | `/api/tasks/{id}/engineering-issues/verify` | `POST /api/projects/{projectId}/engineering-issues/{issueId}/disposition; POST /api/projects/{projectId}/repair-cycles/{cycleId}/recheck` | Staged (Partial — independent recheck and owner disposition exist; no runtime verification claim or full behavioral parity) |
| V8 | Review | POST | `/api/tasks/{id}/lead-reviews` | `POST /api/projects/{projectId}/lead-reviews` | Staged (Durable exact-source role-bound workflow integrated; full collaboration and behavioral acceptance pending) |
| V8 | Review | GET | `/api/tasks/{id}/lead-reviews/latest` | `GET /api/projects/{projectId}/lead-reviews/latest` | Staged (Durable exact-source role-bound workflow integrated; full collaboration and behavioral acceptance pending) |
| V8 | Review | GET | `/api/tasks/{id}/lead-reviews/{reviewId}` | `GET /api/projects/{projectId}/lead-reviews/{reviewId}` | Staged (Durable exact-source role-bound workflow integrated; full collaboration and behavioral acceptance pending) |
| V8 | Review | POST | `/api/tasks/{id}/lead-reviews/{reviewId}/cancel` | `POST /api/projects/{projectId}/lead-reviews/{reviewId}/cancel` | Staged (Durable exact-source role-bound workflow integrated; full collaboration and behavioral acceptance pending) |
| V8 | Review | POST | `/api/tasks/{id}/qa-reviews` | `POST /api/projects/{projectId}/qa-reviews` | Staged (Durable exact-source role-bound workflow integrated; full collaboration and behavioral acceptance pending) |
| V8 | Review | GET | `/api/tasks/{id}/qa-reviews/latest` | `GET /api/projects/{projectId}/qa-reviews/latest` | Staged (Durable exact-source role-bound workflow integrated; full collaboration and behavioral acceptance pending) |
| V8 | Review | GET | `/api/tasks/{id}/qa-reviews/{reviewId}` | `GET /api/projects/{projectId}/qa-reviews/{reviewId}` | Staged (Durable exact-source role-bound workflow integrated; full collaboration and behavioral acceptance pending) |
| V8 | Review | POST | `/api/tasks/{id}/qa-reviews/{reviewId}/cancel` | `POST /api/projects/{projectId}/qa-reviews/{reviewId}/cancel` | Staged (Durable exact-source role-bound workflow integrated; full collaboration and behavioral acceptance pending) |

Pilot execution (`pilot_*` tables, Windows Docker job, native cleanup) and evaluation authorization have no direct HTTP routes in v1; they are reached through the execution and verification flows above and are ported in **V7**.
