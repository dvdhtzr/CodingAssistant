# D12.3 — Deterministic evidence-grounded causal investigation

Status: owner reported foundation pass at 9b47ec66fa78506d0d0c51a0d6e5452015e94d56;
owner reported independent readback pass at b4a2734181630eb416dd4d534971be0b5485a640;
owner reported requirement tracing pass at 64f9b336e1b0d8d41b17296bfd1f02894bb05933;
owner reported causal commission controls pass at b06d687dfbf7fc0283896e19eccc52618341b3e5;
owner reported persistent receipt pass at 69dcf4614943fa580b1f9c1165b261f65c5e5b01;
owner reported owner preparation pass at 3e12ecaad94c04b9c835712f2ed4b060ca2b7174;
owner reported provider wire pass at 2e913e6dfb52884bbbfd056ebd7765afff229ffe;
owner reported exact prompt pass at 4e480a0934e01c87bd2610fc5afe64253855c327;
owner reported receipt-bound dispatch pass at 8aa95d6791966fabf86aa6918f4c4f552e4b3065;
owner reported cohort preflight pass at d66e90c23fbc76dcee6c29bbb2be6ea0d908c2e3;
owner reported cohort orchestration pass at fa66b7d407ed989551e1652861c23614201b00c2;
owner reported owner entry pass and authorized actual cohort at 17b965ef4d8ee2f310633f203032d4b255ea5a2c;
actual cohort terminal V8_D12_ACTUAL_CAUSAL_REVIEW_REQUIRED reported;
independent actual readback increment pending owner validation.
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

## Persistent causal receipt increment

The owner-host adapter now has a read-only EF Core receipt reader against
the existing inference lease and activity tables. Bind the project and
canonical historical lease snapshot into the commission; reject historical
lease reuse, changed or missing baseline rows, duplicate references, missing
receipts and any lifecycle other than the exact host-observed start and
response-accepted pair in sequence. Reuse the D12 exact lease validator for
the actual slot, role, source, model and response digest. Baseline capture
rejects active leases. The receipt reader performs its checks in a database
transaction; the commissioning wrapper checks baseline before admission,
record and readback.

The new model-free test uses an isolated real SQLite host with a no-inference
chat factory. It creates synthetic lease lifecycle events through the existing
transactional store, exercises correction and terminal readback, reopens the
host, and rejects a missing event and altered historical row in disposable
fixture data. No historical owner database is written. No actual inference
or production dispatch is enabled. The owner harness requires
V8_D12_CAUSAL_PERSISTENT_RECEIPT_PASS.

This remains owner-local qualification infrastructure, not a production
collaboration scheduler. The fixed owner evidence directory, independently
reconstructed historical binding and live preflight still need integration;
the fixture does not establish protection against concurrent external edits
between database and filesystem operations. Separate actual-model authority
remains mandatory.

## Owner causal preparation increment

Locate the exact consumed D12.2C actual-validation file by the SHA-256 in
the accepted readback, validate the actual report and database hashes, and
refuse database sidecars. Rebuild the accepted historical live binding and
the frozen source and assertion catalog. Copy the retained SQLite database
into private validation storage; use a no-inference host to independently
check all sixteen historical lease/response identities without changing
the original. Capture a fresh historical baseline from that copy.

Prepare seven distinct criterion bindings and initial assignments with
the historical model pin, schema digest, exact source, catalog and baseline.
The maximum prospective budget is three rounds per criterion (21 total).
The fixed future commission root is keyed by the historical live digest,
not by a commit or a new report directory. Any existing root blocks new
preparation; preparation itself never creates it. All historical inputs
are rehashed and the new report is write-once in private validation storage.

The owner harness requires V8_D12_CAUSAL_OWNER_PREPARATION_PASS. This is
an offline preparation report, not an actual-model authorization preview:
authorizationReady and authorizationConsumed remain false. The retained
model/server identity is a historical pin, not current Ollama inventory
verification. The future provider adapter must bind exact prompts and
schema, verify the current model/server, reconstruct the preparation,
protect the fixed root and consume separate explicit authorization before
any inference. This does not yet integrate production collaboration jobs
or resolve semantic sufficiency. No generated application is executed.

## Schema-constrained provider wire increment

Relocate the exact selection schema to the shared Application layer so
CodeAtlas and Agents use one definition without introducing a new project
dependency. Append a distinct causal evidence selection purpose, leaving
the old purpose values and generic D12.2C wire format unchanged. Use only
the existing loopback HTTP transport, non-streaming, thinking disabled,
no tools, zero temperature and bounded generation (12,288 output tokens,
32,768 context tokens). These are provisional ceilings for the bounded
selection schema, not a measured local-model capacity recommendation.
Reject incomplete, non-stop and tool-bearing replies; retain exact response
text for independent assignment-bound parsing. A transport-accepted answer
is not a schema or semantic acceptance.

