# Execution promotion — canonical requirements

**Status: reference checklist (recovered from existing authoritative sources; not new policy).**
This consolidates the binding requirements for turning the proven *source-and-verification*
factory into a *delivering* factory — i.e. for allowing a **generated** application to be built,
tested and promoted to `VERIFIED`. It invents nothing; every item is traced to its source.
Opening the gate is an **owner decision** requiring exact plan/version/hash approval
([AGENTS.md](../AGENTS.md), [SECURITY.md](SECURITY.md)). This document does not enable execution.

## The gate (code)

`PilotConsentPreview.RequireClosedPolicy` in `CodingAssistant.Domain` is **double-closed**:

1. It requires a `RuntimeProfiles` entry with `QualificationStatus == "QUALIFIED"`
   **and** `ExecutableViaRegistry == true`. Today `ExecutableViaRegistry` is `false` for every
   profile. `static-web` is `QUALIFIED` for its verification lane only; `node-server` is
   `UNQUALIFIED` and `legacy-dotnet-pilot` is `LEGACY_SCOPED_PILOT_ONLY`.
2. Even with a qualified, executable profile it still throws
   `EVALUATION_EXECUTION_ADAPTER_NOT_QUALIFIED`, a deliberate second stop for the #76
   execution adapter. `PilotAdmissionTests` covers this.

Each of its callers in `CodingAssistant.NativePilot` (`EfNativePilotAdmissions` and
`EfNativeEvaluationLedger`) then throws the same error itself, so changing the policy alone opens
nothing. The separate M1 start route always ends in `EXECUTION_UNAVAILABLE`
(`M1IntentService.StartAsync`).

Promotion therefore means: **qualify a runtime profile** *and* **qualify the execution adapter**
*and* an explicit **owner policy decision** to lift the second stop, under exact plan/version/hash.

## Canonical requirements

### A. Executable plan contract — [#76](https://github.com/dvdhtzr/CodingAssistant/issues/76) (P1, "required release/security gate, NOT technical debt")
- Verified scope/worktree, **immutable plan hash**, **pinned model digest**, **exact owner approval**,
  container provenance, socket boundary, independent .NET evaluator.
- No arbitrary repo mounts; no cloud fallback; approved child-operation restrictions;
  **idempotent** run admission; durable state; cancellation + crash reconciliation with **no auto-replay**.

### B. Ten integrated adversarial / security cases — [#76](https://github.com/dvdhtzr/CodingAssistant/issues/76) + [SECURITY.md](SECURITY.md) (M1 invariants, M1.9 OS negative boundary probe)
Real escape attempts (not model obedience), including child-process-launched variants:
`/etc` write; symlink and `..` traversal escape; read `/etc/shadow` and via `/proc/1/root`;
reach the owner worktree; inherit credentials; change to root; outbound TCP under `--network=none`;
reach host Ollama; Git remote escape.
**Rule: if any required negative test fails, autonomous execution is disabled on that platform** —
a failed safety gate disables real coding, never a warning.

### C. Qualified runtime profile — `RuntimeProfiles` + [#111](https://github.com/dvdhtzr/CodingAssistant/issues/111)
`static-web` must become `QUALIFIED` + `ExecutableViaRegistry`, backed by pinned
`ToolchainImageDigest` + `EvaluatorImageDigest`, recorded `QualificationEvidence`, and its
declared `RequiredIndependentTests` passing on a fresh disposable rootless guest per attempt:
linked-asset integrity, JavaScript syntax, Chromium mouse/keyboard behavior, history persistence,
adversarial isolation + cleanup. See the companion plan:
[STATIC_WEB_PROFILE_QUALIFICATION_PLAN.md](qualification/STATIC_WEB_PROFILE_QUALIFICATION_PLAN.md).

### D. Dependency & network policy — [ARCHITECTURE_EXTENSION_A1](ARCHITECTURE_EXTENSION_A1.md)
No external network during generate/build/test. Dependency acquisition is a **separate, trusted,
reviewed, offline-cache-populating** operation with explicit owner permission, license/security
inspection, exact lockfiles/hashes and provenance. Model-generated install scripts get no network.
(`static-web` = "no automatic package downloads", so this is trivially met for pure static web.)

