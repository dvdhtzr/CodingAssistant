# Mission Control UX Redesign Roadmap

Status: UX-8 IMPLEMENTED; OWNER-HOST BROWSER ACCEPTANCE REQUIRED
Scope: CodingAssistant v1 active local-first product
Branch: feature/product-owner-hub-spoke

## Current implementation checkpoint — 2026-12-19

UX-1 navigation ownership and the first UX-3 Product Owner slice are implemented on this branch:

- The normal project rail is limited to Overview, Product Owner, Team, Engineering, Quality & Delivery, and History.
- Engineering Floor, Knowledge, and Capabilities (MCP) remain available as explicit resources rather than competing primary pages.
- Overview is the only page that renders the guided journey summary by default.
- Product Owner has its own requirements-conversation and architecture-and-plan views, with discussion, proposal, and approval language kept distinct.
- Team now owns the hub-and-spoke roster, coordination evidence, and coordinator-mediated activity; it explicitly states that spokes do not communicate directly.
- Navigation ownership is centralized in tested model contracts so the primary rail and resource menu cannot silently drift apart.
- Engineering now leads with current work, task completion, retained source count, and the next safe action. Technical run details, task boards, event timelines, assignment ledgers, and authorization graphs remain secondary disclosures.
- Stopped and failed runs now receive bounded human-readable diagnoses for source-contract rejection, truncation, thinking-only output, static validation, scope drift, source drift, queue timeout, cancellation, and the adaptive `WORK_SCOPE` category. The UI does not display rejected model output.
- Quality & Delivery now leads with delivery readiness, current blockers, exact source status, and explicit build/runtime verification boundaries. Review findings and bindings remain available without presenting static review or generated source as a verified build.

Frontend validation in the local workspace: typecheck passed, 71 unit tests passed, and both production bundles built. The build retains existing non-blocking Rollup warnings for SignalR annotations and the product bundle size. The last Windows full .NET validation remains green: 1,793 passed, 67 skipped, 0 failed.

Next implementation slice: UX-6, reduce Team and History to coordination evidence, durable workflow records, advanced inspection, and reset/run history.

## Why this work is next

The current Engineering Studio is technically capable but presents too many concerns at once. At normal use, and especially when viewed at 33% zoom to see the whole page, it reads as a dense control room rather than a guided application. The user cannot readily identify the current stage, the next action, or where to find workflow controls. The reset control exists but is too easy to miss; making it more prominent is necessary but is not the main problem.

This is an information-architecture problem. The solution is to separate the product into a small number of purpose-driven pages rather than adding more controls to the existing screen.

## Target page model

1. **Overview**
   - Project objective and plain-language status.
   - Current workflow stage.
   - One recommended next action.
   - Compact approval/readiness path.
   - Current blocker or saved failure.
   - No Code Atlas, raw event feed, model assignment, or detailed diagnostics by default.

2. **Product Owner**
   - Requirements conversation.
   - Saved owner answers.
   - Specification draft and exact approval.
   - Clear distinction between discussion, proposal, and approval.

3. **Team**
   - Product Owner visibly centered as the coordination hub.
   - Five specialist spokes.
   - Model assignment controls.
   - Concise host-recorded handoffs and coordination evidence.
   - Explicit statement that spokes do not communicate directly.

4. **Engineering**
   - Approved Technical Lead plan.
   - Task progress and current assignment.
   - Start, stop, retry, inspect, and continue actions.
   - Saved source summary.
   - Human-readable stopped-run diagnosis.
   - Technical details remain secondary.

5. **Quality & Delivery**
   - QA findings.
   - Source binding and review state.
   - Verification status.
   - Delivery readiness and artifact downloads.
   - Never imply that static review or generated source is a verified build.

6. **History**
   - Durable workflow events.
   - Previous runs and reset records.
   - Detailed activity receipts.
   - Advanced diagnostics and technical inspection.

## Implementation sequence

### UX-1 — Navigation and page ownership

- Replace ambiguous navigation labels such as Command and Work.
- Establish the six destination model.
- Give each destination one primary purpose.
- Keep project switching and local-session status in the global shell.
- Keep developer tools outside the normal project workflow.