The generic AgentInvoker rejects this purpose before lease admission,
including its receipt-bound entry point, until a separately qualified
owner-only dispatch path exists. No HTTP route, job scheduling, inference
admission or production execution is enabled by this change. Fake HTTP
handler controls verify request and response shape; the owner harness also
runs Agents and Architecture tests and requires byte-identical reproduction
of the previous accepted owner preparation, including the schema digest.
Expected marker: V8_D12_CAUSAL_PROVIDER_WIRE_PASS.

Exact evidence prompt construction, prompt budget validation, current
model/server preflight, owner-specific dispatch and independent semantic
adjudication remain to be implemented and validated. No actual-model
authorization is requested by this model-free increment.

## Exact evidence prompt increment

Construct deterministic system instructions and separate canonical JSON user
messages from the independently reconstructed assignment, exact criterion,
evaluator case, complete retained source files, deduplicated exact line
references and selected observation metadata. Treat all source and evaluator
text as untrusted data. Corrective prompts derive omissions from host
readback of prior retained responses, not from prior model instructions.
Refuse terminal, invalid or over-budget inputs rather than truncate source
or omit evidence. Use conservative bounds of 16,000 characters per message,
42,000 total UTF-8 bytes and 24 user messages; these are preflight bounds,
not a measured tokenizer or local-model performance qualification.

The owner preparation output remains unchanged. Write a separate private
prompt manifest for all seven criteria, binding the exact initial prompt
digest and two synthetic full-omission correction scenarios per criterion.
These synthetic hashes are budget controls, not actual future correction
prompt identities or inference receipts. Actual corrective prompts must be
reconstructed from the exact preceding authenticated receipts. The harness
retains all prior gates, checks byte-identical preparation, and requires
V8_D12_CAUSAL_PROMPT_PASS.

No actual inference, source execution, owner claim or production dispatch is
enabled. Live model preflight, receipt-bound dispatch and semantic review
remain separate gates.

## Receipt-bound owner dispatch increment

Extend the owner qualification admission with the exact reconstructed
prompt digest. Readback rebuilds that prompt from authenticated preceding
receipts, and rejects changed admission identity. The private owner-test
adapter requires an in-process claim, current evidence callback, baseline
lease verification, unused reference and pinned model digest. It sends
the exact system/user messages directly through the existing local
OllamaChatClient, using the real InferenceGate for transactional lifecycle
events and receipt identity. Direct transport avoids additional agent
instruction injection. Recheck evidence and model before completing the
lease; retain the accepted bounded response before protocol parsing.
The generic production AgentInvoker remains blocked for this purpose.

The new isolated host control supplies a fake HTTP handler and fixture
model catalog, checks the exact wire messages for initial and corrective
rounds, durable lease counts, wrong prompt, stale evidence, absent claim,
terminal and reopened-session rejection. It does not contact Ollama or
create an owner claim. The harness requires V8_D12_CAUSAL_DISPATCH_PASS.

This is still qualification-only infrastructure: the current-evidence
callback is synthetic, the live model/server preflight and fixed-root
cohort authorization are not connected, and database/filesystem checks
are not one atomic transaction. Before actual dispatch, independently
bind the accepted preparation and prompt manifest, isolate the exact
database, verify historical files and current inventory/version, and
consume separate authorization at the fixed root. No production scheduler
or generated-source execution is enabled.

## Fixed-root cohort preflight increment

Reconstruct the accepted preparation and prompt manifest byte for byte
against the validated receipt-bound dispatch milestone. Bind the new
commit, exact dispatch validation hash, preparation, prompt manifest,
historical database, model digest, server version, all seven criterion
binding and initial prompt identities, and the 21-round maximum into a
new cohort binding. Check the current local Ollama inventory and version
with metadata GETs only; mismatches stop qualification without inference,
model substitution or installation.

The private cohort claim controls reuse the write-once ledger at the
historical-live-digest-keyed root. Wrong confirmation, changed bindings,
unknown or mismatched slots, existing/torn roots, changed claim bytes and
reopened session attempts fail closed. Tests exercise only disposable
fixture roots. A root claim is not production or repair authority.

Owner preflight produces a separate private report with authorizationReady,
authorizationConsumed and actualInferenceRequested false. It never creates
the real fixed cohort root. The expected marker is
V8_D12_CAUSAL_COHORT_PREFLIGHT_PASS. The live cohort entry point must still
be implemented, including per-round current evidence checks, exact claim
consumption, isolated host and bounded orchestration, before an actual
authorization preview can be issued. Metadata pin matching is not proof
of provider performance or hardware capacity; no same-account hostile
process or atomic cross-store guarantee is asserted.

