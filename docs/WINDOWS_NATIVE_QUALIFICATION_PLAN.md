# Windows-native qualification plan

Status: direction only; execution remains disabled. Of the migration below, `main` has the
native pin record from step 1 and the model-free lifecycle seam. The container isolation gates in
[execution promotion requirements](EXECUTION_PROMOTION_REQUIREMENTS.md) stay in force until the
owner approves replacing them.

CodingAssistant targets Windows 11 only. Docker, container images, container
sockets, Podman, WSL-backed container guests, and image digests are not runtime
dependencies or qualification inputs.

## Replacement boundary

The existing `NativePreviewJob` Windows Job Object implementation is the sole
worker boundary. Every child process must be created by the owner job, inherit
only the approved environment, use an explicitly scoped disposable worktree,
and be observed through the existing durable lifecycle journal. Job ownership,
owner-crash interruption, cancellation, cleanup confirmation, exact bindings,
and no-auto-replay rules remain mandatory.

## New pinned identities

The native qualification contract will bind:

- the worker executable path and SHA-256;
- the independent evaluator executable path and SHA-256;
- the worker/evaluator module-closure digest;
- the fixed fixture and source digests;
- the Windows policy and Job Object adapter digests;
- the exact task, run, plan, model and evidence bindings.

No image ID, container ID, Docker executable, container socket or container
cleanup receipt may appear in a new executable plan or new qualification
evidence. Historical records retain their original schema and are archived.

## Migration order

1. Add native Windows pin records and exact plan validation beside the current
   closed Docker contract.
2. Port the fixed-fixture evaluator and negative boundary checks to the native
   Job Object worker; keep generated-source admission closed.
3. Port durable cleanup/recovery evidence and update focused tests.
4. Switch the Windows qualification driver to the native contract.
5. Remove Docker/container configuration, tools, tests and active documentation.
6. Run consolidated Windows validation and the independently reviewed native
   qualification matrix.

Until every step is complete, the default remains source-only and execution
   remains unavailable. A partial migration must never silently reinterpret
   Docker evidence as native Windows qualification.
