# Agent Observatory — implementation plan

**Status:** owner-directed product scope, implementation pending explicit authorization. Documentation only.
**Date:** 2026-12-04.
**Baseline inspected:** main at `27e5600ea6bb36950d15d64106dd06b666031f89`.
**Plan authority:** this is the single Observatory scope, milestone sequence, and completion ledger. It does not supersede the approved V2 completion sequence, existing AET architecture, security policies, or execution gates. If they conflict, stop and obtain the owner's decision.
**Active Observatory milestone:** none; AO1 is next after integration/start authorization.
**Owner:** CodingAssistant project owner.

## 1. Purpose and product boundaries

Build an independent, full-viewport, developer-grade agentic AI observability workstation for the real six-agent CodingAssistant team. The owner should be able to watch actual agents working without watching the console, then drill into model requests, context, tool calls, corrections, host decisions, handoffs and source implementation. The educational goal is transferable understanding of agentic architecture, including concepts encountered in Claude Certified Architect study; the product is not an exam training application.

The approved design is Option D: Mission Control (Live), Agent Debugger, and Workflow Explorer in one workspace, not three applications. The workspace is read-only with respect to engineering execution. It permits observation preferences, authorized diagnostic capture, history search, investigation, comparison and export; it never starts, stops, pauses, steps, replays, approves, modifies or reruns engineering operations. Pausing the feed pauses presentation only.

### Discovery decisions (all twelve)

| ID | Owner decision | Binding scope |
|---|---|---|
| D01 | B — Interactive investigation | Observe live; freeze display, explore history, compare, investigate without affecting agent execution. |
| D02 | D — Developer-level inspection | Instructions, context, actual provider protocol, settings, metrics, tool input/output, validation and corresponding C# files, types and methods. Progressive disclosure; approved content handling. |
| D03 | D — Persistent history with comparison and export | Searchable project-scoped history across restarts, retention/storage limits, side-by-side comparisons and explicitly authorized exports. |
| D04 | B — Gradual native tool adoption | Start with Software Engineer and narrowly scoped read-only Code Atlas tools. Other roles only after explicit qualification and owner decision; not a mandatory rollout. |
| D05 | C — Live streaming response | Actual response chunks, elapsed time, measured available usage/rate; incomplete output marked unvalidated. No comprehensive GPU/system diagnostics suite. |
| D06 | D — All three selectable | Timeline, flow and sequence diagrams of the same invocation. Preserve selection and causal identity. |
| D07 | C — Configurable recording levels | Per-project Operational, Detailed and Full Protocol. No per-agent capture matrix required. |
| D08 | D — Configurable IDE-style workspace | Resizable, collapsible, maximizable panels and persisted layout; full viewport, minimal navigation. |
| D09 | C — Visual execution comparison | Two invocations, technical differences and synchronized timelines. No cross-project analytics warehouse. |
| D10 | B — Independent frontend workspace | Independent entry point/module and feature switch, shared authenticated backend, no new backend process. |
| D11 | C — Vertical slices | Each milestone has backend, UI, tests and a runnable acceptance demonstration; SE first. |
| D12 | Acceptance criteria | All ten criteria proposed in final discovery question retained as planning assumption (owner asked to consolidate without exclusions); see section 11. |

Explicit non-goals: certification center, curriculum, quizzes, mastery tracking, dedicated Agent Lab, generic workflow designer, arbitrary custom agents, production prompt editing, speculative autonomous delegation, unrestricted shell/filesystem/network/database/MCP tools, Claude SDK emulation, cloud inference or paid model APIs, external telemetry service, GPU monitoring suite, automated benchmarking platform, cross-project aggregate analytics and invocation replay/step execution. No v1 retrofit, no new orchestrator, no rewrite. New features require owner-approved scope change, not a new suffix milestone.

## 2. Integration contract and current baseline

Read root [AGENTS.md](../../AGENTS.md), [ARCHITECTURE.md](ARCHITECTURE.md), [LOGGING.md](LOGGING.md), [V2_COMPLETION_PLAN.md](V2_COMPLETION_PLAN.md), [SLICES.md](SLICES.md), [PARITY.md](PARITY.md), and the binding security and execution-promotion documents referenced in AGENTS.md before touching runtime code.

At the inspected baseline, V2 completion step 2 (close V7) is active; V8 completion, scenario acceptance, V9 definition/build, AET-11 owner-host qualification and V10 cutover remain in the approved sequence. V1 remains the product pending explicit cutover. No open PRs were returned by the repository API at inspection; this does not prove other worktrees or unpushed branches are idle. V2 frontend port is not present as an independent v2 Web source tree at this baseline. Do not assume its eventual structure or bring unrelated V9 work forward.

