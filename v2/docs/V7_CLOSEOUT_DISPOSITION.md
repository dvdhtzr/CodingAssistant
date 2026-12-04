# V7 closeout — disposition of the nine staged routes

Companion to the "V7 closeout — fixed scope, no further numbered sub-slices" section of
[SLICES.md](SLICES.md). This document is the artifact that closes V2 completion plan step 2.

Owner direction (recorded in SLICES.md): no new numbered sub-slices; close V7 on verified
deliverables and explicit disposition of blockers, not on test count; and "if a dependency
cannot be completed within V7 because V8 supplies it, report the exact blocked route/gate
to the owner rather than silently moving or marking it complete."

This document walks each of the nine staged V7 rows in [PARITY.md](PARITY.md), records what
the code actually does today, names the single blocker that keeps it from `Ported`, and
assigns one disposition. No row is relabelled silently; no row's blocker is softened.

## Blocker legend

Two blockers account for every staged row:

- **ExecPromo** — explicit execution promotion per
  [`docs/EXECUTION_PROMOTION_REQUIREMENTS.md`](../../docs/EXECUTION_PROMOTION_REQUIREMENTS.md).
  Requires owner-qualified host containment, live Linux M1 lifecycle, independent evaluator,
  reviewed behavioral contract, actual cleanup observation. Not a V7 scope item.
- **V8Review** — V8 behavioral-contract review, repair integration and product acceptance.
  Tracked under V8's own rows; cannot be delivered from V7.

Rows disposed as **Honest-closed** have landed deliverables, document their closed state in
the response, and are fail-closed by design until the named blocker is satisfied. They are
not a silent reclassification: the live process launch and evidence producer that would make
them `Ported` in the strict v1-equivalence sense remain absent, and that absence is the
named blocker, not a gap in V7.

## Shared control-plane state

All five M1 control-plane routes share one implementation seam:

- Preview source: [`M1LinuxPreviewSource`](../src/CodingAssistant.Infrastructure/Execution/M1LinuxPreviewSource.cs)
  replaces the default [`DisabledM1PreviewSource`](../src/CodingAssistant.Application/Execution/M1IntentService.cs)
  when all six pinned SHA-256 values in
  [`M1LinuxAdapterOptions`](../src/CodingAssistant.Infrastructure/Execution/M1LinuxAdapterOptions.cs)
  are supplied (commit `27e5600e`). Owner configuration alone enables plan preview and
  authorization; nothing is fetched from the network, no process is launched.
- Start gate: [`M1IntentService.StartAsync`](../src/CodingAssistant.Application/Execution/M1IntentService.cs)
  runs `StartClosedAsync` to record the attempt, then unconditionally throws
  `EXECUTION_UNAVAILABLE`. Lifting that throw is execution promotion; it is deliberately
  not touched by this closeout.

## Per-route disposition

### M1 control plane (5 rows)

| v1 route | Current code | Blocker | Disposition |
|---|---|---|---|
| `GET /api/runs/{id}/execution-plan` | `M1ExecutionEndpoints` maps to `M1IntentService.GetExecutionAsync`; transactional read of the persisted intent, returns `M1ExecutionView` with the preview and authorization state. | ExecPromo | Honest-closed. The route serves the full control-plane projection; no live preview is needed to satisfy it. |
| `POST /api/runs/{id}/execution-plan` | Maps to `PrepareAsync`; reads the current approved plan, obtains the host preview from `IM1PreviewSource` and persists it. With the digest config supplied, the real adapter builds the M1.12 wire plan; without it, `DisabledM1PreviewSource` fails closed with `EXECUTION_UNAVAILABLE`. | ExecPromo | Honest-closed. Preview preparation is wired; the absence of a running adapter without config is the named blocker. |
| `POST /api/runs/{id}/execution-authorization` | Maps to `AuthorizeAsync`; exact `APPROVE <plan hash>` admission bound to the immutable preview and persisted; mutation tests in V7a-1 confirm the guard. | ExecPromo | Honest-closed. Authorization is complete; consumption by a live run is the named blocker. |
| `POST /api/runs/{id}/execution-cancel` | Maps to `CancelAsync(executionOnly: true)`; records the owner stop and returns the updated `M1ExecutionView`. | ExecPromo | Honest-closed. Cancellation of a *planned* execution works; cancelling an in-flight process is the named blocker. |
| `POST /api/runs/{id}/start` | `StartClosedAsync` records the attempt, then unconditionally throws `EXECUTION_UNAVAILABLE` and the endpoint returns 503. | ExecPromo | **Explicitly blocked, remains Staged.** Lifting the throw is the execution-promotion gate itself. |

