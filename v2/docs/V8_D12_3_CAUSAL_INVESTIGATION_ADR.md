# D12.3 — Deterministic evidence-grounded causal investigation

Status: owner reported foundation pass at 9b47ec66fa78506d0d0c51a0d6e5452015e94d56;
owner reported independent readback pass at b4a2734181630eb416dd4d534971be0b5485a640;
owner reported requirement tracing pass at 64f9b336e1b0d8d41b17296bfd1f02894bb05933;
fourth model-free owner commissioning control increment pending owner validation.
Baseline: 472eb025f74a8a59ebd35f7c6dc4775615bbe356 (D12.2C).
Successor branch: feature/v8-d12-3-causal-investigation.

## Decision

Treat failed evaluator criteria, source observations, semantic hypotheses,
independent semantic review and authorization as separate evidence classes.
Do not reinterpret historical D12.2C classifications or responses, replay a
consumed lease, mutate retained source, or qualify runtime from a static
projection. Source evidence is untrusted data.

## Implemented foundation

* Use the existing InvestigationEvidenceContext and CodeAtlas graph and ECMA
  lexer. Bind exact source lines, including original file digest, to host
  reference IDs and the retained context. Reuse graph-backed markup references.
* Collect bounded lexical facts for named function syntax, calls, literal
  dispatch branches, writes, return guards, switch cases, template identifier
  reads, event bindings and literal markup IDs/labels. Retain diagnostics.
* Relate trusted behavioral assertion steps to candidate dispatch branches,
  guarded empty state, unhandled literal switch action, prior empty write
  before a downstream template read, and consecutive actions with conflicting
  sentinel/guard state. Literal linked markup is positive counterevidence to
  claims of missing IDs; absence of a declaration is never proof of absence.
* Bind selection-only schema and exact observation IDs to the assigned
  criterion, catalog, assertion projection and round. Independently
  reconstruct assignments from source and assertions; reject unknown IDs,
  duplicate fields, extra authority properties and stale assignment bindings.
  Return omitted candidates and counterevidence. Plan no more than three
  rounds; a plan is not an inference admission.
* Keep all authority outputs false. Completion of candidate selection is only
  readiness for independent semantic review, not semantic sufficiency.

The production analysis is application-independent and contains no calculator
labels, variable names, expected answers or fixture-specific branches.
The existing pinned Calculation Journal behavioral projector is used only
as the evaluator adapter for the retained regression. Generic alternate
fixtures and negative controls exercise the same production projection.

## Frozen regression and preservation

Use the owner-private independent-semantic-review-packet.json as read-only data.
The accepted D12.2C report binds the packet digest. Expected context digest:
daa86cd617eb7b10ac8dedf6b5f92c006954ef5890dca292e7658edc114c78fa.
All 16 accepted transport rounds, two protocol-accepted rounds, and zero
resolved rounds remain historical. The exact three file digests are pinned in
the owner test; no private response or generated candidate is committed here.

The owner harness checks origin, branch, exact commit and permitted delta;
rejects pre-existing qualification overrides; verifies the accepted readback,
report and packet hashes; runs formatting, build, static CodeAtlas tests and
the previous model-free host-bound control; rechecks input hashes and worktree.
It does not run a browser, execute retained candidate source, contact Ollama,
modify prior ledgers, commission repairs, or approve coverage.

## Independent readback increment

Reconstruct the entire bounded corrective sequence from the retained source,
trusted assertion projection and raw host-recorded responses. Bind each
response digest, assignment digest and receipt identity; reject stale,
out-of-order, duplicate-receipt, post-terminal and over-budget rounds.
Independently reparse the raw response and recompute omissions rather than
trusting a caller-provided check. A complete selection only queues semantic
review. Exhaustion remains unresolved. Every returned observation includes
exact host-generated source references and is classified as lexical hypothesis
or literal linked declaration, never runtime verification.

For a claim of missing literal markup, require a matching exact ID lookup,
literal script link and declaration in the specific linked markup path.
An unlinked file, unknown ID or unsupported syntax is not proof of absence.
The regression verifies the three retained DOM IDs and all seven criteria.
The owner harness requires the new readback controls and emits
V8_D12_CAUSAL_INDEPENDENT_READBACK_PASS; prior reports are unchanged.

