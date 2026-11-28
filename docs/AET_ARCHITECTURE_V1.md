# Autonomous Engineering Team Architecture v1.0 — recovered baseline

**Provenance:** November 24, 2026 implementation handoff, `Pasted text(20261124-172312).txt`, recovered from the owner's chat file library on November 28. The standalone original specification has not been recovered in full; this is the verbatim architecture-relevant text of the reconciled handoff, not a claim to reproduce the standalone specification. The owner subsequently approved the six-agent roster, baseline `b306203ecc33990691f407af615064e07087c490`, and AET-0 through AET-11. Historical pre-approval instructions in the quoted material are superseded by that approval; exact execution approval and merge authority remain separate.

This document is read with [AET_ROADMAP.md](AET_ROADMAP.md), [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md), [SECURITY.md](SECURITY.md), [ARCHITECTURE_EXTENSION_A1.md](ARCHITECTURE_EXTENSION_A1.md), and [DEVELOPMENT_PLAN_V2.md](DEVELOPMENT_PLAN_V2.md). Nothing here changes those security gates. The product is a generic engineering factory; Calculation Journal is a frozen verification fixture, not the product.

## PRODUCT VISION

CodingAssistant is to become a genuine autonomous collaborative software engineering team, not a monolithic code-generation pipeline with decorative AI personalities.

The user approves a product specification and observes independent agents planning, implementing, reviewing, discussing, repairing, testing and delivering software.

The primary experience is a compact, engaging, event-driven engineering workspace with meaningful live agent interactions and a fast-moving execution terminal.

## APPROVED DESIGN DECISIONS

1. Maximum autonomy within explicitly authorized boundaries.
2. Collaborative team with leadership.
3. Adaptive engineering and work decomposition.
4. Proactive agents with bounded initiative.
5. Automatic delivery with an engineering retrospective.

Routine engineering decisions and repairs should not require human approval at every step.

Human authorization remains mandatory for material scope expansion, protected external actions, execution boundary changes and other protected operations.

## TEAM STRUCTURE

The conceptual specification originally described five agents.

Repository inspection confirmed an existing Solution Architect, so the recommended reconciled team contains six agents:

- Product Owner: requirements, product intent and acceptance.
- Solution Architect: architectural alternatives, technology selection, design rationale and architectural consultation.
- Technical Lead: engineering planning, orchestration, priorities, scheduling decisions and arbitration.
- Software Engineer: sole authorized source-writing agent, implementation and repairs.
- Lead Software Engineer: NEW independent architectural and code-quality reviewer.
- QA Engineer: independent functional, acceptance and regression verification.

Preserve the Solution Architect rather than unnecessarily removing working functionality. Confirm this reconciliation with the owner.

The Lead Software Engineer must never modify source code.

Role capabilities must be enforced by application infrastructure, not merely prompts.

## EXISTING INFRASTRUCTURE VERIFIED DURING SOURCE INSPECTION

Preserve and extend:

- Microsoft Agent Framework integration.
- ASP.NET Core .NET 10 API.
- React/TypeScript frontend.
- SQLite persistence.
- SignalR.
- Product discovery interview.
- Approved specifications and architecture decisions.
- Technical Lead implementation plans.
- EngineeringRunStore and EngineeringRunCoordinator.
- MafSoftwareEngineer.
- MafQaEngineer, QaReviewStore and QaReviewCoordinator.
- RepairCycleStore, RepairCycleCoordinator and repair proposals.
- MafHandoffStore.
- AgentRoleModelSettings.
- LocalMafChatClient and IMafChatClientFactory.
- AgentAtlasInspectionGateway.
- Code Atlas Live and persisted structural evidence.
- Existing source fingerprinting.
- Existing authorization, sandbox and execution qualification boundaries.
- Existing Windows launcher and local-session behavior.

Relevant frontend components:

