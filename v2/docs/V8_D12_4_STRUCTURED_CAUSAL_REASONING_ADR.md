# D12.4 — Structured causal reasoning and adaptive investigation convergence

Status: owner-approved implementation; first model-free foundation pending owner validation.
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