## Bounded cohort orchestration increment

Compose the fixed-root cohort claim with exact criterion commissions.
Require all criterion bindings and initial prompt digests before claim,
the historical lease baseline and an empty new-lease set. Process the
pinned criteria in deterministic order, with one to three rounds each,
bounded by the aggregate authorized budget. Check the root claim, current
evidence callback and baseline during dispatch. Reconcile all newly
persisted project lease references against accepted rounds between calls,
and independently reconstruct every completed criterion before writing
a terminal cohort result. Exhaustion remains unresolved, not success of
semantic review. A malformed response retains the admitted receipt and
stops the whole cohort; no automatic replay or later criterion admission.
A failure terminal records only bounded status metadata. A crash or
failure writing terminal evidence still leaves the consumed root intact.

The simulated transport control exercises both a mixed complete/exhausted
cohort and malformed response stop, using actual isolated SQLite leases
and a fixture model catalog. No actual model requests are made. The
harness requires the earlier preflight evidence, reconstructs preparation
and prompt bytes, compares all preflight binding fields except the new
commit, and checks current Ollama metadata only. Expected marker:
V8_D12_CAUSAL_COHORT_ORCHESTRATION_PASS.

The coordinator remains private to the qualification harness. A live
entry must still reconstruct and bind the accepted validation, verify and
isolate the historical database and hold the owner-private current
evidence boundary through dispatch. Separate exact owner authorization
is required. Independent semantic adjudication and production collaboration
remain outstanding. No atomic filesystem/database transaction or
protection against malicious same-account processes is asserted.

## Exact owner entry and actual authorization preview

Reconstruct the accepted orchestration report, preparation, prompt
manifest and historical inputs from retained hashes. Bind the current
commit, prior orchestration validation/report hashes and historical
input manifest into a distinct owner-entry digest. Check the exact
Ollama server and model pins using metadata requests. Copy the historical
database into a new owner-private directory and verify the baseline lease
set and absence of queued/admitted/running jobs, repair authorizations
and pending native cleanup. The qualification host has a no-inference
factory; preview mode does not call the cohort coordinator or create the
fixed claim root.

The validation launcher parse-checks the separate actual launcher and
requires V8_D12_CAUSAL_OWNER_ENTRY_PASS before presenting the exact
confirmation. The actual launcher requires that accepted validation,
the identical entry digest, exact owner-supplied confirmation, clean
pinned repository and absent fixed claim root. It rebuilds the isolated
host and checks all pinned evidence and model metadata before and
during dispatch. Only the private adapter uses a real loopback client
for the pinned model and purpose; the host's generic factory remains
blocked. Before dispatch, retain the isolated database path and intent;
after consuming the fixed-root claim, write an immutable owner-entry
link to the validated authorization. The successful terminal status
requires independent semantic adjudication. A failure preserves the
root, intent, leases and receipts, without replay or source changes.

Actual authorization must be separately supplied after local validation.
The preview is model-free and the live path is not yet qualified against
an actual model. No inference, generated-source execution, repair or
production promotion is requested by this increment. Historical input
hash checks do not constitute a cross-store atomic transaction or
defense against a malicious same-account process. A separate readback
and semantic adjudication stage remains required.

## Independent actual causal cohort readback

After the owner-reported actual terminal marker, read the exact consumed
entry identity 8e582b159e72b8400321e691a214e30a8ab9e4602d5f611958d0e465032bce3a.
Do not reuse the preview harness or invoke the live entry. The separate
Read-V8D12CausalCohort launcher checks the clean pinned repository and
requires an exact actual validation path. The readback authenticates
the accepted preview, orchestration, historical input manifest, fixed
root claim, owner-entry link, intent and terminal outcome, and requires
all historical hashes unchanged. Copy the actual isolated database
into a new private inspector with no inference factory. Reconstruct each
criterion and prompt, admission, raw response, selection, omissions and
persistent lease/activity evidence, compare the terminal readback
digests, and reconcile all new project lease references with unique
retained receipts. Check exact expected ledger files and unchanged
ledger/file hashes. A retained response cannot promote semantic status.

The separate private packet retains source, evaluator projection,
observation references, raw model responses, assignment, receipt and
selection identities and independently reconstructed checks. Report
selection-complete and exhausted criteria separately. Both still
require independent semantic adjudication. The marker is
V8_D12_ACTUAL_CAUSAL_READBACK_PASS. No live provider metadata or inference
calls, new authorization, generated application execution, source
repair or production promotion are required. The actual database hash
is first observed at readback (not a previously pinned whole-file
digest); integrity is additionally checked through retained baseline
and receipt identities. This does not attest to every unrelated row
or defend against a malicious same-account process.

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