**Integration decision gate G0:** before AO1 implementation, owner explicitly authorizes start and placement relative to the single active V2 step. Re-read exact main HEAD, open PRs and current completion plan; coordinate in-flight shared files with the owner/other implementer, including unpushed work (not remotely observable). Record the authorized base, target runtime (v2 only), frontend entry/build integration and shared-file ownership. If the owner has not authorized an exception to the existing sequence, wait until the authorized V9 scope/appropriate later integration point. No silent reorder. Existing V9 may reuse Observatory integration only with recorded approval. V10 must not acquire an implicit Observatory dependency; no parity changes or execution promotion solely because AO is green.

Development branch: separate `feature/agent-observatory` or owner-approved equivalent, based on the recorded integration checkpoint. One active AO milestone at a time, small reviewable PRs; use branch-local Windows validation, existing CI policy (do not manually trigger or add branch CI), explicit owner merge authorization. Inspect conflicts before merging/rebasing; no force-push, touching another branch, or unreviewed cross-feature edits. Keep v1 unchanged. No new service, database server, framework or externally hosted monitoring. Preserve .NET 10, MAF, Microsoft.Extensions.AI, Ollama loopback, EF Core/SQLite, React/TypeScript/Vite and SignalR.

### Existing seams (verify current signatures at each slice)

| Existing source under v2/src | Reuse / contract |
|---|---|
| Domain/Agents/AgentRoster.cs (CodingAssistant.Domain) | Six roles, identities, goals, capability restrictions. Do not derive permission from prompt identity. |
| CodingAssistant.Application/Agents/AgentContracts.cs | Host-owned AgentCall, AgentPurpose, request context; explicit transport boundary. |
| CodingAssistant.Agents/AgentInvoker.cs | Logical caller, MAF ChatClientAgent, model invocation and inference lease. One invocation can contain several model rounds; don't treat each lease as the whole invocation. |
| CodingAssistant.Agents/AgentPipeline.cs | Accept/Retry/Consult; separate corrective attempts and consultations; no rejected text fed back under current policy. |
| CodingAssistant.Agents/Ollama/OllamaChatClient.cs, OllamaResponse.cs | Existing non-streaming text transport; native Tools deliberately rejected; done_reason and counts already partially extracted. |
| CodingAssistant.Application/Inference/InferenceGate.cs and Domain/Inference/InferenceLease.cs | Admission, durable request lease, timing, interruption, model identity/response provenance; ResponseAccepted is transport acceptance, not task success. |
| CodingAssistant.Application/Activity/ActivityContracts.cs and Domain/Activity/ActivityEvent.cs | Existing append-only activity/outbox, bounded metadata only, ordered readback and notification. |
| CodingAssistant.Agents/Engineering/SoftwareEngineerAgent.cs | Assigned task, source context, bounded Code Atlas consultations, corrections, candidate result. |
| CodingAssistant.CodeAtlas | Existing source-bound inspection gateway and evidence; do not introduce arbitrary filesystem access. |
| EngineeringRunHandler, planning/review/repair/collaboration services | Actual assignment, handoff, commit, rejection and recovery boundaries; don't infer transitions solely from role names or UI ordering. |
| Host and Infrastructure | Auth, loopback, project scoping, EF migrations, typed API, existing SignalR hint/recovery pattern. |

Paths are source pointers, not proof of runtime coverage. Inventory every supported operation (including planning, drafts, rechecks, repair, work plan and later V8 additions) against actual call sites at G0 and AO4; record coverage and known gaps. Maintain the layer rule Domain <- Application <- {Agents, CodeAtlas, Infrastructure} <- Host. UI consumes typed APIs only, no direct database or Ollama access.

## 3. UX specification

Route/entry point provisionally `/observatory` (can be a separate Vite entry served by the existing host, exact URL/build wiring confirmed at G0). Launch from a minimal link in the existing app only when enabled; support new tab/window and direct authenticated reload. No permanent app sidebar or duplicated project-management controls. Existing frontend remains visually and behaviorally unchanged except the optional link. Dark workstation styling initially, with accessible contrast, keyboard navigation, focus management, reduced-motion support, semantic controls and non-color status labels.

Use full available viewport. Header: Observatory, project/run selector, live/historical indicator, connection/staleness state, minimal exit/settings. Persistent six-agent status strip (all roles, current model if known, actual operation, state, most recent event and elapsed time if active). No status inferred from a hypothetical future handoff; multiple concurrent requests must remain distinguishable. Footer: committed tasks/known total where applicable, observed requests/tool calls/rejections, elapsed time, local provider; never show percent or ETA for unknown work.

Default Live view: left live activity (overview/detailed/diagnostic verbosity; agent/category/text filters on authorized data), right selected agent/invocation inspector, bottom collapsible actual streaming response. Read-only pause/autoscroll, event pinning, return-to-live, selection maintained when new events arrive. New events must not steal focus or reset investigation. Clicking an agent or event opens matching details in place. Connection loss freezes last confirmed state with visible stale indicator; history catch-up precedes live status restoration.

