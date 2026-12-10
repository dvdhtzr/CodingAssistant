# D12.3 — Deterministic evidence-grounded causal investigation

Status: approved scope; first model-free implementation increment pending owner validation.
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

## Limitations and remaining gates

This increment produces conservative syntax-based candidates. It is not a
complete lexical binding resolver, JavaScript control-flow graph or
interprocedural abstract interpreter. Dynamic handlers, closures, aliases,
computed selectors, shadowing, unsupported template expressions, intervening
calls and general data flow remain unresolved; named call syntax and source
order cannot prove execution. Requirement-to-handler wiring is candidate
evidence, not a fully resolved event path. The observation schema is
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
