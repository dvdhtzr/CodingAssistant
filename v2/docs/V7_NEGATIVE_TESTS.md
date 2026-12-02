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

## Checkpoint V7a-1: M1 authorization domain

V7a-0 merged as #266 at `936574a`. The 27 new Domain cases in `M1IntentTests` are a direct port of the M2 smoke planning/authorization and fixed-fixture parser cases, plus explicit transition-table assertions.

- Test-only commit `0458c72` precedes implementation `88a593a`. No pre-implementation red run was performed in the continuation environment (no SDK). Owner-host Windows (2026-12-02, `4e02589`, PR #267): 470 total, 468 passed, 0 failed, 2 skipped, 7.784 s. Separate formatting/build and mutation-check results remain unreported.
- Planning and execution hashes are independent; the original legacy control plan is separate from the V3 implementation plan. Wrong project/version/hash, unapproved/superseded plan, missing preview, wrong approval, mutated host fingerprint and cancelled state are rejected.
- Strict M1 wire parser rejects modified scope even when its hash is recomputed. Known fields, fixed assignment/fixture, exact writable allowlist, mandatory restrictions, digest shapes and project/run/plan bindings are checked.
- Repeated exact intent matching, preview and authorization are idempotent in the domain. Global request-ID uniqueness, authoritative current plan load, atomic event sequences and persisted state transitions still need database-level tests. Active/recovery states exist in the transition table but no API or dispatch can enter them in this slice. The actual restart/cleanup checks are not yet ported.
- Start remains unconditionally unavailable after validation; the domain is not wired into an API, worker or transport.

### Required mutation checks before adapter behavior

In an isolated disposable checkout, verify that each intentionally removed guard makes its corresponding test fail (not merely a compiler failure). Restore the original code after each mutation; do not push mutations or use generated code. Record exact mutation, named failing test, exit status and clean restored test result.

| Guard to mutate | Test expected to detect it |
|---|---|
| Task-build closed start and side-effect boundary | Owner_scope_and_forged_execution_flags_cannot_dispatch_or_create_inference |
| Runtime registry execution flag | Owner_authentication_does_not_enable_any_runtime_profile |
| Static asset resolution / non-promotion | External_escaping_or_missing_assets_cannot_pass_static_preflight; Even_clean_linked_source_is_neither_verified_nor_executable |
| Current approved control-plan binding | Intent_requires_current_approved_plan_with_exact_project_version_and_hash; Supersession_revokes_existing_executable_approval |
| Separate execution approval hash | Preview_and_authorization_bind_distinct_hash_and_start_remains_closed |
| Exact current preview fingerprint | Changed_host_fingerprint_invalidates_approved_preview_even_with_recomputed_hash |
| Fixed scope and mandatory restrictions | Rehashed_scope_escalation_is_rejected; A_rehashed_removed_restriction_is_rejected; A_rehashed_foreign_control_binding_is_rejected |
| Closed start or terminal cancellation | Preview_and_authorization_bind_distinct_hash_and_start_remains_closed; Cancelled_authorization_cannot_be_reused |
| Recovery cannot return to authorized/start | Recovery_requires_reconciliation_and_never_reauthorizes_consumed_state |

These mutation checks are planned, not performed. Actual platform containment and evaluator qualification are separate.

## Checkpoint V7a-2: durable M1 intent and authorization

V7a-1 merged as #267 at `da0a680`. Six new HTTP/SQLite cases (initial four tests before production code; two additional database/binding negatives); expected total 476. Owner reported all green on requested Windows format/build/test and EF model checks (2026-12-02); exact counts/timings/output not supplied. No SDK in continuation environment. Mutation and platform checks remain outstanding.

- Exact current planning approval, request identity replay/conflict, separate executable approval, immutable host-supplied preview, cursor sequence, stale-plan rejection, cancellation and absence of new jobs/inference/engineering runs.
- Default host rejects caller-supplied preview; only a test-injected model-free provider supplies a valid fixture preview. Production start remains closed, even with an exact persisted approval. Missing/stale approval produces 404/409 before the unconditional 503 gate; no actual runtime or lifecycle invoked.
- Stale preview obtained before a plan revision is rejected at transactional admission; a nonexistent plan reference is rejected by the SQLite FK. Expanded cascade fixture proves parent deletion removes intents and events.
- Seven full control-plane route mappings and five staged mappings. Actual restart/reconciliation, active cancellation, fresh runtime fingerprint acquisition, receipt verification, mutation tests and platform qualification remain outstanding. No runtime gate changed.

## Checkpoint V7b: exact source scope and lineage

V7a-2 merged as #268 at `3f0b855`. Tests-first commit `958e40d`, implementation `6d732ed`, expanded negatives `6a50201`. Eleven additional cases: stable scope/digest with owner auth and cross-project denial; unproven writes; changed accepted response evidence; source bytes changed independently of file hash; non-latest/running source; three path mutations; preflight findings; superseded plan; inherited parent mismatch/cycle. Owner-host Windows (2026-12-02), checkpoint `16ba0e0` (PR #269): 487 total, 485 passed, 0 failed, 2 skipped, 8.304 s. Formatting-only fixes at `0df1cc4` and `16ba0e0`; separate final formatting/build results not explicitly supplied. Mutation and remaining adversarial evidence still outstanding.

The same read transaction binds current planning, source and lineage. A successful candidate is never verified or executable. Legacy scope hash remains distinct from the v2 lineage digest and combined review binding. Incomplete lineage now blocks scope itself. Future runtime admission must re-read and compare the combined review binding, not merely a final source fingerprint. No runtime admission or adapter is wired here. More adversarial vectors remain: explicit stale architecture/profile/model, duplicate paths (database NOCASE constraint), bounds, missing/reused lease, digest mutation and multi-ancestor evidence; cover these and mutation tests before adapter behavior. No live qualification.

## Checkpoint V7c-1: smoke consent and result integrity

V7b merged as #269 at `d4b9a0b`. Tests first `aed3cca`, pure parser/closed consent route `58e59c6`. Twenty-four additional cases (22 Domain, 2 Host). Owner-host Windows (2026-12-02), checkpoint `c3f31cf` (PR #270): 511 total, 509 passed, 0 failed, 2 skipped, 7.384 s. Separate formatting/build output not supplied; mutation and runtime qualification outstanding.

- Consent denies missing disclosure, mismatched scope or combined review binding (including changed inference evidence with unchanged source), unproven/unfinished/non-latest run, cross-project and anonymous calls. Exact consent and repeated requests with forged promotion flags still return 503 with no job, inference or engineering-run creation.
- Parser rejects forged VERIFIED/independent-functional-verification/runtime qualification/model flags, incorrect sandbox, missing cleanup, contradictory counts, missing/unknown/duplicate check names, malformed/oversized/duplicate/unknown top-level fields, containment failure masquerading as ordinary failed smoke, and unsafe successful diagnostics. Honest blocked report and functional failure stay unverified; complete positive is SMOKE_PASS_NOT_VERIFIED. Full wire shape checks no network, no host mounts, metadata shape and source/image digest syntax. Raw blocked diagnostics are never returned.
- No receipt store, runtime transport, independent host identity/digest or cleanup attestation, or evidence ingestion is wired. A valid report is only normalized content and not trusted evidence. Next V7c-2: durable exact binding and currentness, single-use admission and interruption, no result from caller/model, independently observed pins/source/cleanup. Do not admit any runtime until required mutation and platform gates are satisfied.

Mutation targets for this slice: remove isolation acknowledgement or combined review-binding comparison (Smoke_consent_requires_exact_scope_lineage_and_isolation_but_cannot_dispatch); allow missing cleanup, a promotion flag, contradictory check counts, or failed containment as functional failure (SourceSmokeResultTests). Mutations not run.

## Checkpoint V7c-2: durable source smoke evidence

V7c-1 merged as #270 at `e924dc6`. Initial eleven cases authored first at `7189c05`, store/domain at `db065ae`, schema at `9ed3e45`, additional exact binding and compact-report regression at `ed57c95`. Twelve new host cases. Owner-host Windows (2026-12-02), checkpoint `d3db18f` (PR #271): 523 total, 521 passed, 0 failed, 2 skipped, 11.071 s. EF command reported Build succeeded and `No changes have been made to the model since the last migration.` Separate formatting output not supplied; mutation and runtime qualification remain outstanding. Migration/snapshot manually authored; owner-host EF model consistency confirmed.

- Receipt request replay returns same identity with Created=false; changed pins/cross-project binding and a second unresolved admission denied. Owner-only evidence readback and cross-project denial; production POST cannot create evidence even with exact consent and forged report.
- Matching fixture observation and full report metadata permit normalized smoke-only record, never VERIFIED. Wrong receipt/review binding/observed pins rejected; wrong report image/archive/source/count, missing independent cleanup, inconsistent process exit or compact report cannot produce a pass. Raw child diagnostics are not stored.
- Changed source lineage prevents new reservation using stale consent and makes a historical recorded result non-current even with identical source. Restart marks unfinished receipt interrupted, rejects late completion/replay, blocks further reservations until independently reconciled. Unconfirmed cleanup remains unresolved; no actual cleanup is inferred.
- Tests inject observations directly into the internal store; no production result submission route, runtime transport, independently measured artifact source/archive or native cleanup producer. The future qualified binder must independently construct and match the archive/source/image identity and prove attempt ownership and cleanup. Real sandbox and process restart tests are still outstanding. Project deletion/cleanup coordination must be guarded before runtime enablement.

Mutation targets: remove request/pin/review identity comparison, current scope reread, full report metadata binding, independent cleanup/exit check, unresolved cleanup reservation guard or terminal interruption guard; corresponding SourceSmoke receipt host tests must fail. Deliberate mutations not run. No new execution authority.

## Checkpoint V7d-1: binder pins and non-executable admission preview

V7c-2 merged as #271 at `3f8bda5`. Tests first `af935da`, validators `fea268c`. Twenty new cases. Owner-host Windows (2026-12-02), checkpoint `129fc36` (PR #272): 543 total, 541 passed, 0 failed, 2 skipped, 12.494 s. Separate formatting/build output not supplied; mutation and runtime qualification outstanding.

- Real fixture file pin reads deny missing, relative, directory, substituted, changed and mismatched files; exact 12-module and 43-file closures preserved. Bounded output reader tests exact limit, overflow and cancellation.
- Historical identity guard rejects incomplete and duplicate groups, renamed cases, and reuse of each of the 23 historical attempt IDs. This is deliberately not full qualification policy or receipt-chain validation.
- Exact transport metadata checks reject changed attempt/admission/candidate/archive/dispatch-evidence/policy/adapter/evaluator/engine/source, count and byte bounds, forged promotion flags, invalid digest, duplicate and unknown keys. Current consent binds lineage and review identity, exact descriptor and actual canonical historical identity input; stale confirmation rejected; registry and adapter remain separately closed.
- Remaining: full historical receipt and chained policy/identity verification, host-owned config and exact archive/criteria, reviewed evaluation contract (V8 dependency), bounded actual process transport and cancellation, durable proposal/admission reservation and restart protection. No production process or admission wired. The synthetic identity fixtures cannot qualify a runtime.

Mutation targets: remove required pin key/content comparisons, output bounds, attempt reuse/duplicate/group checks, each transport field binding, consent binding or registry/adapter stop; corresponding EvaluationBinderTests and PilotAdmissionTests should fail. Deliberate mutations not run. No execution authority.

## Checkpoint V7d-2a: legacy qualification summary

- V7d-2a (partial V7d-2): tests first (`fbe4816`), then pure Domain legacy-summary validator (`cb77edb`). Seventeen synthetic model-free test cases authored. Owner-host Windows (2026-12-02), reported for checkpoint `b3763f5`: 560 total, 558 passed, 0 failed, 2 skipped, 12.094 s. Separate HEAD, formatting/build and mutation-check output not supplied. No schema changes. No .NET SDK in continuation environment. Require complete job-I/O response schema, 23 distinct attempt identities, exact policy descriptor wire hashes and original/upgraded policy consistency, cross-stage pin consistency, five recomputed legacy sorted-key chain links (including complete/build/dispatch), fixed/interruption separation and explicit false promotion flags. The base digest binds raw receipts unavailable in the summary and cannot be independently recomputed here. No receipt selection/readback, pinned inspector transport, independent raw-receipt/archive inspection or current host pin comparison is wired. No production consent changes, persistence, schema, route, runtime or promotion. 85/124 complete mappings, six staged. PR #273 merged at `786e610` by explicit owner authorization. Next: finish historical inspector binding and proceed with deterministic source archives and approved-plan criteria/review binding. V8 remains blocked; no synthetic approval in production. Mutation and actual platform qualification remain outstanding.

Negative cases: each derived digest changed independently, promotion flags, rehashed job/I/O pin mismatch, unsafe policy, missing stage, unexpected nested property, duplicate key, reused historical attempt, identical fixed/interruption receipt. Positive synthetic summary is structural only. Mutation checks must demonstrate failure of each associated guard; they have not been run.

## Checkpoint V7d-2b: pinned historical inspector binding

- V7d-2b (historical inspector binding): #273 merged at `786e610` by explicit owner authorization; authorized working branch fast-forwarded. Shared synthetic fixture and 19 additional model-free test cases authored before corresponding production behavior (`a3c415b`, `78954ce`, `fa860fb`, `42a3db6`); binding implementation `1ee9052`, fixed read-only transport `78522b4` and follow-up pin/path/error corrections through `de4ba4f`. Owner-host Windows (2026-12-02), reported for checkpoint `5adad8f`: 579 total, 577 passed, 0 failed, 2 skipped, 10.745 s. Separate HEAD, formatting/build and mutation-check output not supplied. Exactly ten distinct canonical receipt basenames in selected order; immutable owner-supplied pin snapshot; original 43-file closure plus independently supplied inspector and native I/O bridge hashes; verified canonical Node/Docker paths, rechecked pins before and after inspection. Recompute v1 dispatch 38-file and job 43-file wire digests independently and compare Node/Docker/bridge identities against current pins. Fixed Windows-only Node invocation of the existing v1 historical inspector over stdin with pinned Docker metadata queries, shell disabled, Node overrides removed, 60-second deadline and bounded stdout/stderr; cancellation/kill are best effort, not a cleanup claim. Historical assembly hashes are not substituted for current host identity. New v2 binding hashes exact receipt order, current pin set and validated raw summary. No production DI/HTTP/model exposure, owner configuration loader or historical receipt persistence; no live inspector invocation or actual ten-receipt host acceptance performed. The original JS inspector remains responsible for raw receipts/archives; synthetic responses do not prove that it ran. No new schema or endpoint mapping; 85/124 complete, six staged. No execution promotion, new native execution adapter or V8 review bypass. PR #274 merged at `c5b2373` by explicit owner authorization. Next: deterministic current source archives and approved-plan criteria/review binding; owner-local configuration/real inspection acceptance before production use. Remaining mutation and platform qualification gates are unchanged.

New model-free vectors: canonical ten-receipt selection, traversal/duplicate/partial names, missing bridge pin, mutation of each of the pinned executables/entrypoint/bridge/import, independently rehashed forged Node/Docker/module/bridge identities, caller mutation after preparation, malformed/oversized/blocked responses, exact shell-free launch metadata and cancellation before start. Fixture tests do not invoke a real process, Docker or generated program. Deliberate mutation tests and live read-only owner-host inspection acceptance remain outstanding.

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

## Checkpoint V7d-2c: deterministic source archives

- V7d-2c (deterministic source archives): PR #274 merged at `c5b2373` by explicit owner authorization. Test-first commit `87cbabf`; archive binding `e263866`, fixed ZIP32 writer `a16e0e7`, reference vector and additional bounds/alias tests `0b299dc`, exact index filename `6852bd2`. Ten additional model-free Host test cases. Owner-host Windows (2026-12-02), reported for checkpoint `c2dc8a6`: 589 total, 587 passed, 0 failed, 2 skipped, 12.146 s. Separate local HEAD, formatting/build and mutation-check output not supplied. Uses V7b's existing transactional verification snapshot and exact combined scope/lineage review binding; checks current approved plan/specification/architecture/model, latest complete source and preflight through the scope inspector. Revalidates ordered manifest, UTF-8 byte hashes/lengths and source fingerprint; 1–12 files, 65,536 bytes/file, 160,000 bytes aggregate plus existing source bounds. Enforces narrower legacy trusted ZIP parser path rules (ASCII safe paths, lowercase supported extensions, exact root index.html), rejects reserved DOS device names, case-aliased directories, NUL, leading BOM and invalid UTF-16 rather than silently changing bytes. Writes a fixed ZIP32 stored-entry wire format with ordinal names, CRC32, fixed DOS date 2000-01-01 and no extra fields, comments, compression, data descriptors, or OS-dependent metadata. Returns defensive byte copies and distinct archive digest and canonical scope/lineage/archive binding. Independent Python struct/zlib reference vector verified via zipfile with SHA-256 `57b931a08d66bbf37e15ac6fb45cac0740d5ac1b7226757ddaf4486f21edff46`; C# golden-vector assertion, framework ZIP roundtrip and negative tests are authored, not run here (no SDK). No claim of live JS consumer or Windows acceptance. Historical ZIP hashes are not reused; future admission must recapture the current binding in the persistence transaction. No schema, routes, production runtime integration or gate changes; 85/124 full, six staged. PR #275 merged at `a98eb89` by explicit owner authorization. Next: V7d-2d approved-plan criteria and review binding, fail closed until the actual V8 reviewed contract dependency. Remaining live inspector acceptance, owner configuration, mutation and platform qualification outstanding.

## Checkpoint V7d-2d: exact evaluation review binding

- V7d-2d (approved-plan criteria and evaluation review binding): PR #275 merged at `a98eb89` by explicit owner authorization; authorized branch fast-forwarded. Tests first `5d587f6`, criteria capture `491bf4e`, separate review vectors `e1944c3`, coverage `c69e50f`, binding `7c63ada`, rehashed adversarial vectors `24deb28`, stored-outline shape check `2519f85`. Thirty additional model-free Host cases, expected 619 total (617 passed, 2 skipped if green), not measured. Capture from the existing transactional verification snapshot: exact current archive, source, scope and lineage; recompute the entire approved plan hash from the validated outline and reject unknown/duplicate stored outline fields, malformed or changed criteria. Derive every criterion ID as work-item ID plus one-based ordinal; preserve exact text, bound count and text, immutable criteria and scope, canonical criteria and input binding. No automatic evaluator selection. Explicit future V8 owner-host reviewed behavioral receipt must match project, Reviewed state, contract hash, current plan/specification/architecture/criteria, exact evaluator and structural coverage of all seven fixed Calculation Journal cases; absent/non-current/revoked receipt fails closed. Validate legacy non-executable admission preview, exact candidate and admission wire digests, current archive/source/scope/model/evaluator, qualification metadata, exact normalized reviewed mapping and false promotion flags. Bind raw descriptor hash plus receipt ID, contract, criteria and archive lineage to canonical v2 review digest; exact REVIEW EVALUATION acknowledgement and recaptured binding required. This is pure validation, not durable owner review or a runtime grant. Test-only synthetic mappings are deliberately not semantic approval and have no production registration. V8 still blocked by #238–#243; no actual reviewed contract provider, live pinned planning binder receipt/host verification, persistence or production route wired. No schema/endpoint changes; 85/124 full, six staged. No .NET SDK here; owner-host format/build/test required. V7d-2 validation checkpoint is complete only after reported tests and explicit merge. Next V7d-3: durable native proposal/admission single-attempt ledger (preserve closed gates; no synthetic V8 review). Outstanding before actual adapter behavior: V7b remaining adversarial and mutation cases, owner-local configuration and live read-only historical inspection/binder compatibility, actual contract review dependency, bounded trusted native transport, lifecycle/recovery and platform containment. V1 remains product until V10 explicit cutover.
