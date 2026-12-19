# AET-4 — Owner disposition of static issues (decision record)

Status: **implemented on `feature/aet4-static-disposition`, not merged to `main`.** Approach A and its plan were approved by the owner on 2026-12-03 (see `docs/ROADMAP_ALIGNMENT.md` D1, and `docs/milestones/aet/AET_4_DISPOSITION_PLAN.md`). Three limits in section 6 are open and have not been decided.

## 1. Context

AET-4 requires that shared engineering issues stay open until an owner decides otherwise, and that only static architecture or maintainability findings may be dispositioned by static review alone (`docs/milestones/aet/AET_4_UNIFIED_ISSUES.md`). Before this slice, `EngineeringIssue.State` was hard-coded to `Open`, and no owner disposition existed. Recheck verdicts were returned but never persisted as closure.

## 2. Decision

1. **Eligibility is a pure domain policy** (`IssueDispositionPolicy`). An issue is eligible only if it is a Lead Software Engineer finding in category `Architecture` or `Maintainability`, at severity `Minor` or `Advisory`, with a non-blank rationale of at most 1600 characters and an owner identity. Everything else is refused with a stable code: `NOT_STATIC`, `SEVERITY_NOT_DISPOSITIONABLE`, `RATIONALE_REQUIRED`, `OWNER_REQUIRED`.
2. **A separate append-only ledger, not the repair triage ledger.** Each owner decision is one row in `issue_dispositions`, keyed by (project, issue, revision). Rows are never updated. Triage controls repair authority and is bound to proposal hashes; reusing it would couple closure to repair bindings.
3. **State is derived, never stored.** `IssueDispositionState.Derive` returns `Dispositioned` only when the latest revision is a `Dispose` whose digest equals the issue's current references digest. A reopen, or any new review or finding that changes the references, returns `Open`.
4. **Nothing else closes an issue.** Recheck verdicts (including `Addressed`), successful repairs, and zero findings are not inputs to `Derive`.
5. **Concurrency is optimistic.** A write names the revision it saw. A stale revision is refused as `STALE_REVISION` (HTTP 409). The database key also enforces it: a primary-key or unique violation maps to the same code. Other write failures are rethrown.
6. **No model or agent dependency.** The disposition service takes only the store and the activity notifier. An architecture test fails if its constructor takes an inference or agent type.

## 3. Route and readback

- `POST /api/projects/{projectId}/engineering-issues/{issueId}/disposition` with `{ rationale, expectedRevision, ownerAuthorized }`. Success returns the new record. Refusals return 400 (`INVALID_INPUT`), 404 (`NOT_FOUND`) or 409 (`STALE_REVISION`), with no write.
- `GET /api/projects/{projectId}/engineering-issues` now attaches each issue's disposition history. A disposed issue reads back as `Dispositioned`, with owner and rationale. Undisposed issues still read `Open`.

## 4. Schema

Migration `V8IssueDispositions` (table `issue_dispositions`): columns `project_id`, `issue_id`, `revision`, `decision`, `rationale`, `owner_id`, `references_sha256`, `created_utc`. Primary key (project, issue, revision). Cascade delete from `projects`. `dotnet ef migrations has-pending-model-changes` reports no changes.

## 5. Validation (local, this machine)

Tests written test-first; each red run was shown before its green change.

- Domain: `IssueDispositionPolicyTests` (15 cases), `IssueDispositionStateTests` (11 cases).
- Application: `IssueDispositionServiceTests` (9 cases).
- Infrastructure: `IssueDispositionPersistenceTests` (6 cases). The existing schema cascade test gained a disposition fixture.
- Host: `IssueDispositionEndpointTests` (5 cases).
- Full suites: at step 5 (the last green step), the Domain, Application, Infrastructure, Architecture and Host suites all passed. Earlier steps ran the suites that the change touched; the full Domain suite was not rerun at step 3 and the full Host suite was run at steps 4 and 5.

## 6. Open limits (not decided)

These were known when the slice was committed. They are recorded here so the owner can decide them. Each one can be changed without reworking the ledger.

1. **Owner authorization is a request-body flag.** `ownerAuthorized` is supplied by the caller, as in the repair routes. Any client that can reach the route can claim owner authority. A real owner check needs an identity or role model that v2 does not have yet.
2. **Refusal reasons are not returned.** The policy's codes are mapped to a generic `INVALID_INPUT`, so the owner cannot see why an issue was refused.
3. **Issue lookup covers only the current engineering run.** An issue from an earlier run cannot be disposed, and its history is not reachable through this route.

Owner question 1 (Critical and Major severity stay open) and question 3 (reopen is append-only and allowed) from the plan were taken at their recommended defaults. Question 2 (fixed owner actor `"owner"`) is implemented as written.

## 7. Not verified

- No run against the owner host, and no live model run. The endpoint tests use the scripted chat fake.
- No end-to-end test of a recheck verdict followed by a disposition. The plan's negative that a recheck does not change disposition state is covered only by the derivation rule, not by a host test.
- A reopen route does not exist yet. The ledger's `Reopen` decision is defined in the derivation but no endpoint writes it.

## 8. Follow-ups

- Decide limits 1 to 3 in section 6, then amend this record.
- Add the host negative for recheck non-interaction, and a reopen route if the owner wants one.
- Amend `docs/DEVELOPMENT_PLAN_V2.md`'s "authoritative" wording per D2 in `docs/ROADMAP_ALIGNMENT.md`.

## Amendment, 2026-12-03 (owner decision, AET-6 Scenario 2)

The severity limit in item 1 is removed: a Lead Software Engineer finding in `Architecture` or `Maintainability` is eligible at any severity, and `SEVERITY_NOT_DISPOSITIONABLE` is no longer returned. A finding stays dispositionable from the run it came from after a repair makes a newer run current. Implemented in `f61b12e`; decision recorded in `f661206`.
