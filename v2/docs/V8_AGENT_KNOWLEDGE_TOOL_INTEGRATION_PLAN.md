# Agent knowledge and tool integration — delivery plan

**Current checkpoint — 2026-12-11 (supersedes prior active-work/status notes, which remain historical):** Owner reported `AK3_ACCEPTANCE_PASS` for exact qualified head `38649ec7df3622ac9a5655b489e1c176bb2e1e76` and explicitly authorized formal closure and merge. [PR #332](https://github.com/dvdhtzr/CodingAssistant/pull/332) merged at `38d0430d619492c66472072205c7c344eeba3a98`; direct comparison reports zero differing files. Final raw report, evidence directory and numerical counts not independently inspected; retained intermittent FullProtocol capture failure remains documented. AK1–AK3 development acceptance closed. AO4 is the next active milestone, following the original Observatory plan; inventory actual operations and terminal paths, implement genuine six-role observation and provenance/role views, then one consolidated owner-local acceptance gate. No AO5 advancement before AO4 acceptance and disposition. Preserve all twenty original AET scenarios, independent reviews, G1/G2, #76/#111, D12.4 E3/F, product acceptance, authorization boundaries and execution-promotion gates. Use installed local Ollama models exclusively; production execution disabled. No generated source execution authorized.

**Explicit V10 deliverable (owner-approved 2026-12-11):** Consolidate into one active root CodingAssistant application and solution on main as part of the separately owner-authorized cutover, not AO4. Retain recoverable v1 history and both stores/credentials/evidence until qualified migration, backups, isolation, rollback and owner approval; reconcile build, test, launchers, CI, paths and docs; verify all existing regression/security/parity and cutover obligations. Do not relocate or retire source or data early; production execution remains disabled unless separately promoted.

**Current AK3 checkpoint — 2026-12-11:** Source and authored tests through `d1a1fceb8176d58201ca2da62c2c413e61b5b10c` on draft [PR #332](https://github.com/dvdhtzr/CodingAssistant/pull/332). AK3.2 source review corrections and additional negative controls, AK3.3 role-specific owner preview/confirmation and metadata readback, and AK3.4 consolidated acceptance harness are committed. No compilation, regression tests, browser tests, actual Ollama inference or acceptance have been executed at this checkpoint. Owner-local consolidated validation is the next evidence step; do not merge until the complete gate is reviewed and explicit merge authority is provided. AK1/AK2 remain closed; AO4 remains blocked. Preserve original twenty AET scenarios, G1 protected-capture consent, G2 native-tool boundary, #76/#111 and D12.4 E3/F, independent review and execution-promotion requirements. Production execution remains disabled; no source execution, cloud inference, or model download authorized. Earlier checkpoint entries below are historical.

**AK3 continuation — draft [PR #332](https://github.com/dvdhtzr/CodingAssistant/pull/332), baseline `30d900b43bca92aec9397b8c2fcb49d0f872848c`:** Owner reaffirmed methodical execution of the approved roadmap. AK3.1 source implemented but not qualified. AK3.2 active, ordered receipt preservation → owner/job admission → canonical worker/save integration; then AK3.3 unified workflow and AK3.4 single consolidated acceptance. See the AK implementation plan for exact package contracts and evidence. No intermediate owner validation, new milestone, production execution, or acceptance waiver. AK1 and AK2 closed; AO4 waits for AK3.

**Current checkpoint — 2026-12-10:** AK1 closed at PR #330 merge `ba085e1b3bf146232ea987069bbdd0aa86247965`. Owner reported `AK2_ACCEPTANCE_PASS` at exact qualified head `e6565aff2b7ea7a00ba7bb3d05660755e70efdfd` (nominated local model qwen3.5:9b), then explicitly authorized merge and formal closure; PR #331 merged at `a5d20655843c4255ddc4d55d3afde1662986b301`. Raw final report/digests/counts not supplied; owner-reported evidence, no invented independent verification. AK2 development acceptance closed for the bounded trusted local fixture and structured selection/continuation only, not arbitrary MCP or G2 expansion. AK3 active on `feature/ak3-integrated-agent-intelligence`; AO4 awaits AK3. Preserve original AET 20 scenarios, G1/G2, #76/#111, D12.4 E3/F and promotion/cutover obligations. Local Ollama exclusively; production execution disabled.


**Active delivery tracker:** [AK1–AK3 implementation and continuation plan](AK_IMPLEMENTATION_PLAN.md). Continue the first unfinished work package on feature/ak3-integrated-agent-intelligence; one consolidated acceptance gate per feature. This supersedes stale active-work notes, not original criteria.

**Historical preceding checkpoint — 2026-12-10:** Owner reports `V8_FINAL_INTEGRATION_PASS` for the V8 development foundation; main inspected at `00fa0c5b004203499e905aaaf3fb8758ab514d45` (PR #329). Raw local final report, tested SHA and counts were not supplied with this amendment; do not infer them. V8 development integration is accepted for sequencing, not generated-source runtime qualification, product acceptance, execution promotion or cutover. D12.4 E3/F and original outstanding qualification obligations remain open, not waived. Owner approved AK1 → AK2 → AK3 before AO4. See [coordinated roadmap](COORDINATED_ROADMAP.md) and [knowledge/tool plan](V8_AGENT_KNOWLEDGE_TOOL_INTEGRATION_PLAN.md).

## Approved AK1–AK3 amendment — 2026-12-10

Owner approved all three milestones after V8 development integration and before AO4. Prior delivery plan below is historical. Development branch: feature/ak1-agent-knowledge. Preserve original milestone numbering, acceptance criteria, historical evidence and consumed authorizations. No main merge or production activation is implied.

### AK1 — Agent Knowledge (RAG)
Build a practical end-to-end project knowledge flow: explicit owner-approved inert documentation/requirements ingestion, deterministic bounded chunk and source/version/hash identity, local Ollama embeddings, relevant retrieval with cited source snippets, and one existing agent (Solution Architect initially). Authenticated project-scoped ingestion, list/search, removal and usage readback. Reuse project ownership, SQLite/EF, application ports, agent pipeline, inference capacity, and metadata observation. No arbitrary filesystem scanning, global corpus, cloud embeddings or automatic model substitution. Only currently authorized sources; stale/revoked material cannot be newly injected. Retrieved text is untrusted data, not policy, consent or tool authority. Preserve no-knowledge behavior and exact task/model binding. Actual provider calls require applicable owner authorization; installed pinned embedding model only. No new vector service without demonstrated need.

**AK1_ACCEPTANCE_PASS:** owner-local format/build/backend/EF, deterministic relevance, stable citations, idempotent indexing/version replacement, cancellation, bounded results, project separation/deletion, stale-source and injection negatives, actual authorized local embedding and one actual role invocation using retrieved evidence, authenticated usable readback. Retain exact commit, model/source pins and results. Model-free controls alone do not close AK1.

### AK2 — Agent Capabilities (MCP)
Explicit owner-registered local MCP identity, discovery and bounded read-only invocation with deterministic local fixture. Reuse host native tool admission and observation patterns. Pin server/tool identity, schema, project, role, purpose and grant. No arbitrary process launch, remote endpoints, shell/filesystem/network access by default, unrestricted auto-invocation or model-visible credentials. Tool results untrusted. Default-off, per-role/project approval. Planning roles retain no-tool rule until explicit scoped architecture exception.

**AK2_ACCEPTANCE_PASS:** owner-local format/build/backend and relevant frontend/EF checks; actual protocol initialize/discover/call with approved local fixture; grants, schema drift, denied roles/projects, revocation, timeout/cancellation, malformed/oversized output, injection, audit and no execution/source side effects. Demonstrate one approved role's actual local-model tool selection and host-mediated continuation where authorized.

### AK3 — Six-role Knowledge and Tool Integration
Integrate RAG in Product Owner, Solution Architect, Technical Lead, Software Engineer, Lead Software Engineer and QA Engineer with role/purpose-specific knowledge and context budgets. Reuse specification, architecture, plan, Code Atlas and independent-review bindings. MCP only where role is explicitly permitted and qualified; denied/no-tool roles remain intentional policy outcomes. Preserve reviewer independence, exact source/plan approvals and existing native engineer scope. Provide usable configuration and provenance/activity readback via existing UI and Observatory; AO4 remains distinct complete six-role observational coverage.

**AK3_ACCEPTANCE_PASS:** one owner-local integrated scenario demonstrating six actual role invocations with authorized knowledge and inspectable citations; allowed/denied tool paths, grant/revocation and isolation, workflow readback, cancellation/restart, existing format/build/backend/EF/frontend/browser regression as applicable. No generated execution or verification promotion to make demo pass. Then AO4 under original requirements.

### Operating policy
One meaningful feature gate per milestone, combining relevant deterministic regressions with explicitly authorized real local-model evidence; no speculative qualification ladders. Preserve original AET scenarios, V7 restricted routes, #76/#111, G1 capture opt-in, G2 native admission, v1 product status, and V10 cutover. No CI invocation or main merge without applicable owner approval. Stop at real authorization boundary without inventing evidence. Prioritize usable vertical slices.


Status: development branch; no production promotion.

Baseline: 25f6f9607c8ce66d1832e76f918cbe1c8ceb5b64
(owner reported V8_D12_COMPACT_REVIEWER_BUDGET_PASS).
The accepted compact budget was 47234 estimated context tokens, not a
qualified allocation or semantic competence result.

## Reprioritization

The owner requested faster progress toward RAG and MCP for the agents.
Preserve the D12.4 investigation branch at
5dab776bbd1aae2947ed014c3381935c09c699d7. Its optional alias transport
failed the format stage and is not included here. No alias validation,
additional prompt optimization or comparative reviewer experiment is a
prerequisite for developing knowledge and tool integrations.

D12.4E3 owner dispatch and F actual comparative model qualification
remain open, not passed or waived. All historical receipts, consumed
authorizations and original classifications remain unchanged. Production
execution stays disabled. Do not authorize generated application
execution, repair, model substitution, paid inference or new actual
inference through this decision. Any real-model or execution admission
continues to require its existing explicit authorization.

This is a successor development branch from the validated compact
baseline, not a merge to main. Review accumulated integration changes
and outstanding promotion gates separately before main merge.

## Delivery order

1. Inspect existing retrieval, source indexing, agent context composition,
   tool registration, permission and telemetry infrastructure. Reuse
   existing abstractions rather than create parallel frameworks.
2. RAG vertical slice: project-scoped ingestion of approved repository
   documentation and requirements; deterministic chunk/source/version
   identity; local Ollama embeddings behind the existing inference and
   authorization boundaries; bounded retrieval and cited context for one
   agent. Use deterministic fake embeddings in automated tests. No actual
   embedding calls without the applicable owner authorization.
3. MCP vertical slice: explicit local server registration, read-only
   capability discovery, project/role-scoped tool grants, bounded results
   and audited invocation through host-owned adapters. Begin with a
   deterministic fixture server; no arbitrary process launch or remote
   endpoint by default. Treat retrieved/tool text as untrusted data.
4. Integrate the two capabilities into one existing agent flow, then
   expand role-by-role based on practical usefulness. Surface provenance
   and tool activity in the existing Observatory when appropriate.

## Acceptance policy

Use narrow unit/integration controls for new behavior, relevant existing
regressions and a single owner-local build/validation gate per coherent
vertical slice. Preserve security boundaries and test project isolation,
denied grants, prompt injection containment, cancellation and provenance.
Do not add standalone qualification ladders for speculative optimizations.
Keep incomplete work and empirical performance uncertainty explicit.
No CI or main merge is authorized by this plan alone.

## AK1 implementation checkpoint — 2026-12-10

Added deterministic inert text chunk projection and bounded cosine retrieval in Domain/Knowledge, using the existing ProjectId, HexId and Sha256Hex primitives. Exact UTF-16 offsets and source/chunk hashes are retained; invalid UTF-16, foreign project, duplicate or mixed source versions, mismatched model digest, invalid vectors and budget overflow are rejected or bounded. Domain tests cover positive and negative controls. These are pure functions, not authority: the caller must supply current approved chunks and a pinned embedding identity. No persistence, provider call, API, agent injection or end-to-end acceptance yet. No existing behavior modified. Next: implement project-scoped current-source approval/persistence and local embedding adapter through existing inference capacity and admission; then owner API/UI and actual Solution Architect path. Reuse existing AgentCall/AgentContextManifest and keep retrieved text outside system policy. Local build/format/tests not yet run; AK1 remains open.

Added internal Ollama embedding adapter using fixed IPv4 loopback /api/embed, no redirects/proxy/cookies, explicit no truncation, bounded response/input, exact response-model check, finite vector validation, response digest, existing InferenceGate capacity and durable lease, model digest checks before/after, and a required host-current approval callback. The adapter is deliberately not registered or invoked by the application until the project knowledge store and authorization are implemented. Transport controls use the existing in-memory HTTP recording handler; no local Ollama requests made here. The existing lease role is Solution Architect and reference prefix knowledge: isolates metadata from source-producing work; provenance remains distinct from source-write or execution authority. Next integrate persistent owner-scoped knowledge records, current authorization and the agent path. No AK1 acceptance marker yet.

## Owner-approved knowledge acquisition and curation — 2026-12-10

Extend the existing AK roadmap, without reopening AK1 or replacing its accepted gate. AK2 remains MCP capabilities first; AK3 includes incremental knowledge acquisition and curation integrated with role-specific retrieval. Authoritative technical documentation (official versioned references, explicitly approved import, license/source provenance and freshness), project-specific knowledge (approved requirements, architecture decisions, repository documentation and exact revisions), and evidence-backed institutional learning (reviewed findings, observed outcomes, reproducible evidence and limitations) must be separately identifiable. Use existing immutable project-scoped source/version/hash approvals, revocation and index receipts. No silent global sharing, uncontrolled crawler, automatic external access, unreviewed memory promotion or tool escalation. Proposals are inert until owner approval; stale/superseded material cannot be retrieved as current authority. Preserve contradictory evidence and distinguish observation, hypothesis and accepted decision. Role/purpose selection and least-privilege retrieval apply to all six roles; preserve independent review and canonical artifact precedence. Add positive/negative controls for provenance, stale/revoked sources, isolation, role-specific retrieval and unsupported learning promotion to the existing AK3 gate, not a separate qualification ladder. External acquisition requires separately permitted bounded acquisition path; local Ollama exclusively for embeddings/inference. No production execution.
