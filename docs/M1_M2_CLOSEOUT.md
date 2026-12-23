# M1/M2 qualification closeout — bounded scope

**Date:** 2026-12-19  
**Candidate:** `88b804fad7d7dea8f2c9cf119cb9aa13455914d7`  
**Branch:** `feature/m1-m2-durable-qualification`

## Disposition

The current M1/M2 control-plane and durable-intent slice is closed for this
bounded development scope. This is **not** a declaration that M1 or M2 is
formally GREEN.

The product remains local-only, execution-disabled by default, source-only,
exact-plan-bound, owner-approval-bound, and fail-closed after uncertain
recovery. No production execution, deployment, hosted CI, merge to `main`, or
execution promotion was performed.

## Accepted implementation

The candidate contains:

- durable M1 run intents and fixed-category event history;
- exact planning and executable-plan bindings;
- owner approval invalidation after plan supersession;
- concurrent identical-intent idempotency reconciliation;
- bounded cancellation of pending intents;
- startup fencing of active durable states to `RecoveryBlocked`;
- no automatic replay after restart or uncertain cleanup;
- a host-restart regression proving one durable recovery event and no replay;
- default-denied execution and no unrestricted transcript, prompt, or hidden
  reasoning exposure.

## Evidence recorded

- Full .NET solution run: all test assemblies reported `passed`; the Host test
  assembly containing `M1ExecutionEndpointTests` passed in approximately
  5m54s. The supplied report did not include a consolidated numeric total.
- Frontend production builds: passed.
- Browser acceptance: 10/10 passed.
- The focused test command was attempted with the VSTest-only `--logger`
  option. Microsoft Testing Platform rejected that option before running any
  tests (`0 tests ran`, exit code 5). This is a harness invocation failure,
  not a product-test failure. The equivalent supported option is
  `--output normal` and should be used for isolated readback.
- Non-fatal npm stderr notices and Rollup warnings were observed. The
  underlying build/browser processes exited successfully.

## Gate status

| Gate | Status |
| --- | --- |
| M2 task/plan/approval control plane | Bounded slice accepted; overall M2 remains open |
| M2 durable run intent/event replay/idempotency | Bounded slice accepted; overall M2 remains open |
| Host startup recovery fencing/no-auto-replay | Implemented and covered by the Host test assembly |
| Real coding-worker crash/restart reconciliation | OPEN |
| Active-worker cancellation and runtime reconciliation | OPEN |
| Generalized owner-approved worktree scope | OPEN |
| Ten integrated adversarial/security cases | OPEN |
| Windows runtime and security qualification | OPEN |
| Exact final plan/model/image/evaluator/evidence reconciliation | OPEN |
| Formal M1 GREEN | NOT CLAIMED |
| Formal M2 GREEN | NOT CLAIMED |

## Next roadmap action

The next engineering gate is the real, bounded M1 execution-adapter
qualification: implement or wire the independently audited worker lifecycle
needed to produce genuine crash/restart, cancellation, evidence-durability,
and no-auto-replay observations, then run the ten integrated adversarial cases
and the separate Windows runtime/security qualification. Until those gates are
reconciled, the execution adapter and production execution remain closed.

## Deterministic lifecycle seam — 2026-12-19

The next implementation slice adds an unregistered, model-free lifecycle seam
in `M1QualificationLifecycle.cs`. It is deliberately not connected to the
host, does not launch a process, and cannot enable production execution. Its
journal contract and fault points cover the control-plane behavior needed for
the next qualification step: one start checkpoint, active-worker cancellation,
startup fencing, evidence SHA-256 persistence, terminal commit after an
evidence-write crash window, repeated recovery idempotency, exact binding
rechecks, and fail-closed cleanup uncertainty.

This closes no overall M1/M2 gate by itself. The seam still requires a durable
production-qualified journal implementation, integration with the fixed
disposable worker, the ten integrated adversarial cases, and independent
Windows evidence before any lifecycle gate can move beyond OPEN.

The qualification-only slice now includes a SQLite-backed journal and an
explicit `AddM1QualificationLifecycleForQualification` registration. The
default composition root does not call this registration, and the journal
still records lifecycle state only; it does not dispatch a worker or enable
production execution.

## Merge into main, 2026-12-23

The lifecycle seam, its SQLite journal, a worker adapter with an injected boundary, and their tests
moved to `main`. The adapter has no real worker: its tests use a fake one, and the Host does not
register it. A run whose worker fails, is cancelled or has unconfirmed cleanup becomes
`RecoveryBlocked`. Every gate marked OPEN above is still open.
