# ADR — V8 deterministic source prequalification diagnostic

Status: owner authorized implementation and preparation only; local validation pending. No inference, cohort commissioning, repair, mapping, or runtime authority.

## Evidence and purpose

S4 at 8fd550fd21c5585a622a64aa999c10fb39059d2c passed the staged source-only repair, frozen build preflight, independent Lead recheck and historical readback. The retained child 9c7222c2787788bf929166543b903abf remains nonconforming by source inspection. Both earlier repair authorities remain consumed. See the coordinated roadmap for full identifiers. Do not alter or regenerate historical source or recast the successful staged mechanism as a positive behavioral result.

## Decision

Add a separate opt-in qualification-profile diagnostic, calculation-journal-source-diagnostic-v1. Reuse the unchanged hash-checked source-package build preflight, including restricted markup, asset resolution and syntax compilation only. No source evaluation, import, browser, external requests, model, or generated execution. Keep the generic application source contracts, frozen evaluator, old qualification harnesses, lineage, authorization stores and schema unchanged. This is a pilot-specific layer, not a general static semantic analyzer.

The seven original criteria and their exact text are fixed independently of model output; the regression control detects text drift against ActualBehavioralQualificationTests.cs. Each diagnostic carries stable code, source path, exact criterion IDs, bounded detail and severity. Every criterion remains NOT_VERIFIED. Explicit native markup requirements are checked on restricted literal HTML after build preflight. Ignore comments/raw-text regions. Ambiguous accessible names yield review rather than a speculative violation. Narrow observed JS patterns for literal button action routing, Clear state loss and Backspace routing are review hints only, never claims about reachability or proof of incorrect behavior. Dynamic DOM/accessibility behavior, history recall, floating-point arithmetic, persistence and actual interaction require the unchanged independent browser oracle. Absence of a hint never proves a criterion.

Dispositions:
- SOURCE_CONTRACT_VIOLATIONS: explicit build or literal contract blockers; do not commission runtime for that candidate.
- SOURCE_REVIEW_REQUIRED: unresolved lexical/markup uncertainty; stop for independent review, never auto-clear.
- NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS: eligible for subsequent independent evidence gates only, not functional acceptance.

CLI takes an absolute inert package path, exact package SHA-256 and source fingerprint; rechecks individual file hashes and the reconstructed source fingerprint. It is fail-closed for invalid input and returns exit 2 for blockers or review-required. It returns no candidate content. The additional diagnostic is not substituted for, or incorporated into, historical frozen evaluator hashes. The new cohort integration must enforce it before coverage preparation and native admission; no historical path is silently changed. Diagnostic source output is useful evidence for a future agent but is not itself repair authority.

## Bounded fresh cohort preparation

Test-V8SourcePrequalificationDiagnostic.ps1 validates the clean pinned branch and original pinned local Node executable. It runs existing frozen preflight controls, new diagnostic positive/negative controls, format/build/full backend regression and EF consistency. It reads the exact retained successful repair report without opening the retained host, validates immutable reported identity, source fingerprint, lineage, receipt chain, flags and pins, and diagnoses the actual historical child. It preserves report bytes and original package. It emits a new inert cohort-draft.json with commit, diagnostic version, historical report hash, exact criteria, proposed same-model pins, limits and diagnostic hash. Draft contains no generated source or authorization phrase. The hash is a draft identity, not permission.

Proposed budget: exactly two distinct new projects; at most one initial generation per scenario (positive and negative-history-persistence), at most three model response attempts per task, zero repair admissions, no retry/refund on failure or restart, no reuse of old approvals. Negative scenario intentionally violates only history:2 and history:3; identical static contract and unchanged seven runtime criteria. No automatic relaxation or static declaration of the deliberate negative outcome. Proposed pins are inherited for comparability; revalidate before commissioning. Durable exact-once admission, fresh project IDs and restart recovery must be implemented and reviewed before actual commissioning, along with binding the new approved plan/specification, pinned diagnostic and frozen evaluator. Existing replacement runner cannot commission this draft.

Separate milestones:
- D1: deterministic diagnostic and synthetic controls.
- D2: local model-free validation plus actual retained source diagnostic and new cohort draft.
- D3: independently recapture retained DB/native history, implement durable new-cohort commissioning and gate wiring; require separate owner approval of exact new identities, pins, budget and draft before any actual inference.
- D4: generate source only in the approved cohort, run diagnostic before coverage, retain all results; stop on any failure or uncertainty. Separate mapping and per-attempt restricted runtime authorization remain required. No production activation.

No schema migration, no historical evidence mutation, no inference, no execution, no coverage or runtime qualification in D1–D2. A successful D2 does not authorize D3 generation. Local validation is the next gate.