- EngineeringStudio.tsx
- StudioPresence.ts
- CommandActivity.tsx
- WorkTeamStrip.tsx
- AgentRoleModels.tsx
- EngineeringWorkspace.tsx
- DecisionQueue.tsx
- QaReviewPanel.tsx
- CodeAtlasPanel.tsx
- ArchitectureStudio.tsx
- InterviewStudio.tsx

Do not introduce replacement implementations when existing components can be evolved.

## VERIFIED ARCHITECTURAL GAPS

EngineeringRunCoordinator currently processes approved tasks sequentially using a host-controlled foreach loop.

ImplementationPlanStore holds immutable, owner-approved plans.

QaReviewCoordinator performs independent static source review, not executable functional testing.

RepairCycleCoordinator executes an owner-authorized repair and automatically starts independent static QA. It polls QA completion. It is not yet a general autonomous collaboration loop.

The candidate RepairCycleStore has removed the fixed historical repair-cycle ceiling. Preserve this improvement.

Existing repair logic validates source fingerprints, restricts file scope, rejects unchanged repairs, persists source and retains prior finding evidence.

MafHandoffStore records durable handoff receipts but is not yet a general agent messaging infrastructure.

AgentRoleModelSettings persists per-project role models. Software Engineer and QA currently prefer qwen2.5-coder:14b. Adding a reviewer requires extending role validation, SQLite constraints, API and frontend, not replacing the subsystem.

LocalMafChatClient explicitly does not support streaming responses. Existing Studio and Command Activity components use periodic polling. Extend operational telemetry and live delivery without weakening provider validation.

SourceSmokeCoordinator has separate owner authorization and isolation requirements and returns Verified=false. Static review and smoke results must not be misrepresented as functional verification.

Repository README includes historical OpenClaw/OpenCode architecture and qualification milestones. Reconcile documentation with the actual MAF application without discarding still-applicable security requirements.

## TARGET ARCHITECTURE

Agents are persistent logical participants with independent identity, role instructions, capabilities, skills, assigned model, durable assignments, inbox, outbox and selective project context.

Agents activate in response to relevant work or messages. Do not continuously poll agents with unnecessary model requests.

Use existing Microsoft Agent Framework capabilities and application infrastructure. Do not unnecessarily replace MAF or introduce distributed microservices.

Use a durable local communication mechanism, preferably extending SQLite-backed infrastructure and existing handoff receipts.

Separate:

- Agent communication.
- Validated authoritative actions.
- Observed deterministic evidence.

Model assertions never substitute for actual build, test or persistence evidence.

## COMMUNICATION

Support structured message concepts such as:

TaskAssignment, TaskCompleted, ReviewRequested, FindingRaised, FindingChallenged, ClarificationRequested, ClarificationProvided, Recommendation, DecisionRecorded, RepairRequested, VerificationCompleted, BlockerRaised and CompletionRequested.

Final contract names should follow existing repository conventions.

Every consequential message requires project identity, originator, recipient, correlation, relevant revision, assignment and evidence references.

Support direct communication between agents, with Technical Lead arbitration where authoritative decisions are necessary.

Prevent duplicate execution, recursive message storms, stale actions and unauthorized state changes.

Natural-language communication alone cannot grant execution permission.

## DELEGATED AUTHORITY

Maximum autonomy requires an explicitly approved, versioned project delegation policy.

Preserve existing hash-bound approvals and security guarantees.

Ordinary work scheduling, approved source implementation, review, implementation-defect repair and authorized verification should proceed autonomously when the policy permits.

Material scope changes, unqualified execution, new external privileges, protected Git operations, deployment and security boundary changes remain protected.

Do not remove approval checks merely to make orchestration automatic. Do not replace existing exact-scope approvals without explicit review and authorization.

## ADAPTIVE ENGINEERING

Technical Lead maintains a living, versioned work plan.

Work packages include objectives, acceptance criteria, dependencies, source scope, risk, architectural constraints and verification requirements.

