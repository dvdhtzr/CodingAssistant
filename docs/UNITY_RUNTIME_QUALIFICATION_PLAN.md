# Unity runtime qualification plan — draft for owner review

**Status:** design-only, proposed, and non-authorizing. This document does not add a Unity image,
download packages, start Unity, enable a runtime profile, or change `ExecutableViaRegistry`.

## Purpose and boundary

This plan defines what would have to be proven before a trusted Unity fixture qualification could be
attempted. It does not qualify generated source, approve a production runtime, or open the existing
execution gate. A passing fixture qualification would be evidence about the exact pinned toolchain and
fixture only.

The qualification subject is the owner-approved Unity editor family already represented by the RAG
registry: Unity `6000.7.1f1`, layered over the exact host-owned C# target. The editor and player
toolchain must be pinned to immutable digests before any U8 work begins.

## Required owner decisions before U8

U8 must not start until the owner records one exact value for every item below. A blank, inferred,
floating, or model-supplied value blocks qualification.

| Decision | Required binding |
|---|---|
| Editor | Unity `6000.7.1f1`, exact installer or container digest, executable hash |
| Player | Matching Unity player build/toolchain digest and exact target platform |
| Host | Windows owner host, exact Docker Desktop or isolated host-toolchain version |
| Base image | Immutable OS image digest, architecture and non-root identity |
| Evaluator | Separate immutable evaluator image digest and independent evaluator revision |
| License | Owner-supplied license strategy, activation evidence and secret-handling policy |
| Packages | Pre-approved offline cache digest, lockfile hash, license record and package manifest hash |
| Display/GPU | Headless or isolated display mode, GPU/driver requirement and display boundary |
| Network | No network during qualification; no host loopback, control plane, Ollama or Docker socket |
| Resources | CPU, memory, PID, disk, log, artifact and wall-clock ceilings |
| Fixture | Hand-written, immutable, non-generated Unity fixture and exact source digest |
| Cleanup | Container/process/temporary-volume cleanup and independent removal observation |

If Unity licensing requires an online activation or an unbounded package resolver, that is a blocked
design, not an exception. Activation and cache population must be a separate trusted owner operation;
the qualification guest receives only the already-approved result.

## Proposed isolated arrangement

The qualification guest would be disposable, non-root and read-only at the image layer. Its only
writable mount would be a fresh fixture directory containing the exact hand-written fixture. The guest
would not see the CodingAssistant repository, the owner home directory, unrelated repositories,
credentials, a Git tree, the Docker socket or any host API socket.

The Unity process would be launched with the exact approved arguments recorded in the plan. No model,
agent, prompt, imported documentation, package manifest or fixture file may add arguments or change
the image, mounts, limits, network policy or evaluator. The host would own admission, cancellation,
timeout and cleanup; Unity output would be treated as untrusted observation.

## Qualification sequence

1. Verify the exact image, executable, player, evaluator, cache, lockfile, fixture and policy digests.
2. Prove the guest is non-root, has no capabilities, no network route, no host mounts and no control
   plane/Ollama reachability.
3. Run a positive hand-written fixture that exercises the selected static project structure and the
   approved Unity behavior contract.
4. Run negative controls for a broken fixture, an altered fixture, a changed package lock, a changed
   image/cache digest, an invalid target version and a forged evaluator result.
5. Independently inspect the result and artifacts. Unity's own log or exit code is never sufficient
   to claim behavioral success.
6. Cancel a running qualification and verify bounded termination and cleanup.
7. Kill the guest at each durable phase and verify recovery records `CRASHED` or `CANCELED`, never
   `PASSED`, and never silently replays the work.
8. Verify the disposable guest, temporary volumes, processes and artifacts are removed or retained
   only under the approved evidence policy.

## Adversarial controls

The independent security set must attempt, including from a child process:

- writes through absolute paths, `..` traversal and symlinks outside the fixture;
- reads of host files, credentials, `/proc` data and unrelated repositories;
- access to host Ollama, the CodingAssistant API, Git remotes and the Docker socket;
- outbound TCP, DNS and package downloads despite the no-network policy;
- privilege changes, new capabilities and process/PID-limit exhaustion;
- package-cache substitution, lockfile substitution and fixture substitution;
- forged success output, altered artifacts and an evaluator that reports the wrong digest; and
- failure to remove the guest after success, cancellation or abrupt termination.

One exposure, malformed observation, unexpected guest exit or cleanup failure blocks the qualification.

## Independent behavioral evaluator

The evaluator is a separate pinned process or guest. It receives only the approved fixture digest,
toolchain/evaluator identities and bounded result artifacts. It must exercise fixed, hand-written
behavior checks through an independent observation channel and verify:

- the observed player/editor behavior matches the expected fixture contract;
- the result belongs to the exact project, toolchain, package cache and attempt;
- the output is not merely Unity's self-reported success text;
- negative and forged-result controls are rejected; and
- an unavailable or contradictory observation is reported as blocked, never as success.

The evaluator cannot approve a plan, select a toolchain, alter policy, or authorize generated source.

## Durable evidence

Every attempt must retain bounded metadata only: attempt ID, project/fixture digest, exact toolchain,
player, cache, evaluator and policy digests, host platform, resource ceilings, start/end state,
observed result codes, independent check counts, cancellation/crash/cleanup results and evidence
hashes. No prompts, model responses, secrets, arbitrary Unity logs or unbounded source text belong in
the normal diagnostic readback.

The only acceptable positive result is a bounded qualification record for the exact hand-written
fixture and exact pinned environment. It does not produce `VERIFIED` for generated source and does not
change the Unity documentation profile's `ExecutableViaRegistry` value.

## Promotion boundary

U7 completion means the owner has reviewed and accepted this plan and the companion security
amendment at exact revisions. It does not mean U8 has run. U8 requires a new owner decision, fresh
owner-host evidence and all positive and negative controls above. U9 remains a separate decision under
the execution-promotion requirements.