Debugger view: invocation tree (run/job/task -> logical invocation -> round -> tool call/validation/commit), request, response, context, tools, policy, and source links; expandable raw/sanitized JSON where authorized, exact content status. Show provider-native field names and host interpretation separately. Link implementation using allowlisted repo-relative path, qualified type/method, version/commit if actually known; no local absolute paths or arbitrary URL generation. If build revision unknown label source link as current-reference rather than historical proof. Source pointer not private model reasoning. Context manifest exposes included/omitted/truncated segments, provenance and reason, actual token counts if available; per-segment estimates labeled.

Workflow view: actual causal nodes/edges for roles, host, model, tools, artifact handoffs and repair loops; click any edge to see origin, source/plan binding, decision and evidence. Planned relationships clearly dashed/labeled planned, never counted as actual communication. Within an invocation provide selectable chronology, actual flow/continuation graph, and sequence diagram with actor lanes. Same selection and IDs across all views. Display missing data explicitly; no inferred event synthesized from expected architecture.

Panels are resizable (pointer and keyboard), collapsible, maximizable/restorable, individually scrollable, remember layout and last view locally; safe default/reset and versioned settings. Avoid unbounded DOM and whole-page scroll at desktop sizes. Narrow view may stack panels without clipping; primary acceptance at 1920x1080 and 2560x1440, usable at 1280x720. Capture settings/history/export in contextual drawers, not additional global navigation. History mode is read-only and clearly distinct from live; preserve live collection while investigating.

### Authenticity rules (non-negotiable)

No fake animations, artificial delay, fabricated model dialogue, synthetic live events, fictional progress, simulated token rate, invented reasoning or UI-only transitions that imply backend activity. Only actual observed events can highlight activity or animate a handoff; reduced motion respected. Elapsed clocks may count from confirmed timestamps, labeled elapsed not progress; stop/freeze when terminal or connection stale. While no events are available, display real waiting/idle/unknown. Provider may not expose a phase; don't claim model loading/prompt evaluation/generation started unless observed. Streamed chunks are not necessarily tokens. Test fixtures/mockups must be explicitly marked and never injected into production activity.

## 4. Shared observation contract (v1 schema for this feature)

All three views project a common event/trace model. Reuse authoritative activity, lease, job, source and workflow records where possible; add typed project-owned observation metadata only for missing facts. Avoid duplicating content or maintaining divergent sources of truth. Activity payloads retain existing metadata-only policy and size limits; a bounded diagnostics projection/capture store may reference them, not replace them.

Proposed logical records (not mandatory table-per-type):
- Invocation: projectId, run/job/task/reference IDs if known, invocationId, parent/cause IDs, role, purpose/contract/version, resolved model/tag and observed digest if available, plan/spec/architecture/source version bindings, capture policy/version, start/end timestamps, terminal outcome, trace completeness.
- ModelRound: invocationId, roundId/ordinal, inference lease ID, correction attempt ordinal, consultation/tool round ordinal, transport type, configured options, request start/end, provider done/done_reason, actual usage/durations, observed model digest, response fingerprint when permitted, provider and normalized completion classifications separately.
- Observation: schemaVersion, projectId, invocation/round/tool/handoff IDs as applicable, monotonic persisted sequence or existing activity sequence, timestamp UTC, actor/target, origin (host observation, provider observation, agent proposal, human action), kind, causal predecessor/reference, typed bounded metadata, implementation pointer; content reference only when captured. No raw content in ordinary activity, job or log.
- ContextSegment: stable segment kind and ordered position, role, artifact/source revision reference, inclusion/truncation/omission status, safe reason, original/included lengths, available counts and estimate flag, version/fingerprint under policy. Record actual transmitted message composition at transport boundary; don't reconstruct exact historical request from today's source.
- ToolInteraction: logical and provider ID if present (host-generated ID explicitly labeled otherwise), name, origin (legacy consultation/native), schema/version, scope/source binding, authorization and argument validation, start/end, outcome/result size/count, correlation to returned result and next round, content ref where permitted.
- Decision/validation: rule/contract version, stage, outcome (passed/failed/blocked/not evaluated/unavailable), stable reason code, relevant artifact or evidence ref, origin, implementation pointer.
- Handoff: from/to actor, initiator, actual task/artifact references, policy/approval refs, causal IDs, status and timestamp. Host-dispatched tasks are not fictional agent conversations.
- Capture: immutable association to exact request/response/round/tool content, recording level and policy version, redaction/omission/truncation markers, bytes, retention timestamp, access/export eligibility. Never a permission or execution receipt.

Logical invocation starts before first round; new model round per provider request, never conflate with retry. Causal links are explicit, not inferred merely from timestamps. A single sequence can interleave multiple invocations. Use UTC + monotonic duration where measured; provider durations preserve units. Event identifiers idempotent for retries/reconnect. Persistent commits use authoritative transactional state/outbox facts; rollback cannot appear as committed. Interrupted requests stay interrupted; no automatic resume/replay. Late events must not resurrect terminal state. Optional observation failures cannot invalidate accepted business operations, and diagnostic successes cannot confer authority. Mark missing/partial/dropped trace data and affected interval; never pretend completeness. Operational outcomes remain authoritative even if optional capture is disabled or unavailable.

