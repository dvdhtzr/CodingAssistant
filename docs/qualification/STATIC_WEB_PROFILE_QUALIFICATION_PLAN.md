# Static-Web profile qualification plan (execution-promotion requirement C)

**Status: plan only. Running it changes nothing by itself and does not enable execution.**
This operationalizes requirement **C** of
[EXECUTION_PROMOTION_REQUIREMENTS.md](../EXECUTION_PROMOTION_REQUIREMENTS.md): qualifying the
`static-web` runtime profile. It consolidates the existing "Remaining qualification" list in
[WINDOWS_STATIC_WEB_ACCEPTANCE.md](WINDOWS_STATIC_WEB_ACCEPTANCE.md) and the
[Windows fixed-fixture Docker probe](WINDOWS_DOCKER_FIXED_FIXTURE_QUALIFICATION.md) into a single
owner-drivable checklist. It invents no new mechanism and no new command.

Qualifying the profile is **necessary but not sufficient** to run generated code: even a
`QUALIFIED` profile is still blocked by the second closed throw for the #76 execution adapter.
This plan deliberately stops short of that.

## Preconditions (already satisfied)

- Native execution lifecycle qualified on the owner Windows host (AET-8.3:
  `WINDOWS_PILOT_JOB_OWNERSHIP_PASS`, `WINDOWS_PILOT_JOB_IO_INTERRUPTION_PASS`).
- Independent functional evaluator qualified cross-platform (#111 Calculation Journal, 9/9
  Windows + Linux: working → 7/7, inert/forged → rejected, `generatedArtifactVerified:false`).
- Trusted integrated qualification green (10 security cases + functional + negative controls) on
  Windows + Linux CI — **trusted fixtures only**.

## Steps (owner Windows host; all read-only / trusted-fixture — no generated code)

1. **Docker Desktop readiness inspection** (read-only; no container/pull/mount):
   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\windows\Test-StaticWebDockerReadiness.ps1 -Inspect
   ```
   Expect `LOCAL_DOCKER_METADATA_READY` (local named-pipe Docker context, Linux daemon,
   advertised process/memory limits). This never changes the profile.

2. **Pin the toolchain + evaluator image by immutable digest.** The reviewed pinned image is
   `mcr.microsoft.com/playwright:v1.65.1-noble-amd64` (`tools/m4/windows_docker_qualification.mjs`:
   `IMAGE_TAG` / `validatePinnedImage`). Capture `imageId` + `registryDigest`:
   ```powershell
   docker image inspect mcr.microsoft.com/playwright:v1.65.1-noble-amd64 --format '{{json .}}'
   ```
   Review the exact Playwright version, bundled browsers, licenses, security features and limits.
   **No automatic pull is permitted when running generated code.**

3. **Run the trusted integrated qualification on the owner host:**
   ```powershell
   node tools/m4/windows_aet8_trusted_qualification.mjs --run
   ```
   Expect `AET-8 WINDOWS_TRUSTED_INTEGRATED_PASS` with: 10/10 security, working fixture 7/7,
   broken fixture rejected, forged-receipt rejected, `container removed: true`,
   `generated source: NOT_AUTHORIZED; Static Web runtime: UNQUALIFIED`, and a private evidence file.
   This exercises the profile's `RequiredIndependentTests` — Chromium mouse/keyboard behavior,
   history persistence, adversarial isolation + cleanup — plus the static gate (asset integrity,
   JS syntax). Also complete the
   [Windows fixed-fixture Docker probe](WINDOWS_DOCKER_FIXED_FIXTURE_QUALIFICATION.md) for real
   Windows Docker Desktop/WSL2 guest isolation, no host mounts except a disposable source snapshot,
   and no network/Git/child-process escapes, retaining host evidence.

4. **Record `QualificationEvidence`** by its private evidence marker/path (do **not** commit private
   digests or receipts to Git; reference them as the other AET evidence records do).

## Acceptance criteria to qualify the profile

All of the following, on the owner Windows host, on a fresh disposable rootless guest per attempt:

- Every `RequiredIndependentTests` item passes — **positive** (working reference) **and**
  **negative** (broken + forged rejected).
- Pinned `ToolchainImageDigest` + `EvaluatorImageDigest` captured and reviewed (step 2).
- Adversarial isolation 10/10 and confirmed container cleanup (step 3 + the Docker probe).
- Windows-specific qualification in its own right (Linux/CI evidence does not substitute).
- Evidence retained privately; no secrets in Git.

## The descriptor change (gated — owner approval, exact plan/version/hash)

Only after the acceptance criteria hold, and under explicit owner approval, update the
`static-web` entry in `RuntimeProfileRegistry`:

- `QualificationStatus`: `"UNQUALIFIED"` → `"QUALIFIED"`.
- `ToolchainImageDigest`, `EvaluatorImageDigest`: `null` → the pinned digests.
- `QualificationEvidence`: → the recorded evidence marker.
- **Recommended (defense in depth): leave `ExecutableViaRegistry` = `false`.**

Leaving `ExecutableViaRegistry` false keeps the **first** gate of `RequireExecutablePolicy` closed,
so qualifying the profile does not, on its own, make any single later flip open execution. Flipping
`ExecutableViaRegistry` to `true` **and** lifting the second adapter throw is the combined
promotion step — requirement **A** (#76 adapter) plus the owner policy decision — and is out of
scope for this plan.

## What this plan explicitly does not do

- It does not enable execution, qualify the #76 adapter, or authorize any generated source.
- It does not run or verify any generated application; the Calculation Journal is a trusted
  acceptance fixture, not product output.
- A browser check passing in CI on trusted fixtures is never substitute evidence for Windows
  generated-code execution.