Technical Lead can decompose tasks, revise scheduling, suspend dependent work and select recovery strategies within approved authority.

Deterministic scheduler enforces dependencies, resource capacity, work ownership and permission boundaries.

Retain one source-writing agent initially.

Independent reviewers and QA may operate on immutable source revisions while safe independent work proceeds.

Multiple concurrent source writers are outside immediate scope.

## LEAD SOFTWARE ENGINEER

Create a real independent MAF agent, not another prompt inside the Software Engineer.

Review architecture, approved specifications, code hygiene, maintainability, coupling, cohesion, error handling, security, performance, testability, language conventions and unnecessary complexity.

Use relevant technology-specific skills.

Permit read-only related source inspection and bounded Code Atlas queries.

Produce structured evidence-backed findings with severity, source revision, file/location, impact, resolution criteria and verification requirements.

Support approval, approval with nonblocking recommendations, rejection with findings, clarification requests and insufficient-evidence outcomes.

Never permit reviewer source changes.

Reviewer should be demanding but should not invent requirements or impose personal stylistic preferences as blocking defects.

## UNIFIED ENGINEERING ISSUES

Extend existing QA finding and repair infrastructure into a shared issue lifecycle.

Support issues raised by agents and deterministic tools.

Preserve origin, category, severity, evidence, revision, assigned owner, repair attempts, challenges and disposition history.

Technical Lead triages and prioritizes issues.

Software Engineer addresses findings but cannot independently close its own review findings.

Originating reviewer or authorized independent verifier verifies resolution.

Critical findings and mandatory correctness/security requirements block completion.

Minor/advisory issues may be formally deferred.

Prevent duplicate issues and unsupported severity manipulation.

## AUTONOMOUS COLLABORATION

Representative behavior:

Technical Lead plans and delegates.
Software Engineer implements and persists source.
Qualified deterministic build verification runs where authorized.
Lead Software Engineer independently reviews.
Findings are discussed, prioritized and repaired.
Source is rebuilt and independently reviewed.
QA performs appropriate verification.
QA defects trigger further repair, rebuild, review and regression verification.
Technical Lead confirms engineering completion.
Product Owner confirms product acceptance.
Delivery and retrospective are automatically prepared.

This is expected behavior, not a hard-coded sequence of LLM calls.

Direct communication, adaptive decisions and safe overlapping assignments are required.

No arbitrary project-wide three-repair ceiling.

Detect actual progress through source changes, compiler diagnostics, test outcomes, independently closed findings and new evidence.

Repeated ineffective repairs must trigger changed strategies, decomposition, consultation or safe escalation.

Bound individual calls, tool executions and resource consumption.

## SHARED KNOWLEDGE

Use authoritative, versioned project knowledge:

- Product specification.
- Architecture decisions and rationale.
- Engineering standards.
- Work packages and dependencies.
- Issue register.
- Source revisions.
- Code Atlas.
- Build and test evidence.
- Agent communications and decisions.

Retrieve only relevant context for each agent.

Treat source text, retrieved documents and agent messages as untrusted data.

## MODEL CONFIGURATION AND RESOURCES

Owner hardware:

Windows 11, Intel i7-14700F, 32 GB RAM, RTX 5070 with 12 GB VRAM. Local Ollama.

Preserve existing model-selection functionality.

Proposed starting assignments:

- Product Owner: existing model.
- Solution Architect: existing model.
- Technical Lead: existing model.
- Software Engineer: qwen2.5-coder:14b.
- Lead Software Engineer: qwen3-coder:30b.
- QA Engineer: qwen2.5-coder:14b.

The 30B reviewer is a hypothesis, not a demonstrated quality or performance improvement. Benchmark and allow owner configuration.

Default to one concurrent local inference request initially.

Support model affinity, priority, queue visibility, cancellation, timeouts and bounded recovery.