Minimum event vocabulary (map to existing event names before inventing new ones): invocation started/ended/interrupted; context assembled; model queued/started/chunk observed/completed/failed/cancelled; provider stop classification; consultation/tool requested/validated/authorized/denied/started/result/failed; result appended; correction issued; retry/continuation/termination decision; structural/domain/evidence validation; handoff proposed/authorized/committed; source commit/rollback; capture unavailable/redacted/truncated; observer gap. Record only actual evaluated transitions; not-evaluated shown as such. High-rate chunks are bounded/coalesced presentation observations, not a DB write per token.

### Status semantics

Transport response received/accepted != structural validity != domain/evidence acceptance != authorization != durable commit != independent verification. Distinguish successful natural generation, pending tool calls, truncation, cancellation, unavailable provider, malformed response, exhausted attempt/tool/time budget, rejection, interruption, and accepted/committed outcome. Budget exhaustion is never success. Preserve the provider's actual value (unknown/unavailable if absent), no Claude-specific stop_reason fabricated for Ollama. Ollama done_reason=stop can coexist with pending tool_calls. Provider counts missing must be null/unavailable, not zero. No inferred private reasoning; only observable input/output and explicit model-provided explanation labeled as proposal, not causal proof.

## 5. API, storage and delivery boundaries

Endpoint shapes below are proposed contracts; exact names finalized against existing routing/OpenAPI at AO1, then versioned. Existing API routes/semantics remain stable.
- GET /api/projects/{projectId}/observatory/overview — authoritative current states, project/run scope, watermark, availability.
- GET .../events?afterSequence=...&limit=... — bounded ordered event readback, next cursor/watermark and gap/retention metadata.
- GET .../invocations?role=...&runId=...&outcome=...&cursor=... — bounded search/history summaries.
- GET .../invocations/{id} — rounds, metadata, causal links, implementation pointers; paginated/bounded child detail where necessary.
- GET .../captures/{captureId} — separately authorized bounded sanitized content, never included by default in overview, list or notification.
- GET/PUT .../recording-policy — explicit owner-only setting with revision/concurrency and safe audit metadata; changes capture only, not engineering execution.
- POST .../exports — explicit owner confirmation, selected project/invocation IDs, capture level and redaction options; bounded local download/stream, never automatic external transfer.
- Existing SignalR project notification pattern (authenticated, hints only) plus bounded authorized transient response update/readback channel if required by streaming. Notifications carry IDs/sequence, not sensitive bodies. Existing activity remains authoritative for durable observations; reconnect reads cursor, deduplicates and verifies gap. Stream chunks have per-round offsets, bounded buffers and explicit gaps; UI resync uses authorized readback, not pretend replay. No extra polling loop per agent.

Scope every lookup, child record, search, stream subscription, compare and export by authenticated project and exact IDs; cross-project ID substitution fails without leakage. Use typed DTOs/OpenAPI-generated frontend client when available. Return no-store for sensitive content, enforce auth and existing CSP/size rules, render text as text (never HTML/script), handle cancellation. No query-string credentials. Keep source links internal/allowlisted. Separate view-only trace endpoints from existing execution/approval routes; Observatory frontend must not call execution-mutating endpoints. Settings and export are the only new write-like interactions (plus owner-controlled purge).

Persistence: reuse SQLite infrastructure and existing cascade/retention practices; additive EF schema for missing typed observation facts only. Sensitive diagnostic captures isolated in dedicated owner-private storage boundary (separate tables/repository or private file store selected in capture ADR), no general log/outbox/job content, no second backend process. Referential integrity, project deletion cascade or verified cleanup, bounded retention, cursor pagination/indexing, no duplicate unbounded copies. Do not store full protocol by default. Additive migration compatibility, downgrade/disable policy without deleting production data. Capture storage design requires explicit G1 approval before sensitive content is persisted or streamed to UI.

## 6. Recording, security and privacy

Existing LOGGING.md remains binding for ordinary logs, exceptions, activity payloads and job records. Do not route prompt/source/tool body through ILogger, standard SignalR activity hints, tracing tags, exceptions or job payloads. Separate protected capture facility is proposed, not an exemption granted by this document. Security ADR (G1) defines permissions, retention, redaction, storage, threat model and tests; owner approves before Detailed/Full content capture or streaming content is enabled.

| Project recording level | Persisted / visible scope |
|---|---|
| Operational (default) | Safe lifecycle metadata, context manifest categories/counts, provenance IDs, timings, available provider usage and stop reason, tool names/status/counts, rule codes, references. No raw messages/source/arguments. |
| Detailed (opt-in) | Operational plus authorized sanitized instructions, context segments, model answer, tool input/results, correction and validation content. |
| Full Protocol (opt-in) | Detailed plus sanitized actual request/response JSON and permitted provider event/chunk content, retaining native fields and redaction/omission markers. Not byte-identical when redacted or truncated; never label reconstructed JSON as original. |

