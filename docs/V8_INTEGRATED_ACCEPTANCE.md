# V8 integrated acceptance and remaining closeout gates

## Qualified baseline and current branch

Owner reported `V8_OPERATIONAL_CONVERGENCE_PASS` for `4f06f4afa618cad10bee3e5951815b5f13ac8bd9`. PR #321 explicitly authorized and merged at `d8ada883720ccf60fdd7e4e3ccdad60e19c22c3f`; direct comparison reports zero differing files. Numerical test totals were not supplied.

Branch `feature/v8-integrated-acceptance` adds integrated readback, cross-assignment acceptance, admission contention, new-host reopen and a minimal owner approval workspace. No schema change, runtime promotion, protected capture expansion or v1 cutover. All new qualification is pending owner Windows execution.

## Route reconciliation (30 V8 rows)

The historical 30 rows in PARITY.md remain the scope. The following grouping accounts for every row without promoting any unqualified behavior. Existing qualified unit/Host cases are evidence for the named bounded contract, not full v1 parity.

| Group | Rows | Current bounded contract and evidence | Remaining exit condition |
|---|---:|---|---|
| Lead and QA POST, latest, by-ID, cancel | 8 | Durable independent source-bound role jobs and receipts; #319 and #321 qualified fresh child roles and QA recheck | Integrated regression; record exact accepted behavior |
| Repair proposal POST, latest, triage GET/POST | 4 | Immutable proposals, owner and delegated classifications, adaptive remediation readback | Integrated regression and route-level receipt tests |
| Engineering issues GET | 1 | Exact occurrence and role projection, history and dispositions | Integrated regression |
| Engineering issues verify POST | 1 | Independent recheck and explicit disposition, not functional verification | Explicit replacement/disposition for original verification semantics; never mislabel static concerns |
| Repair cycle POST, latest, by-ID, cancel, list | 5 | Bounded repair admission and source commit, independent recheck, new authenticated GET history | Integrated multi-assignment history, recovery and regression qualification |
| Repair cycle resume-collaboration POST | 1 | No direct equivalent: interrupted or consumed lineage authority must never replay old inference or refund budget | Design explicit new-epoch owner continuation, or owner-approved replacement/retirement with exact no-replay semantics |
| Collaboration POST, preview, latest, cancel, resume | 5 | Qualified durable session lifecycle and autonomous exact-child epochs | New-host reopen and integrated regression; resume is not reuse of consumed lineage authority |
| Agent communications GET | 1 | Durable readback of accepted role-bound messages; no impersonation/public publisher | Integrated regression |
| Adaptive work plan GET | 1 | Receipt-bound operational intent and serial inherited assignment selection, advisory dependency plans | Original mutable operational graph semantics not established; explicitly reconcile with approved graph immutability |
| Upfront team authorization GET | 1 | Delegation and immutable lineage scope/budget, explicit confirmation; new session lineage-reference readback and UI | Reconcile broader v1 aggregate authorization contract |
| Run Atlas evidence GET | 1 | Existing Atlas and verification scope, source lineage; new delivery review and repair metadata | Consolidated exact-run Atlas/review/repair evidence replacement remains open |
| Run repair progress GET | 1 | Proposal recovery plus current project lineage readback, including static progress | Explicit historical run-scoped progress replacement/qualification |
| **Total** | **30** | | |

## New acceptance requirements

- Model-free Host: two distinct inherited work assignments with exact source binding, original approval scope, independent recheck and current delivery lineage readback; no unrelated file changes.
- Simultaneous initial admission attempts race the same atomic store transaction, plus a competing decision. Exactly one created job and one consumed slot. Dispose the first WebApplicationFactory and reopen a new real host on the same retained temporary data directory with a persisted unscheduled admission. Startup recovery interrupts it; exact replay returns the historical job without scheduling, inference or refund. This is a new host instance, not an OS process kill or arbitrary crash-window qualification.
- Independent delivery readback checks current role, job success, exact source, lineage, model digest and accepted report leases. Missing receipt invalidates current evidence. Repair lineage is reconstructed from the original authorization, persisted cycles and independent rechecks. Static closure is not a fresh final independent review, runtime verification, product acceptance or delivery authorization.
- New authenticated session lineage-reference and project repair-cycle-history routes; cross-project, anonymous and empty history tests. History is bounded and fails closed above 200 rows rather than silently omitting evidence.
- Separate browser workspace at `/observatory?workspace=coordination#coordination`. Uses existing browser session bootstrap; Observatory remains read-only. Current session and classified proposal are prerequisites. Default additional-concern opt-in false, file scope and 1–8 budget explicit, server preview checked, changed choices invalidate preview, exact typed digest confirmation required, no automatic mutation retry. Approval is not repair admission. UI displays durable status and delivery blockers; does not start repairs, mutate approved plans, authorize runtime execution or promote protected capture. Browser test uses intercepted fixture routes; real backend contract is tested independently by Host.
- `Test-V8IntegratedAcceptance.ps1` requires exact clean owner Windows branch/commit, format, build, complete model-free backend regression, EF consistency, locked npm install, frontend unit, build and both browser fixture tests. Reports and logs outside repo. Node/npm and installed Playwright Chromium required. No feature branch CI.

