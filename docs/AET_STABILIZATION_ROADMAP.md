# Autonomous Engineering Team — architectural stabilization roadmap

Owner authorization: 2026-11-30. Status: ACTIVE, R0 in progress. This is a supplementary recovery roadmap, not a replacement for AET-0–AET-11 or G1–G5.

## Objective and operating rules

Deliver a generic, locally powered, six-agent software engineering factory that can proceed from approved requirements to independently verified delivery without routine owner intervention. Models provide engineering intelligence; the host provides orchestration, authority, reliability and recovery. Preserve MAF, Ollama-only inference, role-specific model choices, SQLite, source/evidence identity, independent Lead/QA, source scope, local-first Windows validation, and all execution barriers. No cloud inference, automatic model switching, fabricated evidence, or merge to main without explicit owner authorization. No descriptive-field acceptance relaxation without explicit approval. No special casing Calculation Journal. Stop isolated G1 fixes unless directly needed for an approved stabilization slice.

Read AGENTS.md, CURRENT_HANDOFF.md, AET_ARCHITECTURE_V1.md, AET_ROADMAP.md, AET_PROGRESS.md, AET_ACCEPTANCE_AUDIT.md, SECURITY.md, IMPLEMENTATION_PLAN.md, EXECUTION_PROMOTION_REQUIREMENTS.md and qualification/G1_LIVE_CONVERGENCE_RUN.md before behavioral work. Original milestone meanings and security rules take precedence. Record exact checkpoint and test evidence in [AET_STABILIZATION_STATUS.md](AET_STABILIZATION_STATUS.md), and reconcile AET_PROGRESS.md at substantive milestones.

## Method: one bounded vertical slice at a time

1. Inspect actual code and existing tests at pinned revisions; record current transitions, contracts, invariants and unresolved questions.
2. Define the smallest change that solves a systemic problem, acceptance and negative tests before implementation. Reuse existing stores and coordinators. No parallel replacement framework.
3. Implement and test focused model-free behavior, including denial and cancellation, then local full regression when a meaningful slice is ready. Do not trigger hosted CI manually. Record failures and distinguish scripted, owner-reported and reproduced evidence.
4. Run live local-model qualification only when the relevant contracts are ready; measure success, attempts, latency, interventions and provenance. Use the exact configured model; never execute generated source in contract harnesses.
5. Review evidence against the milestone exit gate; continue without routine approval pauses. Stop for genuine owner decisions, exhausted safe recovery, material architectural deviations, or required execution authorization. Never claim a pass without evidence.

## Roadmap

