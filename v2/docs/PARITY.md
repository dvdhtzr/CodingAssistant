# v1 → v2 parity inventory

Every HTTP endpoint in v1 (`src/CodingAssistant.Api/Hosting/ApiHost.cs` at `a42ea0b`), grouped by the v2 module and porting slice that owns it. Owner decision (2026-12-02): **port everything**, so every row must reach `Ported` (or `Replaced` with the replacing v2 route named) before cutover. v2 routes may be redesigned; the v2 column records the new route.

Total: 124 endpoints. Unmapped: 0.

| Slice | Module | Method | v1 route | v2 route | Status |
|---|---|---|---|---|---|
| V0 | Host | POST | `/api/local-session` | `/api/local-session` | Ported |
| V0 | Host | HUB | `/api/progress` | `/api/activity-hub` + `GET /api/projects/{projectId}/activity` | Replaced (one project activity stream with sequence replay) |
| V0 | Host | GET | `/api/status` | `/api/status` | Ported (payload redesigned: product, generation, localOnly, executionEnabled) |
| V0 | Host | GET | `/api/studio/http-activity` |  | Not started (moved to V1 with the Activity module) |
| V0 | Host | GET | `/healthz` | `/healthz` | Ported |
| V1 | Inference | GET | `/api/inference-capacity` |  | Not started |
| V1 | Inference | GET | `/api/models` |  | Not started |
| V1 | Inference | GET | `/api/tasks/{id}/agent-models` |  | Not started |
| V1 | Inference | POST | `/api/tasks/{id}/agent-models/{role}` |  | Not started |
| V1 | Inference | GET | `/api/tasks/{id}/inference-leases` |  | Not started |
| V1 | Projects & Activity | GET | `/api/tasks` |  | Not started |
| V1 | Projects & Activity | POST | `/api/tasks` |  | Not started |
| V1 | Projects & Activity | DELETE | `/api/tasks/{id}` |  | Not started |
| V1 | Projects & Activity | GET | `/api/tasks/{id}` |  | Not started |
| V1 | Projects & Activity | GET | `/api/tasks/{id}/agent-communications` |  | Not started |
| V1 | Projects & Activity | GET | `/api/tasks/{id}/agent-handoffs` |  | Not started |
| V1 | Projects & Activity | GET | `/api/tasks/{id}/engineering-activity` |  | Not started |
| V1 | Projects & Activity | GET | `/api/tasks/{id}/engineering-messages` |  | Not started |
| V2 | Discovery & Skills | GET | `/api/agents/roster` |  | Not started |
| V2 | Discovery & Skills | GET | `/api/agents/skills` |  | Not started |
| V2 | Discovery & Skills | GET | `/api/tasks/{id}/interview` |  | Not started |
| V2 | Discovery & Skills | POST | `/api/tasks/{id}/interview/approve` |  | Not started |
| V2 | Discovery & Skills | POST | `/api/tasks/{id}/interview/specification` |  | Not started |
| V2 | Discovery & Skills | POST | `/api/tasks/{id}/interview/turn` |  | Not started |
| V2 | Discovery & Skills | GET | `/api/tasks/{id}/skill-reviews` |  | Not started |
| V2 | Discovery & Skills | POST | `/api/tasks/{id}/skill-reviews/{name}` |  | Not started |
| V2 | Discovery & Skills | GET | `/api/tasks/{id}/skill-uses` |  | Not started |
| V3 | Architecture & Planning | GET | `/api/runtime-profiles` |  | Not started |
| V3 | Architecture & Planning | GET | `/api/runtime-profiles/{id}` |  | Not started |
| V3 | Architecture & Planning | GET | `/api/tasks/{id}/adaptive-work-plan` |  | Not started |
| V3 | Architecture & Planning | GET | `/api/tasks/{id}/architecture-decisions` |  | Not started |
| V3 | Architecture & Planning | POST | `/api/tasks/{id}/architecture-decisions` |  | Not started |
| V3 | Architecture & Planning | POST | `/api/tasks/{id}/architecture-decisions/recommend` |  | Not started |
| V3 | Architecture & Planning | GET | `/api/tasks/{id}/architecture-decisions/{topic}/history` |  | Not started |
| V3 | Architecture & Planning | POST | `/api/tasks/{id}/architecture-decisions/{topic}/review` |  | Not started |
| V3 | Architecture & Planning | GET | `/api/tasks/{id}/implementation-plan` |  | Not started |
| V3 | Architecture & Planning | POST | `/api/tasks/{id}/implementation-plan/approve` |  | Not started |
| V3 | Architecture & Planning | POST | `/api/tasks/{id}/implementation-plan/generate` |  | Not started |
| V4 | Delegation | GET | `/api/tasks/{id}/engineering-delegation` |  | Not started |
| V4 | Delegation | POST | `/api/tasks/{id}/engineering-delegation/approve` |  | Not started |
| V4 | Delegation | GET | `/api/tasks/{id}/engineering-delegation/history` |  | Not started |
| V4 | Delegation | POST | `/api/tasks/{id}/engineering-delegation/propose` |  | Not started |
| V4 | Delegation | POST | `/api/tasks/{id}/engineering-delegation/revoke` |  | Not started |
| V4 | Delegation | GET | `/api/tasks/{id}/upfront-team-authorization` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/atlas-imports` |  | Not started |
| V5 | Engineering & Code Atlas | POST | `/api/tasks/{id}/atlas-imports` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/atlas-imports/drift` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/atlas-imports/{importId}` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/atlas-imports/{importId}/file` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/atlas-imports/{importId}/path` |  | Not started |
| V5 | Engineering & Code Atlas | POST | `/api/tasks/{id}/engineering-runs` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/latest` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas-events` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas/drift` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas/evidence` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas/path` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas/replay` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/atlas/replay/{sequence:int}` |  | Not started |
| V5 | Engineering & Code Atlas | POST | `/api/tasks/{id}/engineering-runs/{runId}/cancel` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/source-readiness` |  | Not started |
| V5 | Engineering & Code Atlas | GET | `/api/tasks/{id}/engineering-runs/{runId}/zip` |  | Not started |
| V6 | Drafts & Previews | GET | `/api/task-builds/{id}` |  | Not started |
| V6 | Drafts & Previews | POST | `/api/task-builds/{id}/cancel` |  | Not started |
| V6 | Drafts & Previews | GET | `/api/task-builds/{id}/events` |  | Not started |
| V6 | Drafts & Previews | POST | `/api/task-builds/{id}/scope-acknowledgement` |  | Not started |
| V6 | Drafts & Previews | POST | `/api/task-builds/{id}/start` |  | Not started |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/agent-contract-preview` |  | Not started |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/agent-contract-preview/json` |  | Not started |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/draft-build` |  | Not started |
| V6 | Drafts & Previews | POST | `/api/tasks/{id}/draft-build` |  | Not started |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/draft-build/architecture` |  | Not started |
| V6 | Drafts & Previews | POST | `/api/tasks/{id}/draft-build/{jobId}/cancel` |  | Not started |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/draft-build/{jobId}/zip` |  | Not started |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/html` |  | Not started |
| V6 | Drafts & Previews | POST | `/api/tasks/{id}/html` |  | Not started |
| V6 | Drafts & Previews | GET | `/api/tasks/{id}/task-build` |  | Not started |
| V6 | Drafts & Previews | POST | `/api/tasks/{id}/task-build` |  | Not started |
| V7 | Execution: M1 runner | GET | `/api/runs/{id}` |  | Not started |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/cancel` |  | Not started |
| V7 | Execution: M1 runner | GET | `/api/runs/{id}/events` |  | Not started |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/execution-authorization` |  | Not started |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/execution-cancel` |  | Not started |
| V7 | Execution: M1 runner | GET | `/api/runs/{id}/execution-plan` |  | Not started |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/execution-plan` |  | Not started |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/execution-recover` |  | Not started |
| V7 | Execution: M1 runner | GET | `/api/runs/{id}/result` |  | Not started |
| V7 | Execution: M1 runner | POST | `/api/runs/{id}/start` |  | Not started |
| V7 | Execution: M1 runner | POST | `/api/tasks/{id}/approvals` |  | Not started |
| V7 | Execution: M1 runner | POST | `/api/tasks/{id}/plans` |  | Not started |
| V7 | Execution: M1 runner | GET | `/api/tasks/{id}/runs` |  | Not started |
| V7 | Execution: M1 runner | POST | `/api/tasks/{id}/runs` |  | Not started |
| V7 | Execution: verification & delivery | GET | `/api/tasks/{id}/delivery-evidence` |  | Not started |
| V7 | Execution: verification & delivery | POST | `/api/tasks/{id}/engineering-runs/{runId}/source-smoke` |  | Not started |
| V7 | Execution: verification & delivery | GET | `/api/tasks/{id}/engineering-runs/{runId}/source-smoke-evidence` |  | Not started |
| V7 | Execution: verification & delivery | GET | `/api/tasks/{id}/engineering-runs/{runId}/static-web-preflight` |  | Not started |
| V7 | Execution: verification & delivery | GET | `/api/tasks/{id}/engineering-runs/{runId}/verification-scope` |  | Not started |
| V8 | Collaboration | POST | `/api/tasks/{id}/collaboration` |  | Not started |
| V8 | Collaboration | GET | `/api/tasks/{id}/collaboration/latest` |  | Not started |
| V8 | Collaboration | GET | `/api/tasks/{id}/collaboration/preview` |  | Not started |
| V8 | Collaboration | POST | `/api/tasks/{id}/collaboration/{jobId}/cancel` |  | Not started |
| V8 | Collaboration | POST | `/api/tasks/{id}/collaboration/{jobId}/resume` |  | Not started |
| V8 | Repair | GET | `/api/tasks/{id}/engineering-runs/{runId}/repair-progress` |  | Not started |
| V8 | Repair | GET | `/api/tasks/{id}/repair-cycles` |  | Not started |
| V8 | Repair | POST | `/api/tasks/{id}/repair-cycles` |  | Not started |
| V8 | Repair | GET | `/api/tasks/{id}/repair-cycles/latest` |  | Not started |
| V8 | Repair | GET | `/api/tasks/{id}/repair-cycles/{cycleId}` |  | Not started |
| V8 | Repair | POST | `/api/tasks/{id}/repair-cycles/{cycleId}/cancel` |  | Not started |
| V8 | Repair | POST | `/api/tasks/{id}/repair-cycles/{cycleId}/resume-collaboration` |  | Not started |
| V8 | Repair | POST | `/api/tasks/{id}/repair-proposals` |  | Not started |
| V8 | Repair | GET | `/api/tasks/{id}/repair-proposals/latest` |  | Not started |
| V8 | Repair | GET | `/api/tasks/{id}/repair-proposals/{proposalId}/triage` |  | Not started |
| V8 | Repair | POST | `/api/tasks/{id}/repair-proposals/{proposalId}/triage` |  | Not started |
| V8 | Review | GET | `/api/tasks/{id}/engineering-issues` |  | Not started |
| V8 | Review | POST | `/api/tasks/{id}/engineering-issues/verify` |  | Not started |
| V8 | Review | POST | `/api/tasks/{id}/lead-reviews` |  | Not started |
| V8 | Review | GET | `/api/tasks/{id}/lead-reviews/latest` |  | Not started |
| V8 | Review | GET | `/api/tasks/{id}/lead-reviews/{reviewId}` |  | Not started |
| V8 | Review | POST | `/api/tasks/{id}/lead-reviews/{reviewId}/cancel` |  | Not started |
| V8 | Review | POST | `/api/tasks/{id}/qa-reviews` |  | Not started |
| V8 | Review | GET | `/api/tasks/{id}/qa-reviews/latest` |  | Not started |
| V8 | Review | GET | `/api/tasks/{id}/qa-reviews/{reviewId}` |  | Not started |
| V8 | Review | POST | `/api/tasks/{id}/qa-reviews/{reviewId}/cancel` |  | Not started |

Pilot execution (`pilot_*` tables, Windows Docker job, native cleanup) and evaluation authorization have no direct HTTP routes in v1; they are reached through the execution and verification flows above and are ported in **V7**.