### UX-2 — Overview redesign

- Make Overview the default landing page.
- Present the project objective, current stage, blocker, and next action above the fold.
- Reduce the readiness path to decision-relevant information.
- Remove detailed technical panels from the default Overview.

### UX-3 — Product Owner page

- Move the Product Owner conversation and specification review into a dedicated page.
- Preserve existing saved conversation, exact approval, stale-record, and idempotency behavior.
- Do not create simulated conversation or automatic approval.

### UX-4 — Engineering page reduction

- Make Engineering a focused source-generation workflow.
- Remove the default three-column control-room presentation.
- Move Code Atlas, raw activity, specialist identity details, and model assignment out of the primary task flow.
- Keep source-only, no-execution, approval, plan-binding, and failure-preservation rules unchanged.
- Display actionable human-readable failure categories, including the corrected WORK_SCOPE diagnostic path.

### UX-5 — Quality & Delivery page

- Consolidate QA findings, verification scope, source binding, and delivery artifacts.
- Keep independent verification status explicit.
- Preserve exact engineering-run and plan binding.

### UX-6 — Team and History pages

- Team contains hub-and-spoke coordination and concise orchestration evidence.
- History contains raw durable records and advanced inspection.
- Host-generated assignment/completion records remain clearly labeled as orchestration evidence, not unrestricted peer chat.

Implementation checkpoint: Team now keeps the hub-and-spoke roster and concise recorded coordination evidence in the primary view, with advanced coordination controls behind an explicit disclosure. History now owns the bounded durable activity ledger, with workflow, run, reset, and diagnostic filters plus the existing advanced observation history. No new mutation or transcript endpoint was introduced.

### UX-7 — Global controls and responsive behavior

- Add a persistent, plainly labeled **Reset workflow** action to the project shell.
- Preserve confirmation, active-job refusal, exact scope selection, and project-record retention.
- Ensure normal pages scroll naturally on desktop and mobile.
- Verify keyboard navigation, semantic landmarks, accessible names, and focus behavior.

Implementation checkpoint: the consolidated root shell has a keyboard skip link, named shell/workroom/inspector landmarks, preserved focus-visible behavior, and tighter desktop/tablet/mobile wrapping rules. The reset contract is exposed through a persistent project-shell action with exact scope confirmation, active-job refusal, scoped downstream cleanup, project-record retention, and a durable `WorkflowReset` activity receipt. Frontend model and production-build validation passed; Windows .NET validation reported green. Playwright browser acceptance remains an owner-host requirement when the managed browser fixture is available.

### UX-8 — Validation and usability acceptance — IMPLEMENTED, OWNER-HOST BROWSER RUN REQUIRED

Validate:

- New project creation.
- Product Owner requirements conversation.
- Architecture and plan review.
- Engineering start, stop, retry, and failure inspection.
- Reset from each supported workflow scope.
- QA and delivery inspection.
- History and advanced evidence access.
- Desktop, mobile, and 33% zoom readability.
- Existing local-only inference, approval, authorization, source-only, and production-execution restrictions.

Implementation checkpoint: the model contract suite (75 tests), TypeScript check, and both production bundles pass. The managed development environment could not run browser acceptance because the Playwright browser download was denied and its system Chromium wrapper points to a missing binary. Run the browser matrix on Windows using the repository-owned fixture before declaring the redesign fully accepted.

### Consolidation — single root application

The successor implementation is consolidated into the repository root. `src/`, `tests/`, the solution, build configuration, scripts, and active documentation are now the single application path; `` is not a runtime or product boundary. Historical milestone documents remain retained under `docs/`.

## Completion criteria

The redesign is complete when a first-time user can:

- Identify what the project is.
- See where it is in the workflow.
- Know what to do next.
- Find the reset control without hunting.
- Understand a failed run without reading raw event records.
- Reach technical details when needed without encountering them by default.

No workflow is considered complete merely because the page looks cleaner. Existing backend contracts, safety gates, exact hashes, authorization checks, idempotency, and durable evidence must remain intact.
