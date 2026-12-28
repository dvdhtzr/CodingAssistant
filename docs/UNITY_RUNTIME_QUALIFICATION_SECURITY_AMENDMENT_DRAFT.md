# Unity runtime qualification security amendment — draft for owner review

**Status:** proposed wording only. This is not active policy and does not authorize Unity execution,
package downloads, generated-code execution, Docker changes or a runtime registry entry.

## Proposed decision

The owner may separately authorize a disposable, trusted-fixture Unity qualification act only after
the exact runtime qualification plan is accepted. The act is limited to an immutable Unity
`6000.7.1f1` toolchain, a hand-written fixture, an independent evaluator and the exact Windows host
evidence described by the plan.

This permission does not authorize a model, agent, prompt, plan or generated artifact to select the
toolchain, provide arguments, mount files, acquire packages, activate a license, choose a platform,
change resource limits or execute source outside the approved fixture.

## Mandatory controls

1. The amendment is default-denied and cannot be activated by configuration alone.
2. The exact editor, player, base image, evaluator, package cache, lockfile, fixture and policy
   digests are bound before admission. Any change requires a new owner approval.
3. The guest is disposable, non-root, capability-free, no-network and read-only except for one fresh
   fixture/evidence area. It has no host worktree, home directory, credentials, Git metadata, Docker
   socket, Ollama socket or CodingAssistant API route.
4. License activation and package-cache population are separate trusted owner operations. No license
   secret or package resolver is available during qualification.
5. Resource limits, timeouts, cancellation, crash recovery and cleanup are host-enforced and
   independently observed. There is no automatic retry or replay.
6. Unity output is untrusted. Success requires an independent evaluator and exact evidence joins;
   self-reported exit text never proves behavior.
7. Positive and negative controls are mandatory. A failed escape, forged result, altered digest,
   unavailable observation or cleanup failure blocks the qualification.
8. Evidence is bounded and contains no prompts, model responses, secrets or unbounded source/log
   payloads.
9. A passing trusted-fixture qualification does not qualify generated source, does not mark a Unity
   runtime executable, and does not change `ExecutableViaRegistry`.
10. Any future generated-source promotion remains subject to the canonical execution-promotion
    requirements and a separate explicit owner decision.

## Required owner evidence

Before activation, the owner must accept the exact plan revision and evidence for image identity,
license handling, package-cache provenance, no-network/no-mount boundaries, resource enforcement,
positive and negative behavior controls, cancellation, crash recovery, independent evaluation and
cleanup. Linux or CI results cannot substitute for the required Windows owner-host evidence.

## Activation rule

This draft remains inactive until the owner approves the exact amendment and qualification plan
revisions. No code path may infer that approval from a project target, documentation approval,
fixture result, model output or configuration setting.

