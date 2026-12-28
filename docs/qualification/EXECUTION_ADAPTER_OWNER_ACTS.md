# The execution adapter: what is built, and the two acts that stay the owner's

This records where requirement **A** (#76, the execution adapter) stands, what this repository now
decides, and the exact changes that would open execution — written out, reviewable, and **not
applied**.

Nothing here enables execution. Both closed stops are still unconditional throws, and
`GeneratedExecutionClosureTests` fails if either is weakened.

## The three blockers, and who closes them

`tools/m4/static_web_evaluation_admission.mjs` ends every admission preview with three blockers. Its
own comment states what a real adapter must add: obtain the report directly from a trusted local
qualification run, establish host provenance, and repeat the security checks in the actual disposable
execution profile.

| Blocker | Decided by | State |
|---|---|---|
| `DURABLE_OWNER_EXECUTION_AUTHORIZATION_REQUIRED` | `GeneratedExecutionAuthorization` | **Built.** An exact phrase over one digest covering the artifact, scope, review binding, plan, profile, version and both pinned image digests; granted before the host reads it back; expiring; spent on one attempt. |
| `HOST_PROVENANCE_NOT_ESTABLISHED` | `VerificationHostProvenance` | **Built.** A receipt counts only if it answers a challenge this host reserved before the run, for the attempt and subject this host computed, recorded after the reservation and not in the future, under the pinned images, with no network, nothing pulled, the ten security cases passed **by name**, and the container confirmed removed. |
| `EXECUTION_ADAPTER_NOT_QUALIFIED` | **the owner** | **Open, by design.** Not decided by code. |

`GeneratedVerificationAdmission` composes the first two and then throws
`EVALUATION_EXECUTION_ADAPTER_NOT_QUALIFIED`, the same refusal
`PilotConsentPreview.RequireClosedPolicy` ends in. The checks deliberately run **before** the stop: a
gate that is closed anyway is exactly where a mistake hides, so the conditions are proved now, while
nothing can run, rather than written at the moment the stop comes out.

## Step 1 — the qualification steps, on your host

`STATIC_WEB_PROFILE_QUALIFICATION_PLAN.md` steps 1–4 were completed on 2026-11-28, and the
`static-web` descriptor already records it: `QUALIFIED`, both image digests pinned, evidence
`WINDOWS_TRUSTED_INTEGRATED_EVALUATOR_PASS`, and `ExecutableViaRegistry` left **false**.

Re-run the readiness inspection and the trusted integrated qualification before any promotion, because
the pass is a statement about a host at a moment and your host has changed since:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\windows\Test-StaticWebDockerReadiness.ps1 -Inspect
```

```powershell
docker image inspect mcr.microsoft.com/playwright:v1.65.1-noble-amd64 --format '{{json .}}'
```

```powershell
node tools/m4/windows_aet8_trusted_qualification.mjs --run
```

Expect `LOCAL_DOCKER_METADATA_READY` from the first, an `imageId` and `registryDigest` matching the two
digests in `RuntimeProfiles.cs` from the second, and `AET-8 WINDOWS_TRUSTED_INTEGRATED_PASS` from the
third, with 10/10 security, working fixture 7/7, broken and forged rejected, `container removed: true`,
and `generated source: NOT_AUTHORIZED; Static Web runtime: UNQUALIFIED`.

If the image digests no longer match what the registry pins, **stop**: the reviewed evaluator is not the
one that would run.

## Step 2 — what is still to build before the adapter is qualifiable

Honest statement of the remainder, in order:

1. ~~A guest that runs the generated artifact's three independent tests in the real profile.~~
   **Built:** `tools/m4/generated_artifact_guest.mjs`, with its host bundler
   `tools/m4/generated_artifact_bundle.mjs`. It reconstructs the artifact from the host's sealed
   payload, refuses anything that is not byte-for-byte what was sealed, runs the ten security cases
   first and serves nothing at all unless every one passed, then runs `javascript_syntax`,
   `local_assets_linked` and `browser_rendered`, and prints a receipt echoing the host's binding. The
   reviewed security probe and the three checks are reused through the bundler's export rewrite, so
   there is one implementation of each and not a second set that resembles it. It claims no teardown:
   whether the container is gone is the host's to observe.
2. ~~The host dispatch.~~ **Already built, by this project, for this lane.**
   `tools/m4/static_web_candidate_dispatch.mjs` reserves an attempt, creates, audits with `inspect`,
   starts and verifiably removes one container per attempt, re-checking the engine identity and the
   container's ownership before and after removal, and recording `cleanupDebt` where teardown cannot be
   confirmed. The container flags are already `--network=none --read-only --cap-drop=all
   --security-opt=no-new-privileges --security-opt=seccomp=… --user=1000:1000 --pids-limit=… --pull=never`.
   `tools/m4/native_generated_dispatch_bridge.mjs` is the owner-host bridge into it for #76.
3. ~~Crash reconciliation with no auto-replay.~~ **Already built.**
   `tools/m4/static_web_pilot_attempt_journal.mjs` holds an exclusive `active` directory with durable
   fsynced events and a fixed transition table, refuses a finished attempt with `PILOT_ATTEMPT_REPLAY`,
   and recovers only on an explicit call that will not take over a live owner and will not resume work:
   cleanup stages only. What remains for the generated lane is that its identity carries the challenge
   and the subject, which the pilot identity shape does not have room for.
4. ~~The one seam left.~~ **Wired.** `requireGeneratedExecutionGrant` in that dispatch now calls
   `requireClosedBeforeRun` in `tools/m4/generated_execution_grant.mjs` and refuses **after** it. The
   order is the point: establish, then refuse. If the refusal came first the check would be unreachable;
   if the refusal were gone the gate would be open.

   It consults only the **pre-run** half — the profile the registry pins and the owner's durable
   authorization over this exact subject. That is all a gate standing in front of a run can honestly
   ask: the receipt half needs a receipt, which needs a run, so it is a separate call made where a
   receipt is read. A gate that claimed to check it would be checking nothing.

   With no grant — which is every caller today — it refuses with exactly the code it refused with
   before, having asked nothing, so no caller's outcome changed. All fifteen m4 suites confirm it,
   generated zip smoke included at 89/89.
5. **The owner-gated qualification harness**, skipped by default, in the shape of
   `Aei1TrialRunnerTests` — negative cases first, on a fresh disposable rootless guest per attempt.

## Step 3 — the two acts that open execution

Both are the owner's, under explicit approval naming the exact plan, version and hash. Neither is
applied here, and neither should be applied until step 2 is finished and qualified on your host.

### Act one: the registry flip

In `src/CodingAssistant.Domain/Planning/RuntimeProfiles.cs`, the `static-web` entry:

```diff
-                // Verification lane qualified (owner-host trusted integrated pass);
-                // ExecutableViaRegistry stays false so this opens no execution.
-                "QUALIFIED", false,
+                // Execution adapter qualified on the owner Windows host under <plan, version, hash>.
+                "QUALIFIED", true,
```

This opens the **first** gate of `RequireClosedPolicy` only. On its own it still ends in the adapter
refusal, which is the point of having two.

`GeneratedExecutionClosureTests.The_static_web_profile_is_still_not_executable_through_the_registry`
fails the moment this is applied. That is intended: the test is how a drift in this line gets noticed,
so applying the act means updating that test in the same change, deliberately, with the approval
recorded in the commit message.

### Act two: lifting the second stop

In `src/CodingAssistant.Domain/Execution/PilotConsentPreview.cs`:

```diff
     public static void RequireClosedPolicy(bool registryQualified, bool registryExecutable)
     {
         if (!registryQualified || !registryExecutable)
         {
             throw new DomainException(ErrorCode.EvaluationRuntimeUnqualified);
         }
-
-        // Registry promotion alone must not bypass the separately qualified adapter.
-        throw new DomainException(ErrorCode.EvaluationExecutionAdapterNotQualified);
     }
```

and, correspondingly, in `GeneratedVerificationAdmission`, `RequireClosed` becomes the call to
`Admissible` whose result it already computes. Nothing else changes, because nothing else has to: the
conditions were proved while the stop was there.

`SourceSmokeConsent.RequireClosed` is a separate, third stop on the source-smoke path and is **not**
part of these two acts.

### One decision, written twice, held to one answer

The grant is decided on both sides: in the domain, because the host owns the decision, and in
`tools/m4/generated_execution_grant.mjs`, beside the dispatch gate. Two implementations are two things
that can disagree, so both read `tools/m4/generated_execution_vectors.json` and must reach its fifteen
answers, and a test on each side enforces it.

Writing those vectors found two real disagreements before either side was wired to anything: the Node
half folded an unqualified profile into the missing-authorization blocker, where the domain refuses it
as a runtime problem ahead of the adapter question; and the domain admitted a receipt that carried a
refusal reason, reading the guest's "I did not get there" as a result. The first was fixed in the Node
half, the second in the domain.

### Checking the guest without running generated code

The guest only ever exists as a bundle, so that is what its tests load: built, inlined, and imported as
a data URL, with fixed fixtures written in the test file. Nothing starts a container, pulls an image or
reads generated source.

```powershell
node --test tests/m4/test_m4_generated_artifact_guest.mjs
```

```powershell
node --test tests/m4/test_m4_generated_zip_smoke.mjs
```

```powershell
node --test tests/m4/test_m4_aet8_trusted_qualification.mjs
```

```powershell
node --test tests/m4/test_m4_generated_execution_grant.mjs
```

Expect 9/9, 89/89, 13/13 and 7/7. The first proves the order that matters: with one security case failing,
the three checks come back **absent rather than false**, and no part of the artifact was read.

## What this does not do

- It does not enable execution, qualify the adapter, or authorize any generated source.
- It does not run any generated application, here or on your host.
- It does not treat CI evidence, or a trusted-fixture pass, as evidence about generated code on
  Windows.
