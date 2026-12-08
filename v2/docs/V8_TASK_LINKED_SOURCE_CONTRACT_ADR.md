# V8 task-time linked-source contract and exhausted cohort disposition

Status: source-only implementation prepared; fresh cohort commissioning pending explicit decision.

## Evidence

At dd64fd6ff9d19d426d2213bf01a15800370ba062, owner reported 1,398 successful backend tests, zero failures, 36 skipped and no pending EF model changes. Replacement preparation resumed source e449aca682906050804a856769ab3291 and confirmed source provenance readback. It exhausted its existing positive generation budget with STATIC_SOURCE_PREFLIGHT_HAS_FINDINGS / MISSING_LINKED_ASSET, stopping at positive:GenerationBudgetCheck. This is an actual source compatibility failure, not a runtime or transport failure. The report identifies the missing-asset category, not the exact referenced path; the latter must be obtained from the retained inert source package. Do not infer a particular missing filename, reset the generation counter, or commission a fourth run under the old cohort.

## Decision and scope

The current initial-generation agent prefers one focused complete file per task. That is ordinarily useful, but is insufficient when a project requires an internally linked multi-file deliverable. A task can currently be saved even when it references an unsaved asset. Correct the problem at the task boundary, using a versioned, opt-in approved-plan source contract. It is not a runtime policy, an automatic repair grant, or a change to existing approved plans.

- Exact approved plan TestStrategy marker: Source contract: static-web-linked-app-v1. Only the static-web profile uses this contract. Existing plans have no marker and retain their existing behavior.
- Candidate projection uses the exact retained source plus complete proposed changes, with the same case-insensitive replacement semantics as the durable writer, retaining existing path spelling. Require exact root index.html/app.js, one HTML file, only supported file extensions, all local script and stylesheet links resolved with exact case, all JS/CSS files linked, no inline script bodies. Validate within existing file and character bounds. A conservative lexical check only, not a general HTML parser or security boundary.
- Shared deterministic validation in initial SoftwareEngineerAgent.TryCandidate (also used by native initial engineer) before acceptance and EngineeringRunState.CompleteTask before any file mutation. Existing model attempts and source authority limits remain. Return a bounded constant retry hint; no source text or paths in the persisted rejection category. No new shell, file, network, compile or execution privileges. Existing policy constant and frozen evaluator remain unchanged.
- Regression controls cover exact/relative paths, wrong case, missing stylesheet, external reference, inline script, duplicate link, no mutation on rejection, later task preserving prior files, and unchanged old-plan behavior. Local compile/regression validation still required. The optional lexical gate cannot prove all restricted markup, syntax or behavioral compatibility; retain the frozen source preflight, full source/provenance checks, QA, exact owner authorizations and runtime isolation independently.
- The old replacement cohort remains exhausted and unqualified. Before commissioning a new cohort, inspect the rejected packages, preserve original/retired attempts and cleanup receipts, bind the new approved specification and plan to this contract, and design durable generation-budget/restart evidence for the new identities. If the retained defect can be corrected exclusively through authorized existing-file replacements, prefer provenance-bound repair; otherwise use a new explicitly bounded source-only planning cohort. No manual alteration of generated source, no broad add-file repair permission, no automatic retry of the exhausted cohort, no production promotion.

## Next gate

Record exact missing references and inventory of all three retained generations. Validate the new source-only contract independently before any new model inference. A fresh generation or scoped repair needs its own planning authority; runtime authorization remains separate. PR #328 remains open.