Capture is local-only, explicit per project, effective policy snapshotted for invocation; revocation takes immediate precedence for new content, live visibility and exports. No retroactive reconstruction, prior capture levels visible. No private model thinking storage/display by default or for this scope. Do not enable thinking merely for animation. Credentials, owner tokens, sessions, API keys, secrets, raw URLs/query strings and unrelated project data excluded at all levels. Secrets may occur in arbitrary source or free text; no claim of perfect detection. Allowlisted fields, bounded sanitization and defense-in-depth redaction, suppress unsafe or uncertain segments (including streaming chunks that cannot safely be redacted until assembled); explicitly mark unavailable/redacted rather than leak. Never stream unredacted partial content while waiting for redaction; metadata/chunk counts can still be shown. No raw protocol envelopes containing authorization headers. Tests inject canary credentials including split chunks, nested JSON, source, error payloads, tool outputs and export.

Owner-private filesystem permissions, no public routes, no browser persistent content cache, no remote sinks. Encryption-at-rest design and key storage addressed in G1; if required and not implemented, content capture disabled. Safe audit metadata for enable/disable, read/export/purge (IDs/counts not content). Purge respects active capture, bounded background cleanup, deletion and restart recovery; report residual storage limitations (SQLite WAL/backups/filesystem deletion not guaranteed forensic erasure). User-selected exports are local, sanitized, bounded, explicit confirmation with capture level and redaction summary. Default export metadata only; no automatic file share, uploads or execution. CSV formula injection or HTML rendering injection prevented if those formats are later used; initial export JSON only.

Proposed initial engineering defaults, not owner-approved measured values: metadata history 30 days and 256 MiB/project; content 7 days and 512 MiB/project; global diagnostic quota 2 GiB; 2 MiB per capture, 100 events/page default and 500 max; cap transient per-round buffer at 256 KiB and bounded update rate (e.g. 10 Hz). Owner may choose safe bounded ranges in G1. Never evict authoritative project records to satisfy diagnostic quota. Stop optional capture on quota or disk error, emit safe gap status where possible; no impact on engineering admission or persistence. No content export if capture disabled, access revoked, or policy validation fails. Purging diagnostic records cannot erase mandatory engineering audit/approval/evidence.

## 7. Streaming and native tool architecture — separate behavior gate G2

AO1/AO2 observe existing behavior; do not remove no-tools/no-stream guards to make a mockup work. G2 is explicit owner approval of narrowly scoped transport and tool ADR after reviewing current V2 security architecture. Native tools and streaming are additive, disabled by default until qualified on exact model/digest and host. Separate feature flags for workspace, capture, streaming and native tools; disabled behavior preserves legacy transport and existing contracts. Workspace off does not silently change an already authorized engineering configuration. No automatic model substitution. Model without qualified tools uses existing path only when explicitly selected/configured prior to assignment; do not silently fall back mid-run after a side effect.

### Native tool pilot

Software Engineer initial implementation only; repair and other operations remain unchanged until separately approved. Start with existing read-only, source-bound Code Atlas capabilities (e.g. find_symbol, get_references, read authorized source only if existing gateway supports it). Inventory actual methods and reuse the gateway; proposed names are not existing claims. Tool schema declares typed args, limits and description; host-owned per-operation allowlist, role/project/plan/source binding, no arbitrary paths or external I/O. Validate schema, identity, current authority, result size and resource budgets before dispatch; recheck stale source/approval on continuation/commit. No source-writing, terminal, execution, approval or Git tool. Treat model arguments and tool outputs as untrusted. Unknown/malformed/unauthorized calls produce bounded typed failure or safe termination; never silently dispatch. Preserve legacy consultation semantics and policy in legacy mode; native and legacy requests cannot bypass shared budgets or double dispatch.

Transport must preserve structured assistant messages/tool calls and correlated tool-result messages according to actual Ollama/MAF protocol. Do not flatten tool call into normal text or invent tool_use stop reason. Explicit tool loop (or MAF function-invocation layer with inspectable bounded hooks) exposes each round and policy check; avoid hidden unlimited automatic invocation. Per-round request, response, pending tool calls, host result and continuation recorded. Multiple calls handled deterministically; initial serial dispatch, no unbounded parallelism. Stable host call IDs and deduplication; tool result returned at most once per logical call; no replay after interruption. Enforce existing correction and consultation limits (initial SE baseline 3 correction attempts, current inspector maximum typically 2; verify exact value at G2), total round/tool/byte/time budget, cancellation and inference capacity. Record reason for termination. Final source still passes existing complete response schema, source constraints, scope, provenance and transactional save checks. Tool authorization is not source-write authorization. No production execution qualification granted.

### Streaming

