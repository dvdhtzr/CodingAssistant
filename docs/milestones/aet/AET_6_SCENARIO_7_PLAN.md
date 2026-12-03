# AET-6 — Scenario 7 plan: Technical Lead safely reorganizes work dependencies

Status: **PROPOSED 2026-12-03, for owner approval.** Approach B is selected (`AET_6_APPROACH_REVIEW.md`). No red test has been written yet. Per CLAUDE.md, the red run is shown to the owner before any implementation.

## 1. Requirement

Mandatory scenario 7 (`docs/AET_ROADMAP.md`): *Technical Lead safely reorganizes work dependencies.*

Within this slice, "safely" means:
- the Technical Lead may reorder priorities, add optional dependencies, suspend a package, or narrow a package's file scope;
- it may not remove a mandatory dependency, widen a scope, rewrite a completed package, or introduce a cycle;
- the change only takes effect under a current `ScheduleWork` delegation, against the exact approved plan and source;
- a model proposal that fails validation changes nothing.

The owner's approved `ImplementationPlan` stays immutable. Reorganization acts on a separate operational graph, as AET-5 specifies.

## 2. Verified state in v2

- Exists: `AgentCapability.ScheduleWork` (`Domain/Agents/AgentRoster.cs`); `DelegatedOperation.ScheduleWork` mapped to it (`Domain/Delegation/DelegationPolicy.cs`); the Technical Lead holds that capability; activity code `WorkPlanRevised` is catalogued (`Domain/Activity/ActivityCatalog.cs`); task `DependsOn` on the approved outline (`Domain/Planning/ImplementationOutline.cs`, which already rejects unknown and duplicate dependencies).
- **Missing:** the operational graph itself. `SLICES.md` records that v1's adaptive work plan has no production writer, and v2 has no type for it. Nothing in v2 can hold a reorganized schedule today.
- Consequence: scenario 7 cannot be tested without first building the graph. The graph is part of AET-5 in v1 and is moved to V8 in v2. This plan includes it.

## 3. Slices, each test-first

**7a. Operational graph (pure domain).** `WorkPlanGraph` is built from an approved `ImplementationOutline` and a revision number. It holds per-package priority, dependencies, suspension and file scope. It has no persistence and no model.

Red tests (negatives first):
- A new dependency that forms a cycle is refused.
- Removing a mandatory dependency from the approved outline is refused.
- A narrowed scope cannot be widened back, and a widened scope is refused.
- A completed package cannot be rewritten or re-scoped.
- A revision built on a stale base revision is refused.
- Positive: a valid priority change, an added optional dependency and a suspension are accepted, and the revision number increases by one.
- Boundary: a graph of exactly the maximum dependencies per task (7) is accepted; eight is refused.

**7b. Technical Lead decision (domain record and validator).** `TechnicalLeadReorganization` is a deterministic record of the proposed operations. It names only existing package IDs, and each operation is one of: `SetPriority`, `AddOptionalDependency`, `Suspend`, `NarrowScope`.

Red tests:
- An operation naming an unknown package is refused.
- An unknown operation kind is refused.
- A `RemoveMandatoryDependency` shape cannot be expressed at all (negative by construction, tested through the parser).
- A malformed or truncated model reply is refused and triggers the existing agent retry. Nothing is applied.

**7c. Application service.** `WorkPlanService.ReorganizeAsync` applies a validated reorganization only when:
- the caller's delegation for `ScheduleWork` is current, approved and not revoked;
- the source and plan hashes match the approved binding;
- the base revision is current.

On success it appends one revision and emits `WorkPlanRevised`. On refusal it writes nothing.

Red tests:
- No `ScheduleWork` delegation: refused, nothing written.
- Revoked delegation: refused.
- Stale base revision: refused.
- Source hash changed since the binding: refused.
- Positive: one revision appended, activity emitted once.
- The service takes no inference or agent dependency (architecture check, as in the disposition slice).

**7d. Host endpoint.** `POST /api/projects/{projectId}/work-plan/reorganizations`, plus a readback of the current revision with its operations.

Red tests:
- Anonymous request refused.
- Owner-approved reorganization reads back with the new revision.
- Refusal codes match the service (400, 404, 409 for stale revision).

Model-free evidence in every slice uses the scripted chat fake. The live Technical Lead decision is not tested here. It is part of the AET-11 gate.

## 4. Out of scope for scenario 7

- Dispatch of ready packages according to the graph (AET-5 dispatch). Scenario 7 needs the graph and its safe changes. Running work by the graph is a separate slice.
- Parallel child packages.
- Progress-based recovery (scenario 9) and durable interruption (scenario 12).

## 5. Dependencies

- AET-4 disposition is merged and does not block this slice.
- The approved `ImplementationPlan` and `ScheduleWork` delegation already exist in v2.
- Live Technical Lead behaviour depends on the model qualification in AET-11.

## 6. Points for the owner

These are the only points that need a decision before the red run. The four open questions from the approach review do not block scenario 7:
- Closure standard, no-progress threshold, budget and escalation target are needed for scenarios 9 and 12, not 7.

1. **Graph scope.** Build the graph in 7a only as described, or also the child-package shape (two to four children under one approved item), which AET-5 also covers? The plan excludes children.
2. **Who may suspend.** The plan lets the Technical Lead suspend a package. Should an owner confirmation be required before a suspension takes effect?
3. **Revision storage.** The plan adds a `work_plan_revisions` table with one row per revision (append-only, like the disposition ledger). Confirm, or choose a different shape.

## 7. Not verified

- v1's AET-5 graph code was not read in this plan. The types above are proposed from the AET-5 specification, not copied from v1.
- Whether `ScheduleWork` delegations carry a scope that would limit operations is not checked yet. It is part of the 7c red tests.