| ID | Work packages (ordered) | Exit evidence |
|---|---|---|
| R0 Audit and consolidation | R0.1 Pin branches/PRs and write roadmap; R0.2 map role/purpose/operation contracts, provider configuration, parsers, retries and diagnostics; R0.3 trace persisted state and admissions across initial source, review, repair, candidate recheck, failure, cancellation, restart; R0.4 inventory approvals, stale checks, execution gates, UI projection and tests; R0.5 identify duplicated behavior and root-cause evidence, target design/ADR, migration order, test/measurement thresholds and PR integration plan. | Versioned current/target diagrams, per-operation contract inventory, transition table with source links, boundary inventory, evidence-backed hypotheses, prioritized slices and explicit exit criteria. No behavioral rewrite in R0. |
| R1 Shared response reliability | R1.1 operation contract identity distinct from role; R1.2 shared typed processing/retry/diagnostic infrastructure; R1.3 capability-aware transport and schema qualification, retaining fallback strict parsing; R1.4 migrate one review/recheck contract at a time, then coordination and engineering, then remaining planning roles; R1.5 compare existing behavior and negative tests. | Each migrated contract retains parsing, semantic and authority constraints, retry ceilings, inspection budgets, cancellation, sanitized diagnostics; schema and provider capability tests; no invented authority. |
| R2 Deterministic continuation | R2.1 characterize existing MandatoryReview/Resume/admission and receipt semantics; R2.2 define explicit action/attempt identity and durable lifecycle using existing tables where possible; R2.3 resume one failed independent review/recheck without recomputing admitted work; R2.4 preserve valid receipts/work and handle stale/revoked/cancelled/restart states; R2.5 extend to remaining safe deterministic actions. | Fault-injection proves same binding, fresh authority, no duplicated side effects or skipped mandatory review; completed work preserved; exhausted retries stop; owner cancellation is not automatic resume. |
| R3 Local agent qualification | R3.1 operation-level fixtures and PowerShell entry point; R3.2 live Ollama capability and schema tests; R3.3 repeat reliability/latency/recovery tests per role/model; R3.4 report failures, limitations and recommended assignments, no automatic switch. | Repeatable per-contract reports with model identity/config, fixture and source hashes, sample counts and latency; no untrusted generated-source execution. |
| R4 Team integration and fault injection | R4.1 scripted source-only collaboration; R4.2 malformed/transport/restart injection; R4.3 stale policy/source, cancellation and duplication negatives; R4.4 live source-only collaboration and metrics. | Recoverable injected faults resume exact work within budget; zero unauthorized effects, no repeated completed work, no false receipts; separate scripted and live results. |
| R5 Minimal autonomous delivery | R5.1 objective fixture and approved spec; R5.2 live independent source/review/QA/repair convergence (G1); R5.3 existing G2/G3 and #76 qualifications; R5.4 explicit G4 owner authorization; R5.5 independently verified G5 delivery. | One genuinely verified application, exact revision and all mandatory acceptance tests through qualified execution. A source-only success is not delivery. |
| R6 Repeatable delivery | R6.1 freeze multiple distinct objective projects and run protocol; R6.2 repeated independent clean runs; R6.3 report completion, interventions, requests, time, repairs, recovery, reviewer outcomes and functional tests. | Proposed thresholds below finalized in R0; report all attempts, including failures. |
| R7 Reconcile original roadmap | R7.1 map artifacts and evidence to AET-0–11 and G1–5; R7.2 reconcile issues/PRs/docs; R7.3 resume outstanding original milestones. | No milestone silently redefined, no gate bypassed, no pass inferred from implementation presence. |

## Target architecture (proposal; audit before implementing)

```mermaid
flowchart TD
 U[Owner and Mission Control] --> O[Host workflow orchestration]
 O <--> D[Durable actions, state and evidence]
 O --> A[Six independent agent roles]
 A --> R[Operation-specific contract and shared response pipeline]
 R --> M[MAF local provider adapter]
 M --> L[Ollama]
 R --> O
 O --> V[Independent authorization and qualified execution gates]
 V --> D
```

Candidate processing phases: transport -> decode/parse -> structural validation -> domain/evidence validation -> transactional authority/admission -> persist accepted artifact. Distinguish all phases in diagnostics; no side effects before admission. Model text is untrusted. Shared machinery may orchestrate retries but must not decide domain evidence or authorization. Native schema constraints are not proof of semantic validity. Tool/inspection attempts remain independently bounded. Descriptive normalization is a separate ADR with exact operations and invariants; default remains current strict behavior.

Proposed durable action lifecycle (not existing schema): eligible -> admitted -> running -> succeeded with receipt / recoverable failure / interrupted / terminal failure. Revalidate plan, specification, architecture, source, issue/review identities, challenge, policy revision/hash, role and exact scope at admission and commit. Distinguish user cancellation from process loss. A retry links to the same logical action and fresh attempt, never fabricates a receipt or retries a completed side effect. Respect existing repair-cycle and inference capacity budgets.

## Qualification proposal, not yet approved thresholds

R0 must freeze fixtures, supported model settings, recovery budgets, definition of a run, and sampling plan before benchmarking. Proposed R6 initial target: five consecutive fully verified autonomous deliveries across at least three distinct specs, zero routine owner interventions after initial approvals, zero unauthorized actions, duplicated completed work or fabricated receipts; every required functional test passes. All recoverable scripted faults recover within the approved budget, all negative cases fail closed. Record denominator, failures, latency distributions and model-call counts; five runs are an initial engineering gate, not statistical proof of production reliability. R5 needs one verified delivery; R6 repeated deliveries. No threshold overrides G1–G5.

## Continuation protocol for future chats

Start with this roadmap and AET_STABILIZATION_STATUS.md. Verify actual branch/PR heads; never assume old chat state. Resume the first unchecked work package; read linked code and evidence. Update status with exact SHA, changed files, actual validation, unresolved issues and next action. Preserve historical records. No repeated requests to proceed; only ask when an actual owner decision or owner-host evidence is required.
