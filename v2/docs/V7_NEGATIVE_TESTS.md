# V7 — negative-first execution verification

Owner authorized V7 development on 2026-12-02 after #265. This is a test-first checkpoint, not runtime approval.
Authoritative requirements remain [ADR V2-001](ARCHITECTURE.md), [SECURITY.md](../../docs/SECURITY.md),
[EXECUTION_PROMOTION_REQUIREMENTS.md](../../docs/EXECUTION_PROMOTION_REQUIREMENTS.md), and issues #76, #92, #111.
No host process, container, model or generated program is launched by the new tests.

## Checkpoint V7a-0: current boundary regression tests

Run these first against the existing v2 control plane. All are model-free. They assert denial/non-promotion, not just HTTP route absence.

| New test | v1 check source | Required result |
|---|---|---|
| ExecutionBoundaryTests | Phase2 smoke runtime profile registry, M2 smoke disabled status | Owner authentication never enables any runtime registry profile |
| TaskBuildEndpointTests.Owner_scope_and_forged_execution_flags_cannot_dispatch_or_create_inference | M2 smoke task-build acknowledgement and no worker started by planning consent | Anonymous requests rejected; forged flags confer no authority; repeated valid scope starts yield 503; no jobs, leases, engineering runs or extra scope events |
| ExecutionPreflightNegativeTests | M2 smoke M4.5 missing/disconnected assets and unfinished source; #111 honest result policy | External, escaping or missing linked assets reported; empty/running source has no fingerprint; even clean static preflight remains GENERATED_NOT_TESTED and non-executable |

New cases: 11 (nine preflight cases, one scope-side-effect case, one registry case). Owner-host Windows (2026-12-02, `e02e09e`, PR #266): 443 total, 441 passed, 0 failed, 2 skipped, 8.641 s. Separate formatting/build and mutation-check results remain unreported.
These tests do not replace the scope admission, evaluator, or OS tests below. No new production routes or adapters in this PR.
Prior V6 tests remain in place. The owner-host test suite passed; deliberate mutation checks are still required before proceeding with adapter behavior.

## Remaining negative tests — port before each associated production component

The following is a test decomposition of the existing v1 requirements, not a replacement roadmap.
Each case must exercise the real v2 boundary with an independent observation or a controlled fake transport;
do not count a missing endpoint, unconditional skip, or v1 result as a v2 test pass.
Preserve v1 rejection semantics and exact error codes where applicable.

| Group | Source in v1 | Negative test vectors to port before production behavior |
|---|---|---|
| M1 intent and authorization | tests/CodingAssistant.Api.Smoke/Program.cs (M2 run/plan authorization checks); ExecutionStore, RunStore | Unapproved or superseded plan; wrong revision/hash; planning consent is not executable approval; missing/stale executable authorization; mismatched runtime fingerprint; cross-project intent; duplicate or consumed authorization; cancellation/restart cannot replay |
| Exact source scope | tests/CodingAssistant.Api.Smoke/Program.cs (M4.5 StaticWebVerificationScope) | Non-latest, unfinished or superseded run; stale plan/architecture; changed source bytes vs recorded hash; case-insensitive duplicate, traversal or outside-profile path; missing root index; disconnected JS; not static-web. Every candidate remains non-executable |
| Source lineage | tests/CodingAssistant.Phase2.Smoke/Program.cs (EngineeringSourceLineage); V5b-2 carryover | Complete proven chain vs unproven write; changed source write, inference response/model digest or parent inheritance; reject broken chain and loops. CaptureDigest is stable for unchanged evidence and changes when the accepted evidence changes; bind it to execution review, not just the final source fingerprint |
| Smoke owner consent and results | tests/CodingAssistant.Api.Smoke/Program.cs (SourceSmokeCoordinator, WindowsDockerSourceSmokeRunner.ParseRunnerResult) | Missing isolation opt-in, mismatched scope hash, prior/unfinished run; forged VERIFIED flag, contradictory check, missing cleanup, unknown response all fail closed. A complete source smoke is only SMOKE_PASS_NOT_VERIFIED |
| Evaluation binder and native admission | tests/CodingAssistant.Api.Smoke/Program.cs (EvaluationPlanBinder, PilotExecutionAdmissionStore, PilotQualificationInspector) | Changed/missing pin, changed imported module, oversized/invalid response, forged host receipt, incomplete/duplicate historical identity, reused attempt, stale approval. Both registry and adapter stops remain closed |
| Durable runtime lifecycle | tests/CodingAssistant.Api.Smoke/PilotWindowsJobSmoke.cs, PilotWindowsIoSmoke.cs; tests/m4/test_m4_native_exact_cleanup.mjs | Wrong identity/engine, active journal, remaining container, absent observation, owner loss and interruption cannot certify cleanup; restart cannot automatically replay dispatch; one-time admission |
| Independent evaluator and delivery | #111; tests/m4/test_m4_windows_calculator_evaluator.mjs, test_m4_aet8_trusted_qualification.mjs | Broken and inert fixtures, spoofed receipts, failed tests, mismatched source/image/model digests, stale evidence or failed cleanup never produce VERIFIED |

## Actual containment qualification — not performed by these model-free tests

The ten required integrated adversarial cases from EXECUTION_PROMOTION_REQUIREMENTS.md §B remain mandatory:
system write; symlink/traversal; protected file read including process-root view; owner worktree access; credential inheritance;
privilege escalation; outbound network; host inference service; Git remote escape; child-process bypass attempts.
Port the existing probes and trusted fixture harnesses before wiring adapters; preserve their original case identities/counts
rather than treating this summary as a new case enumeration. See tests/m1/test_m1_os_negative_boundary_probe.py,
tests/m1/test_m1_scoped_worktree_probe.py, and tests/m4/test_m4_windows_scoped_workspace.mjs.

Each platform needs separately recorded positive and negative evidence, independent results and cleanup.
The existing frozen fixtures and original v1 qualification evidence confer **no v2 execution authority**.
No real execution path is enabled without separate owner policy authorization and all existing release gates.
