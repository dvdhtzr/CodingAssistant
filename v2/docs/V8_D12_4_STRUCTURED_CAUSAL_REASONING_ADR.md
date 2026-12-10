# D12.4 — Structured causal reasoning and adaptive investigation convergence

Status: owner reported foundation PASS at 72d8556a3b22ac120c74c9099e400459dbc7128c;
D12.4B structured review contract pending owner validation.
Baseline: 6f3e23b9a91d6052572dae090728cb06bd39205d.
Successor branch: feature/v8-d12-4-structured-causal-reasoning.

## Decision

Preserve D12.3 source, raw responses, receipts, consumed entry, independent
readback and criterion classifications. Add a separate, application-independent
causal reasoning projection. A complete selection of IDs is not an explanation
of cause and effect, and neither candidate relationships nor reviewer agreement
are runtime verification. No prior authorization is reusable.

## First increment

* Reconstruct the exact D12.3 source catalog and behavioral projection for
  each failed criterion. Retain original observation identities.
* Add candidate cause/effect edges between missing literal state transition,
  empty-state guard, guarded downstream read and conditional state loss.
  Distinguish primary, conditional and independent defect candidates from
  supporting observations. Each proposed edge has an explicit condition and
  shared exact evidence references. These are conservative hypotheses; common
  evidence and lexical source order cannot prove reachability or binding.
* Keep literal linked declaration counterevidence distinct. It can refute
  literal absence, not establish runtime lookup success.
* Plan targeted correction from separately supplied semantic findings with
  explicit rationale, issue type and target-specific evidence. An empty finding
  set still requires independent adjudication. Do not infer sufficiency from
  evidence ID coverage. Require strict reduction of unresolved target/issue
  pairs, not changed wording. Stagnation requests reviewer escalation; three
  rounds exhaust the offline plan. No escalation dispatch or model substitution
  occurs. These initial bounds are conservative policy defaults pending
  qualification, not measured model limits.
* Run the old and new CodeAtlas controls and a frozen owner-private regression
  using the accepted D12.3 readback packet. Reparse raw responses with the
  unchanged D12.3 protocol, reproduce readback digests and statuses, check
  unique receipt identities and all seven criteria, and assert new hypotheses
  remain non-authorizing. The Calculation Journal fixture is used only in the
  retained regression, not the production projection.
* The launcher pins branch, commit, origin, exact allowed delta, accepted
  readback and packet hash, actual report/database and ledger file hashes.
  It does not execute generated source, contact Ollama, consume authorization
  or run the actual cohort. It snapshots the existing ledger for preservation;
  it does not independently authenticate the complete historical ledger again.
  The previously validated D12.3 readback remains the trust boundary.

Expected owner marker: V8_D12_STRUCTURED_CAUSAL_FOUNDATION_PASS.
This is a foundation gate, not D12.4 completion or semantic sufficiency.

## Remaining increments

1. Define a bounded structured causal reviewer response contract with explicit
   cause/effect explanations, condition and counterevidence dispositions.
   Independently reconstruct relationships and reject unsupported implications,
   classification contradictions, missing disposition and unjustified claims.
   Distinguish structurally valid output from independently adjudicated truth.
2. Bind proposed reviews and independent adjudication to exact prompt/response,
   source, criterion, evidence and reviewer identity. Validate against frozen
   raw D12.3 responses and generic adversarial fixtures. Never reinterpret the
   historical criterion classifications.
3. Connect correction planning to the existing durable receipt/commission
   infrastructure in an owner-only, model-free simulated harness. Bound
   corrective rounds and reviewer escalation separately, stop on stagnation,
   preserve failed and interrupted sessions, and require fresh authorization
   for any future actual inference. Generic production dispatch remains disabled.
4. Qualify exact owner-local preparation and independent readback before any
   new actual-model preview. No actual authorization is requested now.

## Reviewer evaluation

A larger or reasoning-specialized local model may help if the failure is
incorrect causal inference rather than missing evidence, ambiguous task
contract, or unsupported static analysis. Size alone does not demonstrate
superiority, and a larger model could increase latency, context pressure and
CPU offload. Keep the historical model pin unchanged. First construct a
frozen, blind semantic evaluation set from the retained source and response
failures, including generic controls for conditional reachability, unsupported
claims and counterevidence. Predeclare expected verdicts independently of
the candidate model; compare primary/conditional classification accuracy,
unsupported causal claims, counterevidence scope, corrective convergence,
latency, memory and output validity. A comparison requires a separately
approved local-only inference authorization with explicit model/digest and
server pins; no paid tokens, downloads, actual inference or substitution are
part of this increment. The stronger-reviewer question is empirically
unresolved until that comparison is authorized and performed.

No runtime qualification, product acceptance, repair admission, manual
candidate repair or production execution is allowed by this ADR.

## D12.4B structured response contract

Introduce a separate shared response schema and strict independent raw JSON
parser, with no change to the D12.3 selection wire contract. Reconstruct the
source/evaluator snapshot for each check. Bind the response digest to that
snapshot, require unique assigned observations and exact directed edge
identities, cause/effect explanations, explicit condition and disposition,
and source references constrained to each item. Require counterevidence
disposition limited to refuting missing literal declarations or unresolved
applicability, with an explicit statement of remaining uncertainty.
Reject duplicate/unknown properties and IDs, cross-item evidence, reversed
relationships, invalid dispositions and any extra authority properties.
Report missing items, classifications inconsistent with the reconstructed
candidate, changed conditions, unresolved hypotheses and incomplete evidence
as targeted diagnostics. An empty candidate graph fails closed. Cap each
collection at 128 items, explanation fields at 2048 characters, and raw
response at 256 KiB; overflow rejects rather than truncates. These are
provisional structural bounds, not a qualified provider token budget.

The structural check does not prove natural-language truth: a nonempty but
misleading explanation can still pass. The synthetic complete response is
therefore only eligible for independent adjudication, never semantic
sufficiency. Edge-specific diagnostics may share a node/issue pair; do not
feed them directly into the node-level adaptive planner. D12.4C must bind
independently adjudicated explanation quality and normalize corrective
obligations without losing edge identity.

Generic controls exercise missing explanations, reversed edges, condition
changes, primary/conditional misclassification, incomplete coverage,
unresolved counterevidence, runtime overclaim dispositions, duplicate and
invented IDs, stale snapshot and forbidden authority fields. The frozen
owner regression independently reconstructs each original D12.3 readback and
requires every original selection-only response to fail the new contract.
No historical response is rewritten or reclassified. The new launcher
requires the accepted D12.4A validation and identical retained readback
and packet hashes, then reruns model-free format, build, CodeAtlas and
frozen regression checks.

Expected marker: V8_D12_STRUCTURED_CAUSAL_REVIEW_CONTRACT_PASS.
No model call, provider wiring, new claim, repair, generated application
execution or production promotion is introduced.
