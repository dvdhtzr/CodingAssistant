# AK1–AK3 implementation and continuation plan

Owner-approved 2026-12-10. Companion to [coordinated roadmap](COORDINATED_ROADMAP.md) and [approved knowledge/tool amendment](V8_AGENT_KNOWLEDGE_TOOL_INTEGRATION_PLAN.md). This document is the living delivery tracker, not a replacement for original milestones or their exit criteria.

## Current baseline

- Main: 00fa0c5b004203499e905aaaf3fb8758ab514d45 (#329). V8_FINAL_INTEGRATION_PASS owner-reported for development foundation; raw report/tested SHA and counts not supplied. Outstanding V8 runtime/product and original execution qualifications remain open.
- Branch: feature/ak1-agent-knowledge; [draft PR #330](https://github.com/dvdhtzr/CodingAssistant/pull/330).
- At ffb5657083f02b4836e8ceef61c6b7bc961192d6: roadmap reconciled; deterministic chunks/ranking and internal local embedding transport with existing inference lease boundary implemented, tests written but not run. No feature activated.
- Active: AK1. AK2, AK3 and AO4 wait on predecessors. No speculative sub-milestone qualification ladder.

## Methodical delivery

Status meanings: **implemented** = source committed, not necessarily compiled; **accepted** = named feature gate with reviewed evidence; **pending** = not yet delivered. Work packages are implementation order, not additional milestone or owner-approval gates.

| Package | Deliverable | State / next action |
|---|---|---|
| AK1.1 | Bounded source projection, exact provenance, cosine ranking and local embedding wire | Implemented, untested |
| AK1.2 | Durable owner-approved, project-scoped source versions, current authority, index receipts and revocation | Source approval, store, index receipts, publication and additive migration implemented; local verification pending |
| AK1.3 | Index/search application workflow using existing inference capacity, strict model pins, cancellation and atomic publication | Index and explicitly selected current-index retrieval implemented; local verification pending |
| AK1.4 | Authenticated source registration/list/revoke/index/search UI/API and readable citations | API and owner workspace implemented; browser/host controls written |
| AK1.5 | Solution Architect uses explicitly selected knowledge in existing recommendation flow; verify exact source and query bindings, independent metadata readback | Backend and workspace implemented; model-free and actual acceptance controls written |
| AK1.6 | One consolidated AK1 feature acceptance run | Runner implemented; owner-local validation required |
| AK2.1 | Inventory existing native tool contracts; define local server identity/transport and allowed read-only capabilities | Pending AK1 |
| AK2.2 | MCP initialize/list/call against explicit owner-registered local fixture, schema validation and bounded result | Pending |
| AK2.3 | Host-owned project/role/purpose grant, revocation and audited invocation, approved role integration; usable management UI | Pending |
| AK2.4 | One consolidated AK2 feature acceptance run | Pending |
| AK3.1 | Role/purpose knowledge matrix and evidence-preserving prompt composition for PO/SA/TL | Pending AK2 |
| AK3.2 | SE/Lead/QA integration; independence and lineage constraints, qualified tools where allowed | Pending |
| AK3.3 | Unified configuration, provenance/activity and six-role integrated workflow | Pending |
| AK3.4 | One consolidated AK3 feature acceptance run | Pending |
| AO4 | Original complete six-role observational coverage | Pending AK3; no scope change |

## AK1 technical design

Use existing Domain → Application ports → Infrastructure/Agents → Host layering; EF Core/SQLite, existing authenticated API, React frontend, InferenceGate and project/role models. No new service, external vector store, filesystem crawler, paid/cloud inference or automatic model pull. Start with owner-pasted text/Markdown (not arbitrary file reads). Initial bounded source and retrieval limits are conservative implementation defaults, configurable only by a later evidence-based decision. Current approved versions only; history must not become searchable by accident.

### AK1.2–3: source and index

- Separate preview from approval. Exact SHA-256 binding includes project, logical source ID, version, prior revision/hash, title/content hash, purpose, model name/digest and schema version. Only explicit owner confirmation activates a version. Revoke/supersede by exact current identity; a revoked or superseded version cannot be revived through stale index or retry. Keep source history private; project deletion cascades. No raw source or vectors in operational logs.
- Persist source versions and an explicit index state. Deterministic chunks reconstructed from immutable source. Each vector must be tied to source/chunk hash and an accepted embedding lease; don't treat embeddings as approval or evidence of functional correctness. Atomic publication only after all chunks and current authorization revalidated. Index failure/cancel leaves no partially searchable version. Fresh embedding requires explicit authorized operation; no automatic replay after restart. Bound project corpus and vector dimensions; reject rather than silently truncate. First role is Solution Architect only.
- Use local catalog for installed model digest; call fixed 127.0.0.1:11434/api/embed through existing inference gate. The adapter currently is internal/unregistered. Add an application port before wiring it. Prefer separate embedding receipt identity with a knowledge-specific reference; never confuse with source-writing or review lease. Check authority before/after provider, check current corpus at publication and retrieval, verify no cross-project read.
- Query ranking only across exact currently approved/published versions under a single model pin. No indexing/retrieval while permission missing. Bounded query/response size; return source ID, revision, hash, offset, excerpt and score. Use deterministic ties and stable citations. Handle absence explicitly (no fabricated citations or hidden provider fallback).

### AK1.4–5: usable flow

- Authenticated owner API and UI for preview/approve/list, index, search, revoke and inspect source provenance. Respect current 16 KiB Kestrel global request cap: choose a narrowly bounded endpoint or explicit smaller text limit; don't globally raise it. Do not log text, vectors or prompts. Never fetch URLs or execute embedded content.
- Existing PlanningService recommendation path is the first consumer. Explicit per-recommendation knowledge selection and current source/model pins; retrieve before acquiring the chat lease (avoid nesting scheduler leases), pass evidence as separate bounded user data, not system policy. Preserve existing no-knowledge behavior. Do not change approved spec or architecture. Enforce tool-free planning; ensure injection text cannot grant tools or execution. Recheck selected source/approval and task freshness before transmission and before committing recommendation; bind source identities and exact usage metadata to the result. Raw protected capture still requires G1 consent; only metadata outside it.
- Check existing Ollama chat max-message/total limits; architecture currently joins objective/specification, so bound or split input without altering approved specification. Never discard required input merely to fit retrieval.

### AK1.6: consolidated feature gate

Create a single owner Windows runner (proposed v2/Test-AK1Acceptance.ps1) with exact repository/origin/branch/commit/clean tree checks; stop on failure. Format, build, full relevant backend regression, EF migration consistency and applicable locked frontend tests/browser. Use deterministic embedding and agent fixtures for positive, malformed, denied, cancellation, stale, cross-project and lifecycle controls. Then actual explicitly authorized installed Ollama embeddings plus real SA recommendation against benign fixture whose relevant evidence is distinguishable from a distractor; inspect genuine cited usage and actual provider identity. Negative confirms revoked/foreign source cannot reach prompt. Record report and owner-reported marker with exact commit; no model-free substitution for real evidence. Do not run generated code. No intermediate mandatory validation scripts for each package. Generate EF migration/snapshot with pinned tool on owner host if unavailable here; include migration in qualified branch before acceptance.

## AK2 / AK3 constraints

AK2 uses host-owned local MCP protocol adapters only; first transport and server pinned explicitly. No unrestricted filesystem/shell/process/network tool, remote endpoint or tool-server credentials. Deny by default, recheck schema and grant at discovery/admission/call/result, never trust tool text as instruction. Preserve no-tools planning roles unless owner approves scoped exception; G2 approval remains limited to existing qualified SE Atlas mode. Actual protocol fixture + model usage and negative controls in AK2_ACCEPTANCE_PASS.

AK3 role matrix: PO uses requirements/domain reference; SA constraints/architecture; TL approved spec/architecture/plan knowledge; SE exact assigned task/source context; Lead independent source/standards; QA independent criteria/evidence. Role-specific grant and model digest. Do not allow knowledge to replace canonical approved artifacts, influence independent acceptance as authority, or silently expand path/budget scope. Six actual role calls with traceable provenance, allowed and denied tools, durable workflow readback and existing regressions in AK3_ACCEPTANCE_PASS. AO4 retains all original requirements.

## Handoff protocol

At substantive commits update this file: exact commit (or preceding implementation commit), packages, actual test result or explicitly untested, blockers and next action. Future sessions read AGENTS.md, canonical security/roadmap/architecture and this file; inspect branch/main and draft PR #330, avoid overwriting unpushed work, continue first unfinished package. Do not reopen completed history or invent owner approval. Owner-local validation/authorization only when genuinely required. No main merge until explicit approval; production execution disabled; v1 remains product until V10.

## AK1.2 implementation checkpoint

Plan and handoff committed at 6c49a7cc2671f629211d5ae5d3d8079abc96f374. Added exact versioned source approval and revocation domain contract, private immutable source version records, EF project-scoped persistence with composite key, one current row, revision concurrency, project cascade and bounded history/corpus, metadata-only list and current-source revalidation. Initial source content capped at 8,192 UTF-8 bytes; HTTP limit remains unchanged. Domain controls written. No public endpoint, indexing or agent injection yet. EF migration/snapshot still pending; this draft branch is not runnable on migrated DB until generated migration is added. Next: index persistence with accepted lease verification, atomic publication and EF migration; then application workflow, API/UI, SA integration and consolidated acceptance. No tests run; no actual provider call or execution. Existing approval history and production gates untouched.

## AK1.2–3 index publication checkpoint

Source approval/persistence commit e91157f739ef19aa041118a9b76c827fe9319cc5. Added write-once index claim bound to exact source approval, request ID and pinned embedding model, complete ordered chunk projection with canonical vector digests, existing accepted lease verification and atomic publication. Failed or interrupted attempt is terminal for that approved version; explicit fresh source version is needed to retry, never replay the consumed request. Supersession/revocation interrupts outstanding claim. Registered application embedding port, index store/service and startup recovery through existing composition. No public endpoints or automatic inference. Knowledge-specific lease response digest is canonical persisted vector hash, distinct from chat response hash. EF schema/migration still pending, no build/tests run. Next: durable index readback + explicitly authorized retrieval, store/host tests, owner API/UI, actual SA path, migration and consolidated AK1 acceptance. Source approval/revocation metadata can be returned safely; vector data never in operational logs. Existing safety gates unchanged.

## AK1 schema and regression checkpoint

Index publication commit 3e40e359d89d25f5e3accf82dca6e96b1e49af68. Added additive migration AK1KnowledgeSources and corresponding model snapshot/designer, derived from the repository's existing EF Core 10.0.15 conventions (not generated by SDK here); strict owner-local has-pending-model-changes is mandatory. Added model-free persistence regression cases for exact idempotency, version supersession, project isolation, revocation, missing/partial receipts, atomic complete publication and consumed claim refusal; existing all-project-table cascade fixture now populates knowledge_sources. Publication additionally verifies the matching durable host acceptance activity event. No tests executed here; no local .NET SDK. No actual model use, no agent injection, no public API. Next: implement bounded current-index query/retrieval service, metadata readback, owner-facing API/UI and Solution Architect integration before one consolidated AK1 acceptance. Do not call the feature accepted or merge until qualified.

## AK1.3 retrieval checkpoint

Baseline feb67f7465b59ee20a1c96fd98dd36a8af208ac8. Implemented exact selected-source query preview/confirmation; pinned single-model local query embedding via existing capacity/lease path; project-scoped transactional current index and accepted receipt reconstruction before/after inference; bounded ranking and full source/version/index/chunk citation readback. Explicit read-only search may be repeated by owner request; each invocation uses a new host-generated query lease, no automatic retry. Source list includes index state/hash, never content or vectors. Search itself is not authority to invoke another agent. No UI/API yet; next owner API and SA integration. No compilation or model calls.

## AK1.4 API checkpoint

Retrieval commit 733a5a83883e368db92a439c82dc13c36ee2d7c9. Added authenticated project knowledge API: source preview/approve/list/revoke, index preview/start and search preview/results. Source model pins are observed from the installed catalog; no pull or fallback. API availability opt-in via CodingAssistant:KnowledgeEnabled (default false); exact confirmations remain mandatory. No changes to global HTTP request limit, browser session policy or execution gates. Next UI and architect path. No build/tests or actual model requests here.

## AK1.5 architect backend checkpoint

API baseline 285d5a774fa6f9b63883c0ea77346edb9911d140. Added opt-in knowledge-assisted recommendation through the existing Solution Architect policy/parser, receipt-bound local invoker, current approved specification/revision and canonical planning proposal store. Preview binds exact project, objective, specification, topic, revision, selected index/query and installed architect digest. Retrieval happens before chat lease; excerpts are separate user data, no tools. Commit transaction reconstructs current source versions, index receipts, cited chunk text and both provider leases; metadata-only events link citations and context to saved proposal. Normal non-knowledge path unchanged; no simultaneous skill injection in this first explicit RAG path. This records context supplied, not proof the model correctly used it. UI and acceptance coverage next. No test execution or real model calls here.

## AK1.4–5 workspace checkpoint

Architect backend commit 25bbba061d90c85495032e8b48d803459b38b92f. Added built React knowledge workspace at /observatory?workspace=knowledge#knowledge using existing session bootstrap. Source preview/approve/replace, current index state, explicit index/revoke, selected-source search and architect preview/submit, rendered citations and exact saved proposal provenance readback; no mutation retry. Project switch discards prior view and aborts outstanding browser request; cancellation does not claim remote rollback. Source body bounded by existing global limit. Feature remains opt-in through KnowledgeEnabled and existing Observatory shell. Next: test fixtures and consolidated owner acceptance runner; no build/test/model execution yet.

## AK1 end-to-end backend fixture checkpoint

Workspace commit 87f2266a2277ff3968f602351a4dd25c29b381b6. Added real Host/SQLite/API model-free end-to-end fixture using production embedding adapter with deterministic HTTP stand-in and actual receipt-bound architect adapter with scripted local chat stand-in; tests exact confirmation, disabled/unauthenticated paths, ranking, project separation, hostile input in user data only, revocation, durable citation metadata and execution disabled. Actual opt-in test uses real local Ollama catalog, embedding and architect transport with pinned owner-supplied model digests/server version, independently authored planning fixture, distinct relevant/distractor sources and strict SQLite/WAL/K1 rationale control. No actual provider calls or test runs here. Citation aliases K1–K8 are invocation-local; immutable source/version/index/offset/hash mapping in proposal provenance. Next browser fixture and consolidated owner runner; preserve original no-tools architect contract.

## AK1 owner-local acceptance checkpoint

Backend fixture commit eef23d4788dff39e7d1ecb5f01748fd8c9acd92b. Added built browser fixture, index restart negative and consolidated v2/Test-AK1Acceptance.ps1. It guards repository/origin/branch/exact commit/clean tree, refuses inherited CA_ opt-ins, runs format/build/full backend/EF and locked frontend install/unit/build/browser, then (only with explicit -AuthorizeActualLocalInference) observes exact local Ollama model digests/server version and runs the single actual AK1 fixture. Defaults nominate installed nomic-embed-text:v1.5 and qwen3.5:9b; no pulls/substitution. No generated source or runtime execution. A missing actual report or failed strict semantic/ranking check prevents AK1_ACCEPTANCE_PASS. Model-free only never closes AK1. Raw fixture content and vectors stay private; output evidence is metadata. No local .NET SDK in this environment; none of these tests or actual calls were executed. Hand-authored EF migration must be verified. Next owner-local validation; address real defects without weakening criteria, then review and explicit main merge. AK2 waits.

## Final pre-validation review

Acceptance harness commit 5f7c4bc9930eb4599472e104f63d529a5f136edf. Added cancellation-in-flight model-free control and included all enabled knowledge routes in the existing endpoint authentication sweep. Fixed PowerShell pin lookup to avoid automatic $Matches variable collision. Source-level checks only; no build or local runtime evidence. Owner next runs exact current branch/commit using Test-AK1Acceptance.ps1 with explicit -AuthorizeActualLocalInference for the benign actual fixture. No AK2 until accepted.

## Owner checkout and runner repair (2026-12-10)

Owner reported PowerShell parser failure at 9f607bc684e1b862b8ea561cfdedce4da08b5787 before any acceptance stage ran. The Pin function was truncated at a regex end anchor and the remainder of the runner duplicated. Reconstructed the runner from 5f7c4bc9930eb4599472e104f63d529a5f136edf, retaining the intended pin-variable and HTTP client corrections, checked single stage sequence and ASCII text. Owner consolidated to C:\Users\dvdht\source\repos\CodingAssistant; the retired CodingAssistant-Observatory path is not required. Guard now verifies the consolidated checkout and actual Git root as well as origin, branch, exact remote commit and clean tree. Windows parser and acceptance must still be run locally; no criteria or safeguards changed. No pass claimed.

## AK1 owner actual-model semantic failure (2026-12-10)

Owner run df49b24c470e5729bf111e76c90d95d6696668fa reached actual-local-ak1 after format, build, backend, EF and frontend stages passed. One real test failed (WAL absent from rationale; SQLite assertion passed). Standalone real retrieval matched exact expected source and text; actual recommendation was proposed, but later semantic and provenance/revocation controls were not completed. Root cause not isolated to a model: fixture used generic Test objective and dummy specification; retrieval query was not included in architect messages. Corrected with meaningful independently authored offline-notes specification and objective (without answer facts), bound query as separate untrusted user data, stronger general evidence-based rationale policy, model-free message controls and fixture-only semantic diagnostic written before unchanged semantic assertions after provenance/revocation checks. Diagnostic is not acceptance; no production prompt logging, no policy/permission or execution expansion, no model substitution, no acceptance waiver. Retest same installed models with consolidated gate. Corpus acquisition/curation is a proposed future roadmap refinement, not approved scope change.