Ollama currently non-streaming; introduce actual supported streaming transport with incremental decoding, bounded assembly, native tool-call assembly when applicable and cancellation. Do not count one chunk as one token. Expose received bytes/chars/chunks and elapsed from real observation; exact token counts/generation rates only from provider data or explicitly labeled estimate using real measured values. Completion metadata may arrive only at final chunk. Treat chunks as partial and unvalidated; no tool dispatch or source persistence on incomplete/invalid protocol. Final assembled output goes through same parser, response contracts and domain validation; interrupted/oversized/truncated streams fail safely, no partial commit or fabricated completion. Streaming content protected by G1; if capture policy disallows content or sanitization cannot be done safely, show safe activity and metrics only. UI disconnect never cancels model inference. Coalesce live updates, bounded backpressure/drop behavior visible; do not block model processing on browser consumption.

Qualification: scripted protocol tests for normal completion, native tool round(s), tool-only reply, missing/unknown done_reason, stop with pending tools, malformed/oversized args, duplicate/unknown tool, denial, stale binding, provider error, truncation, cancellation, timeout, loop exhaustion, final contract rejection and no partial source save. Actual Windows Ollama tests on an installed explicitly selected model with pinned digest; record capabilities, model/version, exact inputs/fixture, provider outputs safe under policy, tool/continuation/terminal evidence and validation result. Model compatibility is unknown today; if no installed model passes, native feature remains off and AO3 blocked, not declared complete by scripted tests. No paid model, automatic switch, new model download without authorization or arbitrary generated execution.

## 8. Fixed vertical-slice delivery sequence

Exactly AO1–AO6. No AO7, lettered/nested milestone proliferation, moving exit gates or silent expansion. Bugs necessary to meet the current exit gate belong to the current milestone; unrelated issues enter deferred list with owner decision. If acceptance is blocked, record exact blocker and next bounded action. Do not continue to dependent milestone by relabeling partial work green. Each slice includes actual UI, backend, model-free tests, docs and owner-local evidence. AO1 must not be a static placeholder; no long infrastructure-only phase. The owner may explicitly reorder/defer via recorded decision, not chat assumptions.

### AO1 — Independent workspace with genuine live activity
Prerequisite G0.
- Dedicated entry and feature toggle, independent layout, minimal link, six-role strip, Live view with real event readback, basic selected event detail and project/run selection; Debugger/Workflow selectors may be disabled and labeled not yet available, not fictional populated panes.
- Reuse activity readback/SignalR and leases/job state. No new agent behavior, no raw capture. Implement feed filters, pause/return live, resizable basic panes, disconnect/stale state and cursor catch-up.
- **Exit:** owner opens Observatory in second window; existing app remains usable; genuine known fixture/run events appear and map to exact persisted IDs; close/refresh/reconnect yields no lost/duplicated retained events; idle/waiting honest; feature-off regression passes; no existing UI redesign. One complete actual existing runtime event path (not just fixture UI data) observed locally.

### AO2 — One complete Software Engineer trace and developer inspection
Prerequisite AO1; G1 before content paths.
- Instrument logical SE invocation, all rounds, lease/transport, actual context manifest, legacy Atlas consultations, corrections, contract outcomes, source commit, implementation pointers, provider metadata on successes/failures; include all branch/terminal states. Preserve legacy behavior.
- Developer inspector and invocation tree, chronological view, source links; operational history and searchable invocation list. Implement project recording settings and authorized capture facility if G1 approved; Detailed and Full Protocol readback and explicit sanitized/redacted labels.
- **Exit:** fixture with valid consultation, invalid response, correction, accepted final candidate and exact authorized commit; every applicable step linked, separately inspectable and traceable to C# method; second fixture rejects terminally with no commit. Actual local SE invocation observed and provider reason/usage accurately displayed. Auth/privacy/retention negative tests pass. G1 content demonstration required for full AO2; if deferred by owner record partial and exact missing functionality rather than silently omit.

### AO3 — Actual streamed inference and bounded native tool pilot
Prerequisites AO2, G2, approved G1 content path.
- Add transport streaming and live output pane, real chunk counters and completion metrics; qualify native SE read-only Atlas tools with bounded loop. Separate flags; legacy path unchanged. Integrate tool arguments/result/authorization, provider stop reason and host continuation into debugger.
- **Exit:** real qualified local model requests a native tool, host validates/executes read-only lookup, result supplied in native message, model continues to final response; actual streamed response visible and final validation/commit distinguished. Record exact model digest and evidence. Scripted failure/denial/truncation/budget/cancellation/duplicate tests, no partial source effects; UI disconnect safe. Unsupported model leaves feature off; no scripted-only qualification.

### AO4 — Complete six-role observational coverage
Prerequisite AO3 (owner can explicitly authorize observer coverage in parallel if native model qualification is blocked; cannot mark AO3 green).
- Extend trace instrumentation to Product Owner, Solution Architect, Technical Lead, Lead Software Engineer and QA Engineer, plus SE repair/draft operations and current V8 workflows. Inventory supported operations and every terminal path; handoff and provenance trace, policy rule IDs, observed context selection, sessions/fresh calls and structured handoffs where real.
- All role inspector/configuration/contract views, active state aggregation, role filter and source pointers. Do not create fictional conversations or imply each role uses native tools. Native tool expansion not required; proposed only after role-specific qualification/owner approval.
- **Exit:** each of six roles demonstrated with real observations in supported workflows (owner-local); model-free operation matrix covers all enumerated operations, terminal paths and actual handoffs. Missing V8 features remain explicitly unavailable, not falsely observed; if mandatory coverage depends on unfinished V8 coordinate before closing.