### M1 recovery and result (2 rows)

| v1 route | Current code | Blocker | Disposition |
|---|---|---|---|
| `POST /api/runs/{id}/execution-recover` | Maps to `RecoverAsync` → `RecoverClosedAsync`, then returns 503. V7 integration (PR #287, `cc10b41a`) added durable startup recovery that marks Starting/Running/Cancelling runs `RecoveryBlocked` with a monotonic event, no replay. Recovery request rejects non-recovery states and returns unavailable for blocked states. | ExecPromo (Linux M1 cleanup adapter) | Honest-closed. The honest unavailable response is the specified behaviour for this slice; qualified Linux cleanup is the named blocker. |
| `GET /api/runs/{id}/result` | Maps to `GetResultAsync`; returns `M1ResultView` with exact persisted plan validation and explicit `unavailable` / `null` result (PR #287). | ExecPromo (qualified result reader) | Honest-closed. The honest unavailable readback is the specified behaviour; a live result reader is the named blocker. |

### Source smoke (1 row)

| v1 route | Current code | Blocker | Disposition |
|---|---|---|---|
| `POST /api/projects/{projectId}/engineering-runs/{runId}/source-smoke` | `EngineeringEndpoints` maps to the consent+receipt pipeline. V7c-1/V7c-2 validated consent, durable receipt store, cross-project denial, restart interruption; the POST verifies exact consent and the combined review binding and then returns `503 EXECUTION_UNAVAILABLE`. No runtime sandbox or independent evidence producer is wired. | ExecPromo (runtime sandbox + independent evidence producer) | **Explicitly blocked, remains Staged.** Admission is complete and mutation-checked; the sandbox is the execution-promotion gate. |

### Delivery evidence (1 row)

| v1 route | Current code | Blocker | Disposition |
|---|---|---|---|
| `GET /api/projects/{projectId}/delivery-evidence` | PR #287 landed the project-scoped transactional readback: current approved plan, latest source, lineage validation, work status, source hashes, architecture, verification strategy, risks, artifact metadata and bounded smoke history. All acceptance / verification / execution flags are explicitly `false` with named blockers. | V8Review (behavioral review, repair closure, product acceptance) | **Explicitly blocked, remains Staged.** The honest readback is complete; `verified: true` requires V8 integration, which is tracked under the V8 rows. |

## Summary

| Disposition | Count | Rows |
|---|---|---|
| Honest-closed (fail-closed by design; execution promotion is the named blocker) | 6 | `GET execution-plan`, `POST execution-plan`, `POST execution-authorization`, `POST execution-cancel`, `POST execution-recover`, `GET result` |
| Explicitly blocked on execution promotion, remains Staged | 2 | `POST start`, `POST source-smoke` |
| Explicitly blocked on V8, remains Staged | 1 | `GET delivery-evidence` |

## What this closeout does and does not do

Does:

- Record the exact blocker per staged row in a single artifact.
- Reclassify in PARITY.md the six Honest-closed rows to `Ported (honest unavailable; <named blocker>)`.
- Keep the three explicitly-blocked rows as `Staged` with the named blocker in the notes column.
- Close V2 completion plan step 2 against this artifact.

Does not:

- Lift the `StartAsync` throw, wire a live Linux M1 lifecycle, attach a source-smoke runtime,
  or fabricate reviewed-contract evidence. Each of those is execution promotion or V8
  work and requires its own owner authorization.
- Promote `executionEnabled` anywhere. Every honest-closed route continues to report
  `verified: false` and `executionEnabled: false`.
- Change the v1-as-product status. v1 remains the product until V10 cutover.

## Validation to run before merging the closeout

- `dotnet format --verify-no-changes` on the solution.
- Full owner-host test suite on Windows; expected totals unchanged by this documentation-only
  change (no code is modified by this closeout itself; PARITY.md is the only other file
  that changes).
- `dotnet ef migrations has-pending-model-changes`: no pending changes expected (no schema
  change).

Explicit merge authorization is required for both this file and the PARITY.md edits before
either lands on `main`.