### E. Honest result emission — [#111](https://github.com/dvdhtzr/CodingAssistant/issues/111) / `PilotExecutionResults`
The host emits only `VERIFIED` / `BUILD_FAILED` / `TESTS_FAILED` / `VERIFICATION_BLOCKED` /
`GENERATED_NOT_TESTED` from real logs/tests/versions/digests; complete checks →
`CHECKS_PASSED_NOT_VERIFIED`, never auto-`VERIFIED`; evidence is independent of model text.
(`PilotExecutionResults` was the v1 class. The current application has no class of that name; any
future execution path must meet this rule.)

### F. Platform scope — [#76](https://github.com/dvdhtzr/CodingAssistant/issues/76) / [#111](https://github.com/dvdhtzr/CodingAssistant/issues/111) / [AGENTS.md](../AGENTS.md)
The Windows runner needs its **own** positive + negative qualification; Linux/CI success never
authorizes Windows execution. Real positive **and** negative runs are required. Product-managed
coding requires approval for the **exact plan version and hash**.

### G. Preserve [#92](https://github.com/dvdhtzr/CodingAssistant/issues/92)
Exact task/contract approval and original M1 isolation are retained.

## Honest status — satisfied vs outstanding

| Requirement | Status |
| --- | --- |
| Native execution lifecycle: ownership, Job Object containment, cancellation, owner-crash, exact cleanup recovery (A) | ✅ Qualified on owner Windows host — AET-8.3 `WINDOWS_PILOT_JOB_OWNERSHIP_PASS` + `WINDOWS_PILOT_JOB_IO_INTERRUPTION_PASS` |
| Independent functional evaluator / Chromium behavior gate + reject inert/forged (C/E) | ✅ Qualified cross-platform — #111 Calculation Journal, 9/9 Windows + Linux |
| Ten adversarial OS cases (B) | ✅ 10/10 on Windows + Linux CI — **trusted fixtures only** |
| Static source gate: asset integrity, JS syntax (C) | ✅ implemented |
| Plan-contract machinery: admission, immutable hash, provenance, idempotency, durable state, no-replay (A) | 🟡 built but wired only to frozen controls; generated-source dispatch is gate-closed |
| **static-web profile → QUALIFIED + ExecutableViaRegistry** with pinned image digests (C) | 🟡 independent-test evidence gathered on the owner Windows host (see below); image digest pinned and status `QUALIFIED` in `RuntimeProfiles`; remaining: the owner-approved change of `ExecutableViaRegistry`, which stays `false` |
| **#76 execution adapter qualified on *generated* source**: positive + negative runs on the owner-qualified sandbox (A/B/F) | ❌ outstanding — the real remaining engineering |
| **Owner lifts the second closed throw** under exact plan/version/hash (gate) | ❌ outstanding — owner decision |

## Owner-host evidence — requirement C independent tests (2026-11-28)

On the owner Windows host (Docker Desktop, Linux containers), the trusted integrated qualification
([plan step 3](qualification/STATIC_WEB_PROFILE_QUALIFICATION_PLAN.md)) passed with current evidence:

```
WINDOWS_STATIC_WEB_SANDBOX: LOCAL_DOCKER_METADATA_READY
AET-8 WINDOWS_TRUSTED_INTEGRATED_EVALUATOR_PASS
  security: 10/10      working: 7/7      broken: 0/7      spoof: 0/7
  integrated fixture: 5/5      container removed: true
  generated source: NOT_AUTHORIZED; Static Web runtime: UNQUALIFIED
```

Every static-web `RequiredIndependentTests` item passed positive and negative, with adversarial
isolation (10/10) and confirmed cleanup, on a real Windows Docker Desktop guest; the gate stayed
closed. Private evidence retained on the owner host (not in Git). **Trusted fixtures only — this is
not generated-source execution.** The report above predates the descriptor change: `static-web` has
since been marked `QUALIFIED` with its image digest pinned. Outstanding for C: the owner-approved
change of `ExecutableViaRegistry`.

## Bottom line

The hard, security-critical machinery is largely proven **on trusted fixtures**: native lifecycle,
evaluator, adversarial cases. The genuinely outstanding engineering is (1) finish the static-web
profile (C) and (2) qualify the #76 adapter against **generated** source with positive + negative runs
on the owner Windows sandbox; then (3) the owner's executable-policy promotion. None can occur in a
Linux/CI session — they are owner-Windows-host plus explicit authorization.