## Formal closeout

Require the integrated marker `V8_INTEGRATED_ACCEPTANCE_PASS` first. Then reconcile the still-open replacement/retirement decisions above and the historical intermittent restart failures using concrete evidence, not count-only certification. In particular, do not declare every V8 route Ported/Replaced or mark delivery allowed while independent final review, qualified runtime verification and product acceptance are absent. V7 restricted execution dispositions and AO4 sequencing remain unchanged. No new numbered milestone.


## Restart recovery qualification follow-up

Owner run at `260059ba85a1e158ebc70337cf744afe61309aef`: cross-assignment focused PASS, format/build PASS (zero warnings/errors), full backend 1,351 total, 1,323 passed, 27 skipped, one failed. The recurring `Restart_interrupts_an_inflight_repair_and_a_late_reply_neither_replays_inference_nor_saves_source` expected `Interrupted`, received `Failed` in repair recovery history. Static inspection identified a concrete lost-update race: startup recovery persisted `Interrupted` without the runner transition lock, and a detached in-flight job could later overwrite it when publishing its outcome. Correction serializes recovery, start and outcome publication in the same single-runner transition fence, rejects publication over a durable interrupted/terminal/different-attempt state, suppresses stale retry/successor hooks, completes interrupted attempt waiters, and refuses explicit resume while the previous worker is still registered. Deterministic application tests drain the late provider worker after success/failure/retry responses and assert unchanged durable interruption and no stale activity/replay. This is a single-runner recovery correction, not a claim of cross-process distributed job fencing. The integrated launcher now runs the three focused runner cases and five independent runs of the previously intermittent Host test before the full regression; no failures may be ignored. Corrected branch remains unqualified until owner Windows validation passes; EF and frontend stages have not yet executed on this PR. No migration or relaxation of source/authority gates.


Owner run at `d11035b8635aaa4bc3139771c43989ebf4ab7688` reached full backend after the focused recovery stages: 1,354 total, 1,326 passed, 27 skipped, one failed. The earlier restart test did not fail. The failing assertion in `Owner_authorized_repair_generates_exact_scoped_source_from_parent_and_keeps_parent_immutable` assumed `sourceWriteAuthorized` remains true on the admission response, but the service schedules the job before reading its current view; fast completion legitimately expires write authority. The fixture now holds the provider reply, checks the admitted and running views, releases the reply, verifies successful completion and explicitly asserts expired authority and disabled execution. Existing source/parent/provenance assertions are retained. Added focused gate before full regression. No production changes in this follow-up; Windows qualification still required.


## Combined PR #322 qualification (merged)

Owner Windows full backend/focused recovery/repair-authority gates and EF consistency passed at `9ad5e6fc027450d8d7f8ec8ea80b134a060880ba`: launcher advanced through frontend unit/build and Observatory browser PASS, then failed the coordination project accessible-name locator. Owner reported `V8_FRONTEND_ACCEPTANCE_PASS` at `b95dfd42479c93c17b49399232dd4a38ff4282b2` after fixing the exact accessible label and strengthening cross-project isolation. Direct GitHub comparison proves only Coordination.tsx and coordination.browser.test.mjs changed between the two heads. No backend changes. Combined acceptance, not a single-run V8_INTEGRATED_ACCEPTANCE_PASS marker. Final successful backend counts and detailed frontend counts were not separately supplied. PR #322 was explicitly authorized and merged at `382e81511db14dfc41d76654a220dbf62eeda907`; qualified head to merge has zero differing files. This supersedes all prior pending integrated qualification statements, not the remaining route or real behavioral-review requirements.
