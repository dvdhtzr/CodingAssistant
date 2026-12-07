# V8 closeout ledger — route qualification recorded

## Qualified integration baseline

PR #322 merged at `382e81511db14dfc41d76654a220dbf62eeda907`. See [combined evidence](V8_INTEGRATED_ACCEPTANCE.md#combined-pr-322-qualification-merged): exact backend head `9ad5e6fc027450d8d7f8ec8ea80b134a060880ba`, frontend head `b95dfd42479c93c17b49399232dd4a38ff4282b2`, two intervening frontend-only changes and zero files differing at merge. This is not an actual-model six-role or runtime verification claim.

## Route dispositions

All 30 historical V8 endpoints remain in scope. 24 existing bounded v2 counterparts have owner-qualified integration evidence; record their replacement contracts, not unrestricted legacy behavioral equivalence. The following five dedicated routes were implemented on feature/v8-closeout and qualified by owner V8_CLOSEOUT_PASS before merge #323. The final issue-verification row remains Staged, not retired.

| v1 route suffix (project/task prefix omitted) | v2 replacement/contract | Status |
|---|---|---|
| GET agent-communications | Project durable receipt-bound communications, no arbitrary model-text publication | Qualified bounded replacement |
| POST/GET latest/GET preview/POST cancel/POST resume collaboration (5) | Project current source/policy session checkpoint, explicit TL decisions, exact resume revision, child epoch receipts and no automatic replay | Qualified bounded replacements |
| POST/GET latest/GET id/POST cancel Lead and QA reviews (8) | Separate durable role-bound jobs and complete exact-source report receipts; no functional verification | Qualified bounded replacements |
| POST/GET latest repair proposals, GET/POST triage (4) | Immutable review proposal, exact classification receipts, owner/delegated triage | Qualified bounded replacements |
| GET engineering-issues | Project/run exact issue occurrence history, dispositions, no silent closure | Qualified bounded replacement |
| POST/GET list/GET latest/GET id/POST cancel repair cycles (5) | Owner and scoped lineage admission, independent recheck, provenance, serial convergence, bounded history | Qualified bounded replacements |
| GET adaptive-work-plan | New project transactional readback of approved-plan revisioned operational graph, source/session, current proposal remediation plans and refusals. Existing graph proposal and session-bound remediation routes remain. Does not mutate approved outline or imply that every graph revision automatically controls lineage dispatch. | Qualified bounded replacement (#323) |
| GET upfront-team-authorization | New aggregate of current approved plan/policy, active or most recent session and bounded references to single-use/lineage approvals with consumption, scope and revocation. Separate explicit owner approvals; no combined plan-and-repair approval or automatic start. | Qualified bounded replacement (#323) |
| GET engineering-runs/{runId}/atlas/evidence | New one-transaction exact source, historical issue references and ancestral repair progress, graph built from captured files; join by exact file path/hash. Unverified static evidence, no execution. | Qualified bounded replacement (#323) |
| GET engineering-runs/{runId}/repair-progress | New ancestor traversal through requested saved run; validates exact persisted job bindings/inheritance, reconstructs only the requested lineage admission prefix; conventional contiguous bounded histories use existing advisory recovery rule. Discontinuous/mixed/unproven history cannot claim convergence. Historical prefix budget is at that boundary, not newly available authority. | Qualified bounded replacement (#323) |
| POST repair-cycles/{cycleId}/resume-collaboration | New explicit owner-confirmed session admission after an ordinary succeeded, latest generated repair with exact provenance; idempotent; no inference dispatch. Lineage repair refuses shortcut; use existing exact-child continuation or stopped-session recovery. No budget refund. | Qualified bounded replacement (#323) |
| POST engineering-issues/verify | Existing cycle-bound independent recheck and exact owner disposition support static evidence. Arbitrary issue-to-candidate independent verification outside a scoped repair still has no full equivalent. Do not declare replaced without explicit owner decision or an implementation. | Staged — standalone implementation pending qualification |

No automatic issue closure. No combined plan/repair consent, runtime execution or new model selector. Existing owner-authorized graph reorganization remains separate; serial autonomous lineage coordination does not alter the approved implementation outline. The five new routes are bounded redesigned counterparts, not a restoration of every legacy workflow.

## Delivery contract and unresolved dependencies

Current delivery route reconstructs source, plan, independent role receipts and repair lineage; this branch additionally preserves open same-source Major/Critical issues after a later clean review. Missing evidence is a blocker; final clean independent reviews do not constitute behavioral-contract review, runtime testing or product acceptance.

The V7 closeout disposition and V7/V8 dependency decision explicitly require a genuine independent behavioral-contract review producer and product acceptance. Source inspection of EvaluationReviewBinding and EfNativeEvaluationLedger shows the evidence consumer seam; the production reviewed-contract producer is not established by this PR. Neither runtime nor product acceptance may be fabricated from fixture or static evidence. Delivery remains Staged, and execution start/source smoke remain Staged behind owner execution promotion. V8 formal closure is not claimed: remaining issue-verification semantics, broader upfront and adaptive workflow decisions, genuine reviewed behavioral contract, model roster reconciliation and delivery acceptance must be resolved or explicitly re-scoped by owner. Do not silently move them to V9 or AO4.

## Qualification

Run `v2/Test-V8Closeout.ps1 -ExpectedCommit <exact head>` from the owner Windows Observatory worktree. It requires clean exact branch and remote commit, format/build, repeated restart/authority gates, focused historical prefix/Atlas/aggregate/resume/delivery tests, full model-free backend suite, EF consistency and frontend unit/build/browser regression. The marker V8_CLOSEOUT_PASS is qualification of this PR's route and delivery-readback changes, not automatic formal milestone closure. No schema change, no feature-branch CI, no merge without explicit owner authorization. No V8 sub-milestone numbers, AO4 deferred, V1 remains product.


## V8 behavioral acceptance — qualification pending

Owner reported `V8_CLOSEOUT_PASS` for exact PR #323 head `b772e6ca13d5d9ba2e6554f3f7a39916bcca5a98`. Explicitly authorized merge `651eec41c417ce6d03b1daae37bc0e5beefbcfc9`; comparison against qualified head shows zero differing files. Numerical totals were not separately supplied. The five bounded route replacements are now qualified (29/30 V8; 120/124 overall). Active branch `feature/v8-behavioral-acceptance` implements the last standalone issue-to-candidate route, durable independent QA behavioral-contract reviews, fixed owner-local roster and delivery readiness. See `v2/docs/V8_BEHAVIORAL_ACCEPTANCE.md` for scope and blockers. Run `v2/Test-V8BehavioralAcceptance.ps1` against the exact candidate commit on owner Windows. Model-free qualification is not actual-model acceptance. V8 stays active pending local qualification, real QA semantic evidence, trusted native binder integration, qualified runtime results and product acceptance; no execution promotion, AO4 or cutover authorized.
