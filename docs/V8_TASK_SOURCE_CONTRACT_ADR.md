# D5 — Contract-Aware Engineering and Bounded Corrective Feedback

**Decision:** owner-approved on 2026-12-08; implementation pending exact-commit owner-local validation. D5 does not authorize any inference or actual commissioning.

## Context and evidence

D3 preparation was owner-validated at `cdd5ed441b3acced1a1b4f0524741b6c83975744`. D4's subsequently commissioned positive candidate generated and saved source but the mandatory independent diagnostic rejected it: `SOURCE_CONTRACT_VIOLATIONS`, `NATIVE_DISPLAY_OUTPUT_REQUIRED`, `NATIVE_HISTORY_SECTION_REQUIRED`. D4 stopped before the negative scenario; the commission authorization is consumed. The failure establishes that the earlier linked-asset/complete-source checks were insufficient to enforce these particular literal requirements, not that runtime behavior was tested or that a model is intrinsically incapable. See the coordinated roadmap for the evidence provenance. Historical plans, candidates, diagnostics, consumed authorizations and lineage remain immutable. Do not resume D4 or commission a new cohort under D5.

## Boundary investigation

- `SoftwareEngineerAgent.TryCandidate` validates parsed complete-file changes and already supplies deterministic correction reasons to the legacy agent pipeline and `NativeEngineerLoop`. Preserve the existing three response attempts, consultation limits, transport, source excerpt limits and deadlines. No second retry policy.
- `EngineeringRunHandler` saves through `EngineeringRunState.CompleteTask` inside the store's update transaction. The qualified native commit also calls that same domain transition after its separate scope/lease validation. Enforce the contract there against authoritative plan and source, independently of the model-facing result.
- Task completion is sequential and immutable under an exact approved plan. Validate the projected source with the current and every earlier task's declared constraints; later constraints are not due yet. Reject before files, source-write provenance, Atlas ledger or completion are added. Rejected transport/validation rounds are not source-write receipts.
- Existing OperationalTrace, rejection events and Observatory decision parser carry bounded categories; no new privileged or protected-capture channel is required.

## Decision: versioned opt-in declarations

Use the existing immutable approved outline's bounded `TestStrategy` entries for explicit, versioned declarations. This avoids a schema or persisted-plan hash format change, and does not change historical plans that contain no declaration. The exact approved plan hash binds the declaration, task ID and 1-based acceptance-criterion ordinal. The literal source check is supplemental to the acceptance criterion, never a mapping or proof of its behavior. No automatic semantic extraction from arbitrary natural language. Selection requires a new explicitly approved plan; no model output can select or change a contract during implementation.

One declaration per line, at most 16 in the already bounded 8 x 300-character strategy entries:

```text
Task source contract: v1|task-id|criterion-ordinal|relative-html-path|tag|id/aria-label/text|literal
```

The reserved prefix is exact; malformed namespace entries, versions, selectors, paths, criterion references and duplicates fail closed. Version 1 is supported only for static-web architecture. The version dispatch and generic rule evaluator are the extension point: add new explicit versions/rule families without silently modifying v1 or retroactively reinterpreting existing approved plans. No dependency or runtime adapter is added.

Examples of prospective declarations for a *new* reviewed plan (not changes to the retained D4 plan):

```text
Task source contract: v1|arithmetic|1|index.html|output|id|display
Task source contract: v1|history|1|index.html|section|aria-label|Calculation history
```

Other products can declare unrelated elements, paths and literals in exactly the same format. The domain/agent never special-case those product values. Criteria can have multiple declarations and one strategy entry can contain multiple lines; unrelated strategy text remains unchanged. Exact task/criterion mapping and sufficiency of any future set must be reviewed before a new actual qualification; these examples are not a complete evaluator contract.

## Deterministic checking and correction

Version 1 validates literal balanced HTML in the complete projected file set, preserving case-insensitive replacement identity and exact retained path case. The declared tag and literal selector must match exactly one active lexical element. The scanner excludes comments, raw-text elements, foreign/inert subtrees and explicit hidden markup. Attribute names/tags are case-insensitive, values exact; text requires unnested direct trimmed literal content. Ambiguous/unsupported tokenization or regex timeout rejects. This is deliberately conservative and can reject otherwise browser-valid shorthand or complex markup. It is not a general HTML5 parser, DOM renderer, accessible-name computation, CSS visibility check, JavaScript analysis, sanitizer, build check or browser verification. Independent frozen source diagnostics, QA, coverage, runtime and acceptance gates remain mandatory.

At each eligible task, append the bounded approved obligations to the existing integration-requirement message. Failed candidates use the existing correction callback with the single stable category `TASK_SOURCE_CONTRACT` and the first deterministic, plan-derived hint. The hint cannot contain rejected candidate text. Retries regenerate complete JSON/file replacements; budget is unchanged, exhaustion is task failure, and no partial source is saved. Prior source excerpts and all existing linked-app, completeness, safety, inference and promotion policies remain unchanged. This is initial task generation; existing exact authorized repair protocols are not altered by D5.

Host-side revalidation recomputes the projection using transaction-current source and exact approved plan before mutation, including the qualified path. Observatory exposes the normal validation rejection/category, correction appended, retry flag, attempt, and acceptance or stop; ordinary operational events do not carry rejected text or hint literals. Existing linked-asset and placeholder rejection categories are also recognized by the frontend.

## Model-free validation and next gate

Scripted tests cover legacy and native streaming/nonstreaming correction, exhaustion and no fourth attempt; future-task deferral, prior-task regression, unchanged-file and path-casing behavior; malformed/unknown/duplicate declarations, spoofing via comments, scripts, templates, raw text, hidden/foreign content, duplicate or ambiguous markup; both exact D4 missing literal shapes in an inert synthetic fixture; independent domain and real TestHost refusal of bypassed validation; accepted-only source/provenance/ledger writes; failed task/restart no replay; metadata-only Observatory decisions and frontend allowlisting. Existing full backend and frontend regressions cover legacy behavior, recovery and historical policy controls.

Run `Test-V8TaskSourceContract.ps1 -ExpectedCommit <exact D5 head>` on the owner Windows worktree. It requires a clean exact local/origin branch, a bounded D3-to-D5 diff, no inherited CA_ opt-ins, format verification, build, named passing D5 tests, full backend, EF model consistency, locked frontend install/unit/build/browser and clean final worktree. It writes stage logs and a unique private JSON evidence report. Expected `V8_TASK_SOURCE_CONTRACT_PASS`; no model inference, commission, candidate execution, runtime qualification, product acceptance or production execution. This marker will mean model-free validation only. No such test result is claimed from implementation alone.

D6 actual-model qualification is a later separately authorized gate with fresh exact identities, reviewed declarations and fixed inference budget. S5 remains separate. Preserve D4's consumed binding and all historical evidence. No merge, execution promotion, evaluator repin, or generated execution under this ADR.
