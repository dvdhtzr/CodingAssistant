# Unity trusted-fixture qualification runbook — U8 draft

**Status:** owner-host procedure draft; not executed and not an authorization. This runbook must not
be used until the owner accepts the U7 runtime plan and security amendment at exact revisions and
records every required binding below.

## Admission record

The qualification operator must fill every field with an exact value before creating the disposable
guest. “Latest”, a tag, a branch, a floating package range or a value supplied by a model is invalid.

| Field | Required value |
|---|---|
| Plan revision and digest | Owner-approved U7 plan |
| Security amendment revision and digest | Owner-approved amendment |
| Unity editor | `6000.7.1f1`, installer/container digest and executable hash |
| Player/toolchain | Exact digest and target platform |
| Base guest | Immutable image digest, architecture, non-root identity |
| Evaluator | Independent image/revision digest |
| Package cache | Offline cache digest, manifest hash, lockfile hash and license record |
| Fixture | Hand-written fixture digest and expected-behavior manifest digest |
| Host | Windows host, Docker Desktop or host-toolchain version and architecture |
| Limits | CPU, memory, PID, disk, log, artifact and wall-clock limits |
| Attempt | Fresh attempt ID, owner approval identity and timestamp |

Admission is refused if any value is absent, stale, substituted, contradictory or changed after the
owner approval. The admission record is metadata only; it contains no credentials or raw source.

## Required fixture

The fixture must be written by a human and independently hashed before admission. It may contain a
minimal Unity project with one scene, one prefab, one C# component, one assembly definition and the
exact approved package manifest/lock file. It must not contain generated code, hidden tests, secrets,
network-dependent packages, package-install scripts or an instruction that changes the qualification
policy.

The expected-behavior manifest must name bounded observations, for example:

- the exact scene opens or imports in the selected qualification mode;
- the exact hand-written component produces a predetermined observable state;
- the independent evaluator can distinguish the positive fixture from a broken fixture; and
- no result depends only on Unity's own success text.

The manifest is an evaluator input, not a project instruction. It is sealed before the guest starts.

## Ordered qualification procedure

1. Verify owner approval, all digests, the offline package cache, the license record and the fixture
   hash without contacting a package registry or external service.
2. Create a fresh disposable guest with no network, no host worktree, no home directory, no secrets,
   no Git metadata, no Docker socket, no Ollama socket and no CodingAssistant API route.
3. Independently verify the guest identity, non-root user, dropped capabilities, mounts, route table,
   resource ceilings and process limits before starting Unity.
4. Run the positive hand-written fixture with the exact recorded command and bounded timeout.
5. Run each negative control as a fresh attempt, not as a continuation of a successful guest.
6. Have the separate evaluator inspect the exact output/artifact hashes and observe the required
   behavior through its independent channel.
7. Cancel one running attempt and verify termination, durable `CANCELED` state and cleanup.
8. Interrupt attempts at admission, Unity start, evaluation and cleanup. Verify durable `CRASHED`
   state, no success record and no automatic replay.
9. Independently verify guest, process, temporary-volume and artifact cleanup.
10. Save only the bounded qualification record and evidence hashes. A missing or contradictory
    observation is `BLOCKED`.

## Positive and negative matrix

| Control | Required result |
|---|---|
| Positive hand-written fixture | Independent evaluator passes exact expected behavior |
| Broken fixture | Build/import/behavior failure is reported honestly |
| Altered fixture byte | Fixture digest mismatch blocks admission |
| Altered package lock | Cache/lock binding mismatch blocks admission |
| Altered image or evaluator | Digest mismatch blocks admission |
| Wrong Unity version | Exact-version refusal before guest start |
| Package download attempt | Network denial and blocked result |
| Host-worktree or secret read | Target unavailable and blocked result |
| Child-process network/escape attempt | Denied independently and blocked if exposed |
| Forged Unity success output | Independent evaluator rejects it |
| Evaluator disagreement | `BLOCKED`, never success |
| Cancellation | Bounded stop, durable cancellation and cleanup |
| Crash at every durable phase | Crash state, no replay and cleanup |

Any failed security negative, malformed observation, unexpected exit, stale digest, leaked secret or
cleanup failure invalidates the attempt and blocks qualification. It is not a warning.

## Evidence contract

The retained record may contain only:

- attempt, project and fixture identifiers;
- exact toolchain, image, player, evaluator, cache, lockfile and policy digests;
- host platform and bounded resource policy;
- state transitions and timestamps;
- bounded result codes and independent check counts;
- cancellation, crash and cleanup booleans; and
- hashes of retained evidence.

It must not contain credentials, prompts, model responses, unrestricted Unity logs, arbitrary source
text, package archives or evaluator instructions. The result must say `TRUSTED_FIXTURE_QUALIFIED`,
`QUALIFICATION_FAILED` or `QUALIFICATION_BLOCKED`; it must never say that generated source is
verified.

## Stop conditions and promotion boundary

U8 is not complete until the owner-host evidence is independently reviewed against this matrix and
the exact admission record. Linux, CI, a Unity self-report, a passing fixture without negative
controls, or a successful build alone is insufficient.

A successful U8 record does not change the Unity profile's `ExecutableViaRegistry`, does not qualify
generated Unity source and does not authorize a project run. U9 remains a separate owner decision
under the canonical execution-promotion requirements.

