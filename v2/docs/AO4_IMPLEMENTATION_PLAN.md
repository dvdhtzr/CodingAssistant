# AO4 — Complete six-role observational coverage: implementation and acceptance ledger

Owner authorized 2026-12-11 after AK3 closure (#332, merge `38d0430d619492c66472072205c7c344eeba3a98`). Baseline main `50bced930b9861d69f8d7c6ef9dccffee66754bd`. Authority: [Observatory plan §8 AO4 and §§9–12](AGENT_OBSERVATORY_PLAN.md), [G1](AGENT_OBSERVATORY_G1_ADR.md), [G2](AGENT_OBSERVATORY_G2_ADR.md), [coordinated roadmap](COORDINATED_ROADMAP.md), [AK plan](AK_IMPLEMENTATION_PLAN.md), [architecture](ARCHITECTURE.md), and original AET roadmap. Packages below are work order, not new milestones or separate owner validation gates.

## Baseline source audit (initial, not complete or qualified)

On the exact baseline, AgentPipeline.RunAsync enables its trace only for SoftwareEngineer/SoftwareEngineer/software-engineer.implement. AgentInvoker attaches provider observation only with a supplied trace. Direct receipt-bound calls can therefore have durable inference receipts without an invocation trace or caller validation readback. OperationalTrace currently emits host metadata and exact initial engineering binding; the browser operationalTrace parser rejects non-SE actors and debugger pointers assume the pipeline. Existing role state and actor filters are based on actual activity/leases. CaptureAssociation explicitly restricts protected readback to SoftwareEngineer; retain this and G1 consent, fail-closed handling and existing capture tests. G2 qualified native/streaming initial SE path remains distinct; do not expand its tool scope. In particular McpFixtureService has a separate bound selection/continuation protocol and AgentInvoker explicitly requires a null trace for the two MCP purposes; don't weaken that guard to make observation pass.

## Operation inventory: source-identified candidates

Paths below relative to v2/src/CodingAssistant.Agents or CodingAssistant.Application. Each operation needs exact role, purpose/contract, caller, actual lease and evidence identity, context selected (or explicitly unavailable), validation and durable result/terminal transitions in the model-free matrix. No rows claimed accepted merely by source inspection.

| Role | Operation | Current call site | Path / gap |
|---|---|---|---|
| PO | interview, specification | Agents/ProductOwner/ProductOwnerAgent.cs | Pipeline; detailed trace absent |
| PO | knowledge-bound specification | Agents/Planning/RoleKnowledgePlanningAgent.cs | direct bound; caller parser outside invoker |
| SA | architecture topic recommendation (both topics) | Agents/Planning/PlanningAgents.cs | Pipeline; detailed trace absent |
| SA | knowledge-bound architecture | Agents/Planning/KnowledgeArchitect.cs | direct bound; caller parser outside invoker |
| TL | ordinary plan | Agents/Planning/PlanningAgents.cs | Pipeline; detailed trace absent |
| TL | knowledge-bound plan | Agents/Planning/RoleKnowledgePlanningAgent.cs | direct bound; one exact attempt |
| TL | communication proposal | Agents/Planning/TechnicalLeadCommunicationAgent.cs | direct bound; parse and receipt checks outside invoker |
| TL | reorganization | Agents/Planning/TechnicalLeadReorganizationAgent.cs | Pipeline; detailed trace absent |
| TL | delegated triage / adaptive plan | Application/Collaboration/DelegatedTriageService.cs | direct bound; trace and exact accepted decision/handoff join to establish |
| SE | initial ordinary implementation | Agents/Engineering/SoftwareEngineerAgent.cs | existing pipeline trace and SE context manifest; preserve |
| SE | initial qualified protocol | Agents/Engineering/NativeEngineerLoop.cs / NativeEngineerRoundInvoker.cs | existing AO3 scope; preserve |
| SE | knowledge-bound task implementation | Agents/Engineering/SoftwareEngineerAgent.cs / Application/Knowledge/KnowledgeJobService.cs | same pipeline; bind actual context and existing provenance |
| SE | repair (ordinary, delegated, lineage/staged as applicable) | Agents/Engineering/SoftwareRepairAgent.cs / Application/Review/RepairCycleHandler.cs / Application/Collaboration/LineageRepairService.cs | pipeline; distinguish exact authority and source lineage |
| SE | draft manifest/file, static HTML preview | Agents/Drafts/DraftAgents.cs | pipeline; distinguish preview from saved source |
| SE | bounded MCP selection and continuation | Application/Capabilities/McpFixtureService.cs | direct bound, null-trace admission required; observe through existing durable evidence without expanding MCP or native authority |
| Lead | source review, knowledge-bound review | Agents/Review/LeadSourceReviewer.cs | pipeline; exact independent source/report identity |
| QA | source review, knowledge-bound review | Agents/Review/QaSourceReviewer.cs | pipeline; exact independent source/report identity |
| Lead / QA | repair recheck | Agents/Engineering/RepairRecheckAgent.cs | pipeline; role specific |
| Lead / QA | lineage recheck | Application/Review/LineageRecheckExecutor.cs | direct bound; actual accepted independent verdict |
| Lead / QA | issue-to-candidate verification | Application/Review/IssueVerification.cs | direct bound; static evidence is not executed verification |
| QA | behavioral contract review | Application/Execution/BehavioralContractReview.cs | direct bound; independent evaluator coverage is not runtime success |
| Closed | generic causal selection / execution promotion | Agents/AgentInvoker.cs and qualification-only adapters | denied or separate owner-scoped qualification; no generic opening or fabricated observations |

Complete the inventory against exact registered Host services/routes, durable handlers, direct call sites, recovery/revocation, existing activity kinds, source/provenance receipts, and actual model-free/owner-local acceptance fixtures. Search indexes can be stale: the baseline file reads above are authoritative, not a claim of exhaustive inventory. Include any missing operation found rather than treating the table as closed. Qualification-only harnesses remain separate and explicitly labeled. Embedding is not a seventh agent or chat invocation.

## Ordered packages

1. **AO4.1 — Operation/authority inventory.** Finish a role/operation/terminal-path matrix from the current checkout. Record existing durable binding, observation gaps and exact policy/contract source pointers. Check retained qualification file pins before editing shared files; no silent re-pin. Preserve original G1/G2 and independent review contracts.
2. **AO4.2 — Shared metadata-only trace contract.** Reuse OperationalTrace, optional host-only health, existing project activity and atomic initial/round pairs. Cover all pipeline operations with fixed contract IDs, real provider metadata, retry/consultation, cancellation, stopped and accepted-candidate outcomes. Non-initial-SE content paths remain unavailable unless already authorized by existing G1 contract; never widen protected capture. Distinguish transport success, caller validation, durable save and execution. Direct bound operations need explicit caller/receipt linkage, not a false CandidateAccepted at transport return. Retain MCP null-trace admission and use already-authorized evidence. Use bounded host-owned metadata only (no prompt/response/raw policy/tool result, raw diagnostic message, credentials or arbitrary path). No extra inference, authority mutations, new retry or replay. Preserve observer-off behavior and exact AO2/AO3 scoped event and capture counts.
3. **AO4.3 — Durable workflow correlation and UI.** Attach explicit real operation/work/source/lease/receipt identities to existing persisted handoffs, role-specific context/configuration/contract/policy views and independent review evidence. Never infer handoffs from timing. Render all six roles in read-only inspector, debugger/history/active role/filter views. Unknown, rejected, canceled, interrupted, stale, denied and not-captured are honest distinct states. Source pointers are allowlisted, not model supplied. No AO5 diagrams, native-tool expansion, protected content expansion or control requests.
4. **AO4.4 — Consolidated acceptance.** Model-free matrix exercises every enumerated operation and terminal path, actual durable handoffs and exact scope, enabled/disabled observer, failure isolation, no protected-content leakage, auth/cross-project/revoke/retention/reconnect negatives, independent reviews and source/plan safeguards. Preserve original AO3 qualification evidence including measurement limitations. Author integrated actual owner-local six-role scenario using the accepted AK3 workflow where appropriate, with explicit installed Ollama pins, genuine provider observations and role-specific inspection; include required SE repair/draft/V8 operation evidence via deterministic matrix and real supported workflows. Verify role filters and browser/desktop performance using original §§9–12 thresholds. Run one guarded Windows acceptance launcher with exact clean branch/commit/origin; format/build, full backend/EF and locked frontend tests/build/browser as applicable, model-free matrix and owner-local actual evidence. Do not claim PASS for a partial matrix, absent raw evidence, unsupported workflow, or failed stage. No generated application execution, no production activation, no cloud, no model downloads or substitution. Keep AO4 open until owner-local acceptance and explicit disposition/merge.

## Current checkpoint

Initial source audit and ordered plan only. No AO4 production changes, local tests or acceptance runner yet. Continue AO4.1 with exact host and persistence inventory, then implement the remaining packages in order without intermediate owner validation. No AO5 advancement. V10 single-root consolidation stays a separate explicitly approved cutover deliverable.