Distinguish inference, deterministic tool execution, dependency waiting, resource waiting and inactivity.

Persist enough state for safe restart recovery without duplicate execution. Preserve explicit restart authorization where required by existing policies.

## QUALIFIED EXECUTION

Do not treat static source inspection as functional testing.

Preserve runtime profile restrictions, isolation and exact-scope execution authorization.

Windows runtime qualification and existing Chromium sandbox issues must not be circumvented.

Integrate actual build and executable test infrastructure only where authorized and qualified.

If verification is unavailable, expose the genuine blocker.

Maintain separate statuses for generated source, static review, build verification and functional verification.

All evidence must identify the exact source revision and applicable scope.

New revisions invalidate affected approvals.

## ENGINEERING FLOOR

The default active-project experience is a compact, desktop-first engineering workspace.

Do not call the new experience Mission Control.

Evolve existing EngineeringStudio and related components instead of performing an unnecessary wholesale UI rewrite.

Provide six persistent agent workstations with unique visual identities.

Show current assignment, activity state, model, resource queue, tool invocation and genuine communications.

Provide visible collaboration connections and real handoffs.

Keep a fast-moving execution terminal continuously accessible alongside collaboration on desktop displays.

Use actual host, model-provider, source, build, review and QA events.

Include Team, Engineering and Diagnostics filters.

Do not fabricate agent conversations, internal reasoning, progress percentages or activity animations.

Do not make extra inference calls to generate decorative status messages.

Use existing SignalR with durable history, sequence reconciliation and reconnect recovery.

Batch and virtualize high-frequency presentation events.

Redact sensitive information.

Contextual drawers should inspect agents, messages, findings, source, decisions and verification evidence without expanding the entire page.

Integrate Code Atlas Live and preserve existing repository exploration.

Provide work-plan and project-health views.

Pause feed is independent of pause project.

Provide safe project pause, resume, cancel and human intervention.

Avoid giant vertical pages, cards within cards, unnecessary buttons, excessive scrolling and duplicated information.

Support accessibility, keyboard navigation and reduced motion.

## COMPLETION AND DELIVERY

Maintain separate implementation, engineering and product completion states.

Engineering completion requires all applicable independent review and verification gates.

Product Owner records acceptance of approved requirements.

Automatic delivery is permitted only when mandatory gates are satisfied for the accepted revision.

Delivery packages authorized artifacts. It does not authorize deployment, publishing or protected Git operations.

Include an engineering retrospective assembled primarily from structured evidence:

- Requirements coverage.
- Verified work packages.
- Architectural decisions.
- Review findings and QA defects.
- Repair history.
- Verification results and limitations.
- Remaining nonblocking improvements.
- Model and resource consumption where available.

Retrospective must not invent metrics or claim tests that were never executed.

## Governance (recovered text)

After explicit implementation authorization:

Use the approved isolated feature branch.

Proceed milestone by milestone, preserving existing behavior.

Inspect current implementation before adding abstractions.

Use automated tests and repair failures without unnecessarily interrupting the owner.

Do not weaken tests or security controls to obtain green results.

Never claim runtime qualification based solely on mocks or static inspection.

Report actual commit SHAs and verified CI outcomes.

Keep progress updates concise to avoid connection interruptions.

Do not merge main.

Do not deviate materially from the approved architecture without explicit owner authorization.

When context grows too large, prepare a comprehensive continuation handoff.

## Current operating clarification (November 28, 2026)

The original references to CI reflect historical practice. The owner's later instruction is local-first validation on Windows, using `Test-CodingAssistant.ps1 -Full` and targeted qualification commands. Do not manually trigger hosted CI unnecessarily. Existing automatic triggers are unchanged. Maintain the live [AET_PROGRESS.md](AET_PROGRESS.md) at every implementation/qualification checkpoint. No material architectural deviation or generated-source execution without the applicable explicit owner approval.