Receipt identities here must come from a trusted host record. This offline
service does not authenticate a lease, create receipts, dispatch inference,
persist a ledger or enforce uniqueness across separate sessions. The tests
use synthetic responses, not historical actual responses as new admissions.
Independent semantic sufficiency remains a separate gate.

## Requirement tracing increment

Recognize bounded token patterns for button-collection click callbacks that
forward direct textContent and document keydown callbacks that forward event.key.
Bind repeated callback identifiers and the actual forwarded variable, named
call, declaration and literal branch to exact source references. For a click,
also require a preceding literal button collection declaration and an exact
linked HTML button with matching direct text and aria-label. Do not match an
unlinked page, mismatched text, different argument, or unrelated callback.
This is a deliberately narrow syntax adapter, not full event resolution.

Identify source-order candidates where an empty-state return guard precedes a
downstream call with a template read of that state. The later read is
conditional on passing the guard; its defect is not evidence of execution.
Retain previous observations and their lexical-hypothesis classification.
The regression checks mouse and keyboard traces and the guarded downstream
read on the frozen source, with generic positive and negative controls.
The owner harness requires the tracing test and emits
V8_D12_CAUSAL_REQUIREMENT_TRACING_PASS.

No actual inference or repair admission is added. Earlier catalog/assignment
digests belong to their historical implementation revision and must not be
reinterpreted as new actual-model admissions.

## Causal commissioning control increment

Reuse the existing owner-host BoundedCommissionLedger and D12 persistent
InferenceLease receipt validator. The new owner-host adapter binds a claim
to the historical readback hash, exact context, catalog and assertion
projection, criterion, project, source, model name/digest and response schema.
A fresh round has a distinct reference ID and write-once admission. Only the
original claim instance may admit or record. A reopened instance can read
back complete receipts but cannot resume work; an incomplete admission blocks
continuation. Reconstruct prior rounds and require exact persisted lease
identity, accepted state, project, role, reference, source, model and response
digest before advancing. Persist the accepted transport receipt before
parsing, so malformed responses cannot be retried under the same admission.

The synthetic owner-host control tests claim mismatch, reopened claims,
incomplete admission, active/tampered/wrong-round receipts, duplicate writes,
bounded correction and terminal state. The host adapter uses an in-memory
lease-reader fixture for the new control; the existing D12 persistent receipt
validator is reused unchanged. It is not a live database integration or
production collaboration dispatch. No actual model call, endpoint, schema
provider wiring, job admission or source mutation is added. The future live
adapter must use the exact trusted database query, an owner-fixed directory
keyed by retained evidence (not a random run), verify historical artifacts
and model pins, and obtain separate owner authorization. No authorization is
created or consumed by running these synthetic tests against temporary data.

The owner harness now requires V8_D12_CAUSAL_COMMISSION_CONTROLS_PASS.

## Limitations and remaining gates

This increment produces conservative syntax-based candidates. It is not a
complete lexical binding resolver, JavaScript control-flow graph or
interprocedural abstract interpreter. Dynamic handlers, closures, aliases,
computed selectors, shadowing, unsupported template expressions, intervening
calls and general data flow remain unresolved; named call syntax and source
order cannot prove execution. Requirement-to-handler wiring now has narrow exact forwarding traces but remains
candidate evidence, not a fully resolved event path. The observation schema is
defined and independently parsed, but has not been wired into Ollama or a
durable successor lease coordinator. The bounded correction planner does not
dispatch or persist actual model rounds. Independent semantic sufficiency,
durable correction convergence, source-quality/collaboration integration and
non-replay controls for new actual-model rounds remain to be implemented and
qualified. Do not label this foundation pass as D12.3 completion.

After owner-local foundation validation, improve scope/control-flow precision
and connect new investigation work to the existing source-quality and
autonomous collaboration interfaces without changing historical adjudication.
A separately authorized actual-model successor must bind the new schema,
projection, exact source, model pin, fresh slots and durable receipts; no
prior claim may be reused. All execution-promotion safeguards remain intact.