## 8. State found when the red run started (2026-12-03)

Slices 7a, 7b, 7c and 7d are already committed on this branch: `6a46677` (7a graph), `b0ecf3a` (7c service), `ca854a5` (7d persistence and routes). The existing tests pass: 20 domain (`WorkPlanGraphTests`, `TechnicalLeadReorganizationTests`), 8 host (`WorkPlanEndpointTests`), 8 application (`WorkPlanServiceTests`) and 5 persistence (`WorkPlanPersistenceTests`). Section 2 above ("missing") is out of date.

Gaps against section 3, and the red tests that cover them:
- **Completed package cannot be re-scoped:** `Completed_package_cannot_be_rescoped` passes on existing code. Completed packages reject every operation.
- **Dependency bound of seven per package:** `Dependency_count_is_bounded_at_seven_per_package` is **red**. `WorkPlanGraph.AddDependency` accepts an eighth dependency, while the approved outline validator refuses more than seven. Implementation is not started; the fix is one bound check in `AddDependency`, to be approved first.
- **Unknown operation kind:** covered by `Operation_kind_that_would_remove_a_mandatory_dependency_cannot_be_expressed`, since any unlisted kind hits the parser's rejection branch.
- **Malformed reply triggers an agent retry:** not verified. The retry lives outside the domain layer and is not yet checked.

## 9. Dependency bound fix (2026-12-03)

`WorkPlanGraph.AddDependency` now refuses an optional dependency that would give a package its eighth dependency (`MaxDependenciesPerPackage = 7`, `InvalidInput`). `Dependency_count_is_bounded_at_seven_per_package` went from red to green.

Test runs after the fix: Domain 370/370, Application 83/83, Host 315/315, Infrastructure 118/118, Architecture 10/10. Nothing committed yet.

## 10. Technical Lead reorganization call: red run (2026-12-03)

Scope: wire a Technical Lead reorganization call into the work-plan path, so the malformed-reply retry can be tested. The call returns reply text; the application validates and applies it through the existing gates. Delegation is checked before any model call.

Red tests (stubs throw `NotImplementedException`, so each fails at the stub):
- Agents: `Malformed_reply_is_retried_with_a_correction_and_the_valid_reply_is_returned`, `Reply_that_stays_malformed_is_rejected_after_the_attempt_limit_and_nothing_is_returned` (2 of 2 red).
- Application: `Proposal_without_a_schedule_work_delegation_never_reaches_the_model`, `Proposal_is_applied_as_one_revision_through_the_same_gates` (2 of 2 red). The existing 8 work-plan service tests still pass.

Implementation not started; awaiting sign-off.

## 11. Technical Lead reorganization call: implemented (2026-12-03)

- `TechnicalLeadReorganizationAgent` (Agents) runs the reorganization call through `AgentPipeline` with `MaxAttempts = 3`. A reply that `TechnicalLeadReorganization.Parse` rejects gets a correction, never the rejected text. Parsing is the only validation; the agent takes no authority over application state.
- `WorkPlanService.ProposeAndApplyAsync` checks the `ScheduleWork` delegation, the plan hash and the source hash before any model call, then applies the reply through `ReorganizeAsync`, which re-checks everything.
- Registered as `ITechnicalLeadReorganizer` in `AgentServices`.

Results: Agents 87/87 (2 new pass), Application 85/85 (2 new pass), Host work-plan 8/8, Host full 315 passed, 0 failed, 7 skipped, Domain 370/370, Infrastructure 118/118, Architecture 10/10, CodeAtlas 27/27.

Not done: an HTTP route that triggers `ProposeAndApplyAsync` (the existing endpoint still takes a supplied reply), and any live-model check (AET-11). The host full run printed SQLite connection errors during teardown; the run passed, and I have not checked whether they predate this change.

## 12. Proposal route (2026-12-03)

- Red first: `POST /api/projects/{id}/work-plan/proposals` did not exist, so the three new host tests failed (delegation refusal, applied revision, malformed reply).
- Implemented: the route takes the delegation policy, source and plan hashes, and the model comes from the host's `ModelDefaults.Interview`, which the Technical Lead inherits. It calls `ProposeAndApplyAsync` and reads back the view. The malformed-reply test exercises the retry through the route.
- Results: Host 318 passed, 0 failed, 7 skipped (was 315); Application 85, Agents 87, Domain 370, Infrastructure 118, Architecture 10, CodeAtlas 27, all passing.
- Still open: live-model behaviour (AET-11) only.

## 13. Owner defaults for section 6 (2026-12-03)

Owner chose "your defaults", so the plan's own recommendations stand:
1. Graph scope: the current plan shape only. Child packages (two to four under one approved item) stay out of scope.
2. Suspension: the Technical Lead may suspend a package without owner confirmation, as the plan's operations describe.
3. Revision storage: an append-only `work_plan_revisions` table, one row per revision, as the plan proposes.

Scenario 7 is model-free complete. Its live Technical Lead behaviour is an AET-11 owner-host gate.

## Amendment: pre-merge review, 2026-12-03

- The 7d route `POST /api/projects/{projectId}/work-plan/reorganizations` is removed by owner decision: it accepted reply text from the caller as if the Technical Lead had written it. Reorganizations come only from `POST …/work-plan/proposals`. Its host tests were moved to the proposal route.
- The proposal model is no longer `ModelDefaults.Interview`. The endpoint resolves the project's installed Technical Lead model, and an uninstalled choice is refused with `MODEL_NOT_INSTALLED`.
- Revisions belong to one approved plan: a plan that is only proposed is refused, and a newly approved plan starts again at revision 0.