### AO5 — Workflow Explorer and selectable execution visualizations
Prerequisite AO4.
- Complete shared Live/Debugger/Workflow views, timeline, flow and sequence diagrams using actual observation/cause IDs. Select actor/edge/event and inspect context, policy and source links; preserve selection. Resizable/collapsible/maximizable panels, persisted layout, keyboard/reduced motion, no global navigation clutter. Distinguish planned versus observed, loops/retries, pending vs terminal, stale/disconnected.
- **Exit:** one multi-agent workflow with real handoffs and one failed/retried invocation shown consistently in all three visualizations, every rendered observed edge traceable to evidence; same selection survives switching; no fabricated edges/activity; desktop viewport and accessibility checks pass.

### AO6 — Persistent investigation, visual comparison, export and release acceptance
Prerequisite AO5.
- Complete search/filter/history across restart, compare two project-scoped invocations with aligned observed stage/round/tool/decision identities (unmatched events shown as unmatched, not artificially aligned), prompt/context/config/tool/result/validation diffs subject to capture policy, model/usage/time/outcome differences. Mark unavailable content and redactions; correlation is not causation. Local JSON export with explicit authorization and audit, quota/retention/purge controls. Finish UX, performance, regression and security qualification.
- **Exit:** owner selects two retained invocations, identifies exact observed divergence, inspects available content and source pointers, exports only authorized records, restarts and retrieves retained history; expired/uncaptured content honestly unavailable. Full section 11 acceptance matrix passes, with documented baseline and measured performance. Release/merge only with owner authorization; Observatory does not promote execution or cut over v2.

## 9. Tests and quantitative gates

Before each runtime slice establish same-machine before/after baseline (same commit/fixture/model settings and warm/cold status; Windows owner machine primary). Proposed measurable budgets below are initial engineering targets, to confirm at G0 before measuring. If a budget misses, record measured result and correct or seek explicit owner exception; do not relax silently.

- Correctness: 100% required events in deterministic acceptance fixture have expected correlation, order, origin, terminal state and source references where applicable. No duplicate event IDs after refresh/reconnect; no fabricated runtime events. Zero unauthorized tool dispatch, cross-project reads, protected content leakage in canary tests, partial source commits, or execution-control requests from UI.
- Live updates: on local host with ordinary load, p95 durable event commit-to-visible <= 1 s over at least 100 observed events; measure actual instrumentation overhead separately. Reconnect catches up 1,000 retained events in <= 5 s with no duplicates; if retention gap, display it. Chunks may be coalesced, no implied token granularity.
- Responsiveness: at 1920x1080 with 10,000 retained events, bounded pagination/virtualization; first 100 event view <= 2 s on warm local app, filters/view switch p95 <= 500 ms over >= 20 actions; no whole-page overflow at primary desktop viewports. User reading history not auto-scrolled.
- Performance: compare >= 5 repeated scripted/model-free runs with feature disabled versus enabled Operational, same build/fixture, median wall time overhead <= 5% or 100 ms (whichever larger). For real-model streaming/native, compare equivalent workload/provider settings and separate behavior-induced additional rounds from observation cost; report median and range, no claim equivalent task if different behavior. Initial target <= 10% added elapsed on like-for-like streaming/capture path excluding explicit additional inference/tool rounds. Measure provider and UI costs; no unbounded queue/memory. A slow/closed observer must not block engine; test saturation, disk failure, cancellation and restart.
- Storage: configured quotas/retention enforced under stress (including overflow/cleanup behavior); active authoritative records intact; purge/project delete cannot leak data; no sensitive payload in ordinary logs/activity/job, no network egress; no raw secrets in test exports. Non-persisted or dropped content explicitly marked.
- Security: existing auth, CSP, loopback, execution gates, role capabilities, exact plan/source hashes, source provenance and independence of review remain intact. Negative tests for invalid/missing/expired authorization, ID substitution, stale approvals/source, malicious tool args, prompt injection, path traversal, untrusted HTML, oversized content, duplicate call, split credential, disabled capture, export restrictions and no secret logging.
- Recovery: interrupted jobs/leases/streams do not replay; terminal outcomes not overwritten; optional storage failures don't turn a committed operation into failed or vice versa; notification gap/readback and retention tested.
- Tests by layer: Domain invariants; Application correlation/authorization/observer failure; Agents scripted transport/loop parser; Infrastructure real SQLite migrations, quota/recovery/delete; Host authenticated APIs/SignalR; Architecture dependency/security boundaries; Web component/keyboard/resize and browser acceptance using fixture data visibly test-only; owner-local real model evidence separate from model-free suite.

