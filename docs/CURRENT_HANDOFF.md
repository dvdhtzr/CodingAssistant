# CodingAssistant — current project handoff

## Checkpoint: December 2, 2026 — v2 V7d-1 merged; V7d-2a merged; V7d-2b merged; V7d-2c owner-host tests green; awaiting merge authorization

- **Build time fixed (#254):** `CodingAssistant.Phase2.Smoke` took about 18 minutes to compile because the CA1416 platform analyzer was doing whole-method analysis of its 4,900-line top-level method. `tests/Directory.Build.props` now suppresses CA1416/CA1422 for the v1 smoke projects only. They now build in seconds, and all three suites still pass.
- **v2 rewrite started (owner-approved):** [ADR V2-001](../v2/docs/ARCHITECTURE.md) defines a full rewrite in `v2/` (port everything; fresh database with v1's archived; EF Core). **V0 Foundation** is merged into `main`: solution, Domain primitives, EF Core persistence with migrations, durable job runner, activity outbox and SignalR hint hub, OpenAPI, logging policy, 87 tests, owner-host tests green. Collaboration/Review/Repair (V8) waits for the open AET PRs #238–#243. Progress since then is tracked in [v2/docs/SLICES.md](../v2/docs/SLICES.md): V1 (projects, inference, activity) and V2 (discovery, agent pipeline, Product Owner, skills) are merged, V3 (architecture decisions and implementation plans), V4 (delegation policy) and V5a (Code Atlas library), V5b-1 (source-only engineering runs) and V5b-2 (resume and inference provenance) are merged, and V5c (GitHub repository imports, the last V5 PR, #263) are merged. V5 is complete and owner-host green (388 tests: 386 passed, 2 skipped). Approvals in v2 remain planning only; v2 has no code execution.
- **V6a merged:** PR #264 at merge commit `8025e87`, with explicit owner authorization. Owner-host Windows tests at `9aa6248` passed: 419 total, 417 passed, 0 failed, 2 skipped, 8.468 s. Standalone format/build and mutation-check evidence were not separately reported.
- **V6b implementation:** owner authorized after #264. On `claude/eloquent-euler-98hff6`, all nine remaining V6 routes are implemented (76/124 implemented or replaced). Exact legacy contract download/hash, model qualification guard, non-executable task scope, idempotent acknowledgement/cancel, stale approval/manifest checks and cursor events. Start still returns 503 after gate checks. Owner-host Windows tests at `69f460f` (PR #265): 432 total, 430 passed, 0 failed, 2 skipped, 13.102 s. The additive migration/snapshot were manually authored; owner-host EF model consistency check built successfully and reported no changes since the last migration. Standalone solution-wide format/build and mutation-check results remain separately unconfirmed. See [V6b summary](../v2/docs/SLICES.md#v6b-summary). PR #265 merged at `9edc7ad` by explicit owner authorization; V6 is closed. Preserve remaining unreported verification evidence as such.
- **V7a-0:** owner authorized V7 negative tests before adapters. Eleven model-free cases authored for runtime registry, forged task scope and dispatch side effects, and static preflight non-promotion. No SDK in this session. Owner-host Windows at `e02e09e` (PR #266): 443 total, 441 passed, 0 failed, 2 skipped, 8.641 s. Separate solution-wide formatting/build and mutation-check results remain unreported; mutation checks required before adapter behavior. PR #266 merged at `936574a` by explicit owner authorization. See [V7 negative-first checklist](../v2/docs/V7_NEGATIVE_TESTS.md) for the remaining test vectors, including source lineage CaptureDigest and platform-specific isolation. No production implementation or execution gate changes. V8 remains blocked by #238–#243.
- **V7a-1:** owner authorized after #266. Negative tests first (`0458c72`), then pure M1 domain rules (`88a593a`): separate legacy control plan/approval, intent binding, strict fixed-fixture preview and exact executable approval, stale/cancelled/fingerprint rejection and closed start. 27 new Domain cases. Owner-host Windows at `4e02589` (PR #267, 2026-12-02): 470 total, 468 passed, 0 failed, 2 skipped, 7.784 s. Separate formatting/build and mutation-check results remain unreported. No persistence, route, migration or adapter yet; durable admission and recovery checks still pending. PR #267 merged at `da0a680` with explicit owner authorization; V7a-2 separately authorized. Mutation checklist in [V7_NEGATIVE_TESTS.md](../v2/docs/V7_NEGATIVE_TESTS.md); mutation and platform qualification not run. No production execution gate change.
- **V7a-2:** durable M1 control plans, intent and event storage; 12 authenticated routes (7 full port/replacements and 5 staged control-plane-only execution routes; 83/124 full coverage; owner-host reports green). Tests first (`50d9c00`), store/routes (`596291e`), migration (`7f8a2c1`), further transactional/FK negatives and cancellation split (`8f3f954`). Six new tests, expected 476 total. Owner reported all green on requested Windows format/build/test and EF model checks (2026-12-02); exact counts/timings/output not separately supplied. Production preview source disabled, start closed; no real process, model, runtime adapter or fresh fingerprint acquisition. Migration/snapshot manually authored, owner-host EF consistency required. Owner authorized continuation/merge; #268 merged at `3f0b855`. Mutation and platform qualification remain outstanding. See [V7 negative tests](../v2/docs/V7_NEGATIVE_TESTS.md).
- **V7b:** tests first (`958e40d`), then same-transaction verification-scope and lineage reader (`6d732ed`) and expanded scope/ancestry negatives (`6a50201`). Eleven new cases; formatting-only fixes `0df1cc4` and `16ba0e0`. Owner-host Windows (2026-12-02) at `16ba0e0` (PR #269): 487 total, 485 passed, 0 failed, 2 skipped, 8.304 s. Separate final formatting/build results not explicitly supplied; mutation checks outstanding. Legacy scope descriptor plus canonical v2 lineage digest and combined review binding; incomplete lineage blocks candidate, all outputs non-executable. Source/plan/spec/architecture/model/profile checks and ordered source-write/lease/parent chain. 84/124 endpoint mappings, owner-host tests green; five staged. No new migration, execution, runtime adapter or runtime admission. PR #269 merged at `d4b9a0b` by explicit owner authorization; V7c authorized; remaining adversarial vectors and mutation checks in [V7_NEGATIVE_TESTS.md](../v2/docs/V7_NEGATIVE_TESTS.md). V8 still blocked. No cutover.
- **V7c-1:** tests first (`aed3cca`), then exact smoke consent and pure smoke-only result parser (`58e59c6`). 24 new cases. Owner-host Windows (2026-12-02) at `c3f31cf` (PR #270): 511 total, 509 passed, 0 failed, 2 skipped, 7.384 s. Separate formatting/build output not supplied; mutation and runtime qualification outstanding. Source-smoke POST staged: explicit container-only isolation consent + exact current scope and combined review binding, closed 503 on valid consent. Parser validates nine checks, consistency, cleanup claim, containment, false promotion flags and known metadata; normalized report is not independent runtime evidence. 84/124 full mappings, six staged. No schema, receipt persistence, runtime transport or execution. PR #270 merged at `e924dc6` by explicit owner authorization; V7c-2 durable smoke admission/receipt currentness/interruption and evidence readback; subsequent binder and adapter negative-first. Mutation and platform qualification, trusted host identity/pin/source/cleanup observations and remaining V7b adversarial vectors still outstanding. No cutover.
- **V7c-2:** tests first (`7189c05`), transactional store/domain (`db065ae`), schema (`9ed3e45`), further exact binding negatives (`ed57c95`). Twelve new cases. Owner-host Windows (2026-12-02), checkpoint `d3db18f` (PR #271): 523 total, 521 passed, 0 failed, 2 skipped, 11.071 s. EF command reported Build succeeded and `No changes have been made to the model since the last migration.` Separate formatting output not supplied; mutation and runtime qualification remain outstanding. Durable single-use receipt, current scope/lineage reread, exact host-observation and report pins, normalized smoke-only result, recovery to Interrupted/no replay, unresolved cleanup blocks next reservation. Readback owner-only; production POST closed and cannot reserve. Fixture observations only, no production runtime/host observation producer or actual cleanup. 85/124 full mappings; six staged. Migration `20261202145000_V7c2SmokeReceipts` and snapshot manually authored; owner-host tests and EF consistency confirmed; separate formatting output not supplied. PR #271 merged at `3f8bda5` by explicit owner authorization; V7d authorized. Remaining mutation, V7b adversarial, exact archive-to-source, native cleanup/deletion coordination and platform qualification outstanding; no adapter execution or cutover. V8 blocked.
- **V7d-1:** tests first (`af935da`), pure and read-only validation primitives (`fea268c`). Twenty new cases. Owner-host Windows (2026-12-02), checkpoint `129fc36` (PR #272): 543 total, 541 passed, 0 failed, 2 skipped, 12.494 s. Separate formatting/build output not supplied; mutation and runtime qualification outstanding. Exact 12 planning-module/43 pilot-file pin closures, bounded response reading, exclusion of 23 named historical attempt identities, strict candidate transport metadata and exact canonical consent preview including source lineage/review/host identity. No full receipt-policy chain validation, actual process transport, durable review/proposal/admission reservation or execution permission; both registry and adapter closed. 85/124 full mappings, six staged, no new schema. PR #272 merged at `b11f4f2`; V7d-2 authorized: full historical receipt/policy/chain validation and current archive/criteria/review binding, then durable native reservation and bounded host transport. Preserve V8 behavioral-contract-review dependency; no synthetic reviewed contract in production. Mutation and qualification remain outstanding. No cutover.
- **Continuation checkpoint:** only work on `claude/eloquent-euler-98hff6`; main remains `b11f4f22b153cc3063978e29e27230bbe7242969`. V7d-2a (partial V7d-2): tests first (`fbe4816`), then pure Domain legacy-summary validator (`cb77edb`). Seventeen synthetic model-free test cases authored. Owner-host Windows (2026-12-02), reported for checkpoint `b3763f5`: 560 total, 558 passed, 0 failed, 2 skipped, 12.094 s. Separate HEAD, formatting/build and mutation-check output not supplied. No schema changes. No .NET SDK in continuation environment. Require complete job-I/O response schema, 23 distinct attempt identities, exact policy descriptor wire hashes and original/upgraded policy consistency, cross-stage pin consistency, five recomputed legacy sorted-key chain links (including complete/build/dispatch), fixed/interruption separation and explicit false promotion flags. The base digest binds raw receipts unavailable in the summary and cannot be independently recomputed here. No receipt selection/readback, pinned inspector transport, independent raw-receipt/archive inspection or current host pin comparison is wired. No production consent changes, persistence, schema, route, runtime or promotion. 85/124 complete mappings, six staged. PR #273 merged at `786e610` by explicit owner authorization. Next: finish historical inspector binding and proceed with deterministic source archives and approved-plan criteria/review binding. V8 remains blocked; no synthetic approval in production. Mutation and actual platform qualification remain outstanding. See [SLICES](../v2/docs/SLICES.md) and [V7 negative checklist](../v2/docs/V7_NEGATIVE_TESTS.md).
- **v1 is unchanged and remains the product.** No gate, milestone or execution permission changed. v1 qualification evidence does not transfer to v2.

## V7d-2b continuation checkpoint

- V7d-2b (historical inspector binding): #273 merged at `786e610` by explicit owner authorization; authorized working branch fast-forwarded. Shared synthetic fixture and 19 additional model-free test cases authored before corresponding production behavior (`a3c415b`, `78954ce`, `fa860fb`, `42a3db6`); binding implementation `1ee9052`, fixed read-only transport `78522b4` and follow-up pin/path/error corrections through `de4ba4f`. Owner-host Windows (2026-12-02), reported for checkpoint `5adad8f`: 579 total, 577 passed, 0 failed, 2 skipped, 10.745 s. Separate HEAD, formatting/build and mutation-check output not supplied. Exactly ten distinct canonical receipt basenames in selected order; immutable owner-supplied pin snapshot; original 43-file closure plus independently supplied inspector and native I/O bridge hashes; verified canonical Node/Docker paths, rechecked pins before and after inspection. Recompute v1 dispatch 38-file and job 43-file wire digests independently and compare Node/Docker/bridge identities against current pins. Fixed Windows-only Node invocation of the existing v1 historical inspector over stdin with pinned Docker metadata queries, shell disabled, Node overrides removed, 60-second deadline and bounded stdout/stderr; cancellation/kill are best effort, not a cleanup claim. Historical assembly hashes are not substituted for current host identity. New v2 binding hashes exact receipt order, current pin set and validated raw summary. No production DI/HTTP/model exposure, owner configuration loader or historical receipt persistence; no live inspector invocation or actual ten-receipt host acceptance performed. The original JS inspector remains responsible for raw receipts/archives; synthetic responses do not prove that it ran. No new schema or endpoint mapping; 85/124 complete, six staged. No execution promotion, new native execution adapter or V8 review bypass. PR #274 merged at `c5b2373` by explicit owner authorization. Next: deterministic current source archives and approved-plan criteria/review binding; owner-local configuration/real inspection acceptance before production use. Remaining mutation and platform qualification gates are unchanged.

Only authorized working branch: `claude/eloquent-euler-98hff6`. Main: `c5b2373fab42d287b8fc6ebfd02f4a0ac28e8d9c`.

## Checkpoint: November 29, 2026 — post-reorg handoff baseline (read first)

This is the authoritative entry point. The sections below it are retained
history and may name pre-merge branches/commits; where they conflict with this
checkpoint on repository state, this checkpoint wins. It redefines no milestone
and opens no gate.

- **`main` tip:** `69d97c5`. CI green: *M0 Model-Free Checks* run #2052 **success**,
  *AET-8 real trusted sandbox regression* #50 **success**, plus the runtime-image
  and static-acceptance workflows green. Each gate is green at its latest
  path-triggered run (CI is path-scoped since #229).
- **Structure-only reorg (Phases A–D) merged and owner-host QUALIFIED.** Owner
  `Test-CodingAssistant.ps1 -Full` → **WINDOWS_FULL_PASS (144.74s)** at the reorg
  tip. Code now lives in domain subfolders (`src/CodingAssistant.Api/<Domain>/`),
  `components/ lib/ styles/` (Web), grouped `docs/`, and `tests/{m0..m4}/`.
  Milestone identifiers (`tools/m0–m4`, `test_mN_*`, `M0_*`/`AET_N_*`) preserved.
  See [REORG_PLAN.md](REORG_PLAN.md). Behavior-neutral; no gate opened.
- **Model-free baseline reproduced this session (Linux, cloud):**
  `python3 -m unittest discover -s tests` → **425 pass / 2 skipped**;
  the 9 ps1 Node suites (`tests/m1`, `tests/m4`) via `node --test` → **204 pass / 0 fail**.
  No `dotnet`/Windows/live-model here, so the .NET smoke and browser suites and
  all live/owner-host qualification remain owner-host gates.
- **Branch reality reconciled.** `feature/autonomous-engineering-team` (`b24ecb6`)
  is **fully merged into `main`** (main is 148 commits ahead); **`main` is the
  authoritative branch carrying the full AET stack.** The "isolated branch / do
  not merge into main" language in older notes (incl. the AET-11 runbook header)
  describes the historical *pre-merge* state and no longer constrains `main`; the
  binding rule that still holds is: **do not merge *unqualified live-acceptance or
  execution-promotion* work without explicit owner authorization.**

### Roadmap position (see [tracker](AET_PROGRESS.md) and [acceptance audit](AET_ACCEPTANCE_AUDIT.md))

AET-0..AET-5 and AET-7 exist as implemented baselines; **AET-6** (autonomous
collaboration + repair) and **AET-8** (qualified build / functional verification)
are the active frontier; AET-9/10/11 not passed. Of the 20 mandatory scenarios:
**7 full model-free passes** (6, 10, 11, 12, 13, 16, 19), **13 model-free partial**,
**0 full acceptance passes**. Every partial collapses to the same gates:
live-model collaboration (AET-6/AET-11) + owner-host Windows runtime, plus the
deliberately-closed execution gate (AET-8).

### Critical path to a usable, self-completing product (strict sequence)

| Gate | What | Owner of the gate |
| --- | --- | --- |
| **G1** | AET-6 **live two-cycle convergence** (loop terminates; #210). Source-only; this is the "runs until complete" behavior. Model-free escalation/stall logic is green (`RepairProgressStore.Evaluate`, `RepairCycleCoordinator`); the five tripwire assertions are owner-host qualified (PR #235). **Run procedure: [G1 live convergence runbook](qualification/G1_LIVE_CONVERGENCE_RUN.md).** | owner-host + live local model |
| **G2** | `static-web` profile → `QUALIFIED` + `ExecutableViaRegistry` (capture pinned image digest + owner descriptor flip). Independent tests already gathered. | owner-host + owner approval |
| **G3** | #76 adapter qualified on **generated** source: real Windows positive run + 10 adversarial negative runs. Narrow Calculation-Journal adapter impl+qualification owner-approved (Nov 27); activation **not**. | owner-host, positive AND negative |
| **G4** | Owner lifts the two closed throws in `RequireExecutablePolicy` under exact plan/version/hash. | owner decision only |
| **G5** | First end-to-end slice: Calculation Journal generate→review→repair→`VERIFIED`→delivery-gate-honored (AET-11 live + AET-10). | owner-host + live model |

See [EXECUTION_PROMOTION_REQUIREMENTS.md](EXECUTION_PROMOTION_REQUIREMENTS.md) and
[AET-11 runbook](milestones/aet/AET_11_OWNER_HOST_QUALIFICATION.md) for the exact
requirements behind G2–G5. **None can be qualified in a Linux/CI session.**

### Exact next action

Owner decision between: **(a)** schedule the G1 live two-cycle convergence run on
the Windows host (source-only, opens no gate), or **(b)** author/verify the narrow
G3 generated-source adapter code + its model-free fixtures where `dotnet` runs
(owner host or a dotnet-capable session). Both are source-only and need no
execution-gate change. Update [AET_PROGRESS.md](AET_PROGRESS.md) in the same PR as
any substantive progress. Work on a `claude/` branch; open a PR; do not merge.

### Loose ends (owner UI action; cloud safety classifier blocks `git push --delete`)

- Delete merged branch `claude/inspiring-cannon-beid8g` (PR #232, reorg).
- `feature/autonomous-engineering-team` (`b24ecb6`) is merged into `main` and can
  be deleted. ~90 other stale merged `feat/*`, `cleanup/*`, `docs/*`, `feature/*`
  branches can be pruned when convenient.

---

## AET-8.3 continuation record (November 28, 2026)

Live tracker: [issue #216 — [AET] AET-8.3 Native Dispatch Integration and Qualification](https://github.com/dvdhtzr/CodingAssistant/issues/216). This section is the authoritative continuation state for AET-8.3 and supersedes older notes for that milestone only.

- **Current milestone:** AET-8.3 (E2–E5 integration, then F qualification). Branch `feature/aet8-native-recovery-completion` (ahead of `main` `1ce0ab7`; no PR).
- **Validated commit:** `e522e1e` (E1). Model-free validated on Linux + .NET 10.0.404: `CodingAssistant.Api` builds clean under warnings-as-errors; Phase 2 smoke **PASS 783** (= 786 on Windows; delta is the platform gate — `Program.cs` byte-identical to `48f2b12`); `node --test tests/m4/test_m4_native_exact_cleanup.mjs` **28/28**.
- **Completed capabilities (model-free / compile only; NOT native-qualified):** exclusive owner lease + single-use dispatch ownership (`BeginNativeDispatch`, steps 1–3 with preview-before-lease / revalidate-inside ordering); durable reservation + launch claim; independent cleanup observation shared under ownership (`ObserveNativeCleanupUnderLeaseAsync`, E1); transactional result+observation provenance binding (`RecordObservedNativeResult`, requires `archiveSha256==independently-observed JournalSha256`); terminal-failure vs cleanup-debt separation; startup/ revocation interruption without silent replay.
- **E5 regression added this session:** closed generated-source authorization gate (`RequireExecutablePolicy` fails closed — previously untested) and native provenance rejection (`PILOT_NATIVE_RESULT_UNCLAIMED`). Validation commands: `.\Test-CodingAssistant.ps1 -Full` (authoritative) or `.\Validate-NativeCleanup.ps1` (fast subset).
- **Key architectural finding:** the *generated-source* product dispatch (lifecycle steps 4–10) is intentionally un-completable now — `RequireExecutablePolicy` is hard-closed and `windows_job_fixed_io.mjs` accepts only frozen controls. The demonstrable E2 native-ownership lifecycle is the **frozen-source qualification** (`PilotWindowsJobSmoke`, step F), which is **Windows-only**. A cloud/Linux session cannot execute or qualify it.
- **Step-F native qualification — CURRENT PASS (November 28, 2026, owner Windows host):** `AET-8 WINDOWS_PILOT_JOB_OWNERSHIP_PASS` (evidence `qualifications\windows-static-web-3dfcf95ac112.json`) and `AET-8 WINDOWS_PILOT_JOB_IO_INTERRUPTION_PASS` (evidence `windows-static-web-91986de02895.json`). Real process ownership, fixed I/O, Job Object containment, successful + negative controls, running cancellation, owner crash interruption, exact container recovery and independent observation; `generated source: NOT_AUTHORIZED` throughout. Local host evidence only — not Linux CI, live-model or generated-source execution.
- **Outstanding work:** confirm whether a production method composing `BeginNativeDispatch` (owner-lease admission) with the native launcher is required for E2 beyond the now-qualified frozen lifecycle, or whether AET-8.3 is complete at the qualified-frozen level (generated-source dispatch stays closed by design — that is downstream #76 / execution-promotion, not AET-8.3). Then open a PR at the integration boundary (owner merge authorization required).
- **Known risks/blockers:** native dispatch, Windows Job Object containment and cleanup recovery can only be qualified on the owner's Windows workstation; historical evidence is not current qualification; do not weaken the closed executable-policy gate; do not misrepresent frozen-control dispatch as generated-source qualification.
- **Exact next task:** owner decision — open a PR for AET-8.3 (merge authorization required), or specify any remaining E2 code-level composition to draft for Windows qualification.
- **Downstream #76 update (November 29, 2026):** the host-owned *generated-source* dispatch integration is now wired on branch `feature/aet8-host-generated-dispatch` (from `main` `eccd3f3`). `PilotExecutionAdmissionStore.DispatchGeneratedCandidateAsync` composes `BeginNativeDispatch` with the native generated-dispatch launcher (`PilotWindowsJob.InvokeGeneratedDispatchAsync` → new gate-closed bridge `tools/m4/native_generated_dispatch_bridge.mjs` via `LoadNativeDispatch`), `RecordObservedNativeResult` and independent cleanup. It **fails closed on every platform** and opens no gate: all three closed barriers (`RequireExecutablePolicy`, `EvaluationExecutionAuthorizationStore.Authorize`, `requireGeneratedExecutionGrant`) and the frozen-control `StartFixed` allowlist are unchanged. Model-free Linux evidence only: API builds clean (warnings-as-errors); Phase 2 **PASS 805**; `test_m4_generated_zip_smoke.mjs` 96/96; `test_m4_native_exact_cleanup.mjs` 28/28. This is **not** generated-source or owner-host Windows qualification; the generated-source dispatch stays closed by design. Opening it requires exact owner authorization plus real Windows positive+negative runs and the separate executable-policy promotion. See [docs/milestones/aet/AET_8_VERIFICATION_EVIDENCE.md](milestones/aet/AET_8_VERIFICATION_EVIDENCE.md) and [docs/EXECUTION_PROMOTION_REQUIREMENTS.md](EXECUTION_PROMOTION_REQUIREMENTS.md). Owner-host validation: `.\Test-CodingAssistant.ps1 -Full`.

---

**Checkpoint: November 19, 2026 (updated after verified Dell M1.12 end-to-end coding PASS).** Read this before doing more work. This file is an operational checkpoint, not a replacement for `docs/IMPLEMENTATION_PLAN.md`, `docs/SECURITY.md`, or detailed append-only M0/M1 evidence records. Check live GitHub `main` and open PRs before relying on the commit information below.

## Goal and scope

Build a **local-first coding assistant**: .NET 10 Minimal API and React/TypeScript Mission Control (M2/M3), orchestrated through OpenClaw Gateway → ACPX → pinned OpenCode → local Ollama (M1), with approved Git worktrees, SQLite, SignalR, explicit plan/version/hash approvals, and independent OS containment. Linux Dell first; Windows independently qualified later. No cloud LLM fallback, no Azure spending, no unrelated repository changes, and no additional orchestration framework.

Contributors must follow `AGENTS.md`, `docs/IMPLEMENTATION_PLAN.md`, and `docs/SECURITY.md`. Use GitHub branches/PRs for repository changes; do not distribute ad hoc patch files. Keep existing local evidence under ignored `artifacts/` and do not solicit or publish secret-bearing logs. Respect the owner's approval rules for autonomous coding and remote Git operations.

## Real status (not inferred from mock tests)

| Gate | Assessment | Evidence boundary |
| --- | --- | --- |
| M0 — feasibility | **GREEN on Dell only** | Local `qwen3.5:4b`, OpenCode v2.3.0, rootless offline Podman: 9/9 frozen functional attempts; independently reviewed M0.18 evidence/acceptance. Does **not** qualify Windows or arbitrary autonomous operation. |
| Interactive MVP | **Available separately** | `tools/mvp/assist.py` can generate/review a proposal and apply only to an approved disposable copy. It calls local Ollama directly; **do not confuse it with the OpenClaw/ACP product architecture**. |
| M1 — secure orchestration | **YELLOW overall; M1.12 GREEN on Dell** | Real owner-approved Gateway → ACPX → OpenCode → Qwen turn completed, 6/6 digest-pinned host-verified local inference requests, 9 tool calls, 17 ACP events, and independent offline .NET evaluator `VERIFIED` on one disposable C# repair. The Gateway container was removed and all health checks passed. The broader durable-state, crash/reconnect, integrated negative testing and Windows gates remain open. |
| M1.11 — actual Gateway backend diagnostic | **GREEN on Dell** | Owner ran `tools/m1/gateway_backend_rpc_probe.py --prepare` after PR #56. Real Gateway health 3/3 HTTP 200; registered ACPX backend `doctor()` passed, ACP protocol v1 confirmed, disposable guest removed. Local ignored evidence: `artifacts/m1/gateway-backend-rpc-a1c64f120648.json`; derived local image ID `61f1a21dcdbe2f70181b8788641bee0f7fc9b249290ecacedeb793244e8d5eb6`. No coding session or model was attempted. |
| M2 — .NET 10 foundation | **IN PROGRESS; first control-plane slice** | Authenticated loopback-only Minimal API and private SQLite tasks / immutable plan versions / exact approval are implemented; real model-free HTTP/SQLite smoke tests run in CI. The API now also stores non-executable run intents and numbered SQLite events, exposes cursor-based replay and authenticated SignalR notifications, and can cancel a pending intent. It **does not invoke M1**, approve execution, cancel an active agent or provide Mission Control yet. See `docs/milestones/m2/M2_CONTROL_PLANE.md` and issue #73. |
| M3 — React Mission Control | **NOT STARTED** | Do not claim implementation. |

See `docs/milestones/m0/M0_STATUS.md`, `docs/milestones/m1/M1_STATUS.md`, and `docs/milestones/m1/M1_GATEWAY_DISCOVERY.md` for accumulated historical detail. Older sections retain intermediate BLOCKED/YELLOW states and should not override this checkpoint.

## Latest Dell verification — M1.12 GREEN (integrated coding, not overall M1)

On November 19, 2026, the owner explicitly approved a new exact
SHA256 plan (`0349c4327de288058ca556289e09839235db3e84bc699e06b1fbd0582dc5cd06`)
for the fixed disposable `02-build-repair` project under
`qwen3.5:4b` on main `191a7b0`. The actual OpenClaw Gateway,
ACPX and OpenCode coding path completed, with **6/6 host-verified**
local Ollama requests (**0 failed, 0 denied**), **17 ACP events**,
**9 tool calls**, **three healthy Gateway endpoints** and independently
verified offline .NET repair (`VERIFIED`). Disposable container
cleanup was confirmed. PID accounting: limit 256, peak 107, limit-hit
events 0; the peak crossed the previous 96 limit. The previous
abort-on-startup incidents were plausibly related to that old cap,
but prior failures lack comparable cgroup counters.

**Real Dell acceptance evidence:**
`artifacts/m1/m112-approved-coding-4a73cdebeebf.json` (local,
Git-ignored; not available on GitHub). The displayed run status
`GATEWAY_APPROVED_CODING_PASS` is verified by the owner's console
output, not independently reproduced on this GitHub connector.
This validates a single frozen disposable repair, not arbitrary real
repos or Windows and not the remaining M1 run-state/security gates.

## After M1.12: finish M1 in cohesive product slices

1. **M1.12 integrated coding is GREEN on Dell** for the fixed and owner-approved disposable C# task. Do **not** create more preflight-only milestones or rerun this already-passed slice without a regression reason. Preserve its pinned local model, exact approval, host-verified requests and independent evaluation.
2. Deliver **durable run state**, cancellation/pause, crash/reconnect reconciliation, idempotency, and integrated hostile-operation denial/negative tests in cohesive product-facing functionality. Evidence must survive process failure without relying on the guest's self-report. No arbitrary owner repo access until its separate containment and authorization tests pass.
3. Independently qualify Windows/WSL2 if development moves to the more powerful Windows workstation; Dell-specific results do not automatically transfer.

Then follow the approved sequential M2 (.NET API, SQLite, approval/observability, SignalR) and M3 (React Mission Control) plan. Prefer a meaningful end-to-end feature and acceptance criteria to more tiny discovery-only PRs. Never downgrade containment or authorization to make a diagnostic turn green.

## Operating guidance for the next chat

- Inspect the current GitHub tree, this handoff, milestone plan, security rules, most recent PRs and exact blocking evidence **before implementing**.
- Treat documentation of historical commands as history, not instructions to rerun every preflight.
- Explain what is **verified**, what is **only mocked/recorded**, and what is **unverified**.
- Preserve valid M0 functionality and do not modify unrelated projects.
- Avoid long questionnaires; make bounded implementation decisions from the approved architecture and bring the owner only genuine tradeoffs or necessary local runtime verification.

## V7d-2c continuation checkpoint

- V7d-2c (deterministic source archives): PR #274 merged at `c5b2373` by explicit owner authorization. Test-first commit `87cbabf`; archive binding `e263866`, fixed ZIP32 writer `a16e0e7`, reference vector and additional bounds/alias tests `0b299dc`, exact index filename `6852bd2`. Ten additional model-free Host test cases. Owner-host Windows (2026-12-02), reported for checkpoint `c2dc8a6`: 589 total, 587 passed, 0 failed, 2 skipped, 12.146 s. Separate local HEAD, formatting/build and mutation-check output not supplied. Uses V7b's existing transactional verification snapshot and exact combined scope/lineage review binding; checks current approved plan/specification/architecture/model, latest complete source and preflight through the scope inspector. Revalidates ordered manifest, UTF-8 byte hashes/lengths and source fingerprint; 1–12 files, 65,536 bytes/file, 160,000 bytes aggregate plus existing source bounds. Enforces narrower legacy trusted ZIP parser path rules (ASCII safe paths, lowercase supported extensions, exact root index.html), rejects reserved DOS device names, case-aliased directories, NUL, leading BOM and invalid UTF-16 rather than silently changing bytes. Writes a fixed ZIP32 stored-entry wire format with ordinal names, CRC32, fixed DOS date 2000-01-01 and no extra fields, comments, compression, data descriptors, or OS-dependent metadata. Returns defensive byte copies and distinct archive digest and canonical scope/lineage/archive binding. Independent Python struct/zlib reference vector verified via zipfile with SHA-256 `57b931a08d66bbf37e15ac6fb45cac0740d5ac1b7226757ddaf4486f21edff46`; C# golden-vector assertion, framework ZIP roundtrip and negative tests are authored, not run here (no SDK). No claim of live JS consumer or Windows acceptance. Historical ZIP hashes are not reused; future admission must recapture the current binding in the persistence transaction. No schema, routes, production runtime integration or gate changes; 85/124 full, six staged. Next after explicit owner authorization to merge PR #275: V7d-2d approved-plan criteria and review binding, fail closed until the actual V8 reviewed contract dependency. Remaining live inspector acceptance, owner configuration, mutation and platform qualification outstanding.