Run branch local from v2/ (recheck current project and runner before executing):
```powershell
dotnet format CodingAssistant.slnx --verify-no-changes
dotnet build CodingAssistant.slnx
dotnet test CodingAssistant.slnx
dotnet ef migrations has-pending-model-changes --project src\CodingAssistant.Infrastructure --startup-project src\CodingAssistant.Infrastructure
```
When frontend exists, use its actual checked-in package scripts, locked install, typecheck/build, tests, audits and browser acceptance per V9 dependency policy. Record exact commands and exit status. No arbitrary generated code execution for Observatory verification. Native host qualification remains explicit, independent of existing AET-11 gates; no tests skipped without explanation. Test count is evidence, not product progress. Do not trigger CI manually or claim CI/owner-host evidence that was not observed.

## 10. Change control and integration gates

G0 — owner authorizes start/sequence, branch base, runtime/frontend integration, shared code ownership, flags and initial measurable budgets.
G1 — owner approves protected capture/streaming-content ADR (permissions, storage and quotas, encryption decision, retention/purge/redaction/export threat model and negative tests). Default Operational only until approved/implemented. Does not change normal logging.
G2 — owner approves native tool/streaming ADR, role-specific tool inventory, limits, feature flags, exact supported model qualification and compatibility policy. Existing tool prohibition remains until approved implementation. No broader authorization.
G3 — owner verifies completed AO6 acceptance and authorizes integration/release separately. No automatic V10 cutover or execution enablement.

Before changing this plan, record rationale, impact on existing work/security/exit gate, alternatives and explicit owner approval; update this file in the same PR. Do not add a new milestone to avoid finishing one. Track genuine blocker, not speculative refactoring. If another implementer changes a shared seam, reconcile contract and re-run relevant regression rather than rewrite their work. Each slice PR references this plan, milestone ID and exact acceptance criteria, affected files, commands/results, local validation blockers, next action. No main merge without explicit approval. The owner may approve implementation but not merge; authorization to document is neither.

## 11. End-to-end product acceptance matrix (D12)

All ten criteria retained; owner signs off on any exception.
| ID | Criterion | Demonstration / evidence |
|---|---|---|
| A1 | Continuous live awareness | Observe real six-role activity from standalone page, no console needed for instrumented events; queue/wait/idle/active/fail state accurate, event freshness and reconnect gates pass. |
| A2 | Complete agentic loop visibility | Inspect model rounds, consultation/native request, tool result, continuation, retry/stop and final validation/commit separately; three diagrams match same trace. |
| A3 | Developer-level transparency | Inspect authorized instructions/context, actual sanitized protocol with native fields, provider and host decisions, source code pointer and provenance; unavailable/redacted states truthful. |
| A4 | Root-cause investigation | Follow failed invocation backward through explicit context, handoff, authorization and rejection reasons; no invented causal conclusions; unknown cause labeled unknown. |
| A5 | Native agentic architecture | Actual qualified installed Ollama model performs read-only native SE tool loop and stream, with recorded digest, authorization and terminal result; legacy path still passes. |
| A6 | Historical comparison | After restart search/select two same-project traces, see synchronized execution differences and available technical diff; export selected sanitized evidence with explicit owner confirmation. |
| A7 | Educational understanding | Owner can identify and explain observable model-directed tool loop, provider completion signal vs host decision, bounded retries, context propagation, role-specific authorization and handoff using actual recorded run. No curriculum or quiz subsystem. |
| A8 | Operational independence | Open/close/refresh/disable observer during run without cancelling, restarting or changing engine; existing app/tests pass. |
| A9 | Performance | Record before/after benchmark, live/reconnect/viewport/storage budgets and no observer backpressure on agent execution per section 9. |
| A10 | Authenticity | Fixture and real trace audit: every displayed event/edge/count/animation backed by recorded observation or explicitly labeled planned/estimate; no fake activity, progress, messages or reasoning. |

## 12. Completion ledger and next action

| Milestone | Status | Evidence / blocker |
|---|---|---|
| AO1 | Not started | G0; V2 sequence and concurrent work coordination. |
| AO2 | Not started | AO1; G1 required for content inspection. |
| AO3 | Not started | AO2; G2 and real-model qualification required. |
| AO4 | Not started | AO3; stable V8 operation inventory required. |
| AO5 | Not started | AO4. |
| AO6 | Not started | AO5; G3 release acceptance. |

At every checkpoint append date, milestone, exact commit/PR, acceptance cases observed (distinguish scripted, actual provider, owner-host), commands/results, remaining gaps and next action. Keep this ledger authoritative for AO; existing SLICES/PARITY remain authoritative for V2. Do not assert product/endpoint parity from AO.

**Next action:** review and explicitly authorize the documentation PR/merge, then separately agree G0 before starting AO1. No implementation, native tools, sensitive capture, execution, merge or cutover authorized by saving this plan. Baseline inspection was remote read-only; no application run, test, model qualification or verification of other local worktrees was performed for this document.
