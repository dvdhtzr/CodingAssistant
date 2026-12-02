# V7 closeout and V8 dependency resolution — proposed owner decision

2026-12-02. Baseline main `ae8882503c6a85311c1a7135a3d1686227f42658` after owner-authorized merge of #288. Owner Windows suite 806 total / 803 succeeded / 0 failed / 3 skipped (31.705 s) at tested checkpoint `71736518`. Historical read-only owner compatibility passed separately in #287. This decision changes no runtime behavior, no schema and no authority. **Pending explicit owner approval.**

## Verified stabilization stack

All six PRs remain open. #238, #239 and #240 report nonmergeable against their current PR base; #241, #242 and #243 report mergeable against their respective stacked bases, not necessarily main. Do not merge or close them on the basis of this audit alone.

| PR | Exact head | Existing branch | Proposed disposition |
|---|---|---|---|
| [#238](https://github.com/dvdhtzr/CodingAssistant/pull/238) | `e91a26cb6e44f4be04004cb7c86e330e3a681bc4` | claude/upbeat-ptolemy-97op6n | Close unmerged after approval; conservative advisory paths in V9. |
| [#239](https://github.com/dvdhtzr/CodingAssistant/pull/239) | `9281ad0d9e2cf26cbdc5f790d130b80230eb2c5e` | claude/g1-review-evidence-recovery | Close unmerged after approval; exact retry evidence in V8. |
| [#240](https://github.com/dvdhtzr/CodingAssistant/pull/240) | `a4e2d351cb41aa1dec46c05a8740357e453c5506` | feature/aet-stabilization-r0 | Close unmerged after approval; retain R0 audit, roadmap and qualification/status records. |
| [#241](https://github.com/dvdhtzr/CodingAssistant/pull/241) | `f4dd6a3fd1d1b25c471666af96a3990b1fac9f2d` | feature/aet-stabilization-r1 | Close unmerged after approval; reuse v2 AgentContract pipeline. |
| [#242](https://github.com/dvdhtzr/CodingAssistant/pull/242) | `482e6ec0e3c3ee9cff1da0712e896b1565e4ae31` | feature/aet-stabilization-r2 | Close unmerged after approval; exact durable independent recheck in V8 using existing jobs/leases. |
| [#243](https://github.com/dvdhtzr/CodingAssistant/pull/243) | `e348beb2b475accb13812e24dfc1e3c101875f84` | feature/aet-stabilization-r3 | Close unmerged after approval; authoritative final stacked source reference, not qualification. |

GitHub comparisons verified #239/#241/#242 are ancestors of #243 (96/81/26 commits ahead, zero behind). #238 is independent; #243 separately implements the conservative repair-scope helper. #240 is independent documentation, not an ancestor of the implementation stack. The original common baseline is `d0eb62fad692463c90e035962a13f6fa82686951`. Selected v1 production files (IssueVerificationStore, CollaborationCoordinator, AgentRoleModelSettings and TechnicalLeadStudio) are unchanged on current main relative to that baseline; the final stack differs. MafResponseRunner and repairScope.ts exist on #243 but not main. The old implementation is therefore not already merged or proved redundant.

## Preserve before closure

Keep all six branch refs and exact heads; no branch deletion, force push, squash or cherry-pick of v1 code. Add closure comments pointing here and the exact final reference, only on explicit owner authorization. Retain immutable references:

- [R0 audit](https://github.com/dvdhtzr/CodingAssistant/blob/a4e2d351cb41aa1dec46c05a8740357e453c5506/docs/AET_STABILIZATION_R0_AUDIT.md), [exit review](https://github.com/dvdhtzr/CodingAssistant/blob/a4e2d351cb41aa1dec46c05a8740357e453c5506/docs/AET_STABILIZATION_R0_EXIT.md), [roadmap](https://github.com/dvdhtzr/CodingAssistant/blob/a4e2d351cb41aa1dec46c05a8740357e453c5506/docs/AET_STABILIZATION_ROADMAP.md), [status/evidence](https://github.com/dvdhtzr/CodingAssistant/blob/a4e2d351cb41aa1dec46c05a8740357e453c5506/docs/AET_STABILIZATION_STATUS.md).
- [Final stacked implementation](https://github.com/dvdhtzr/CodingAssistant/tree/e348beb2b475accb13812e24dfc1e3c101875f84), [R3 diagnostics](https://github.com/dvdhtzr/CodingAssistant/blob/e348beb2b475accb13812e24dfc1e3c101875f84/docs/qualification/R3_INDEPENDENT_FINDING_RECHECK.md), [R4 integrated feedback](https://github.com/dvdhtzr/CodingAssistant/blob/e348beb2b475accb13812e24dfc1e3c101875f84/docs/qualification/R4_FAST_FEEDBACK.md).

R0 status: design/source audit complete, original qualification open. R3 bounded screening accepted for source-only R4 entry, not full role qualification. R4 historical continuous 9 checks and scope negatives 15 checks passed; later fixed policy and legacy-review focused 21 checks passed at bda84c2f. Final #243 test-project split was not owner-validated at its exact head. The old live source-only pilot escalated; no live six-role convergence, functional verification or runtime promotion. Preserve failures and limitations; do not transfer v1 evidence to v2.

## V8 port contract (no new milestones)

Use the existing v2 Domain, Application, Infrastructure, AgentContract, JobRunner, inference leases, exact source lineage, activity and authenticated endpoints; no second response pipeline or duplicate job scheduler.

1. Independent Lead and QA review and findings: exact project/run/current source/plan/specification/architecture/role/model binding; actual cited source line and verbatim evidence, bounded retry with corrective excerpt from host source, no rejected raw model text echoed, no silent finding withdrawal; cancellation and stale evidence fail closed. Static review is not functional verification.
2. Review-to-repair-to-recheck: separate exact logical action admission and bounded attempts, durable claim and receipt/step link atomically committed; preserve independent reviewer and scope, no repeated completed work, no automatic coding/dispatch replay, distinguish interruption from cancellation, revalidate current evidence and role/model on resume. Preserve genuine/uncertain blockers and historical negative findings. Same-source replacement review must not erase an obsolete model's Major/Critical findings without exact eligible independent reassessment.
3. Collaboration, repair cycles/proposals, root cause, upfront authority and adaptive work plan: port existing 30 V8 rows with current source/plan bindings and bounded delegated writes; deterministic transition to AwaitQualifiedVerification only when actual evidence allows it. No model may widen authority, treat smoke as verified, or accept delivery.
4. Actual independent behavioral-contract review for the V7 ledger: inspect the existing V7 evidence reader/validator seam and implement a durable real review producer with current exact criteria/evaluator/contract binding; absent/stale/revoked/unsupported review cannot authorize preparation. Never fabricate Reviewed state from owner click, synthetic mapping, static review or fixture qualification. Then integrate accepted review with V7 native planning/admission and delivery readback.
5. Preserve latest owner model policy from #243: PO/SA/TL/Lead qwen3.5:9b; SE qwen2.5-coder:14b; QA qwen3.6:35b-a3b. Configured owner-local fixed roster, no routine project overrides, selectors, cloud fallback or automatic pulls; missing model fails closed. Historical model identities unchanged. Current v2 RoleModelService still permits selection writes; reconcile with this policy as part of the port, preserving only explicit owner-controlled configuration and test fixtures. V9 removes UI selectors and carries forward conservative editable plan-derived exact repair-path suggestions (#238 and #243); no automatic repair consent.

## Finite remaining V7 dependency disposition

Current PARITY: 85/124 fully ported or replaced; 9 staged; 30 not started (all V8). V7 is 10/19 complete, 9 staged, all mapped. Do not change these counts without actual completed behavior and owner validation.

- Seven staged M1 routes (plan GET/POST, authorization, start, cancel, recover, result): distinct Linux M1.12 rootless fixed-fixture path, not Windows static-web. Adapter/lifecycle and exact result/cleanup reader remain unimplemented/unqualified. Preserve default denial. Existing architecture requires this port and separate qualification unless owner explicitly approves retirement/replacement; no automatic scope reduction.
- Source smoke POST: real bounded adapter, independent result and cleanup confirmation, durable receipt; no runtime qualification inferred from existing receipt or historical observer.
- Delivery evidence GET: actual independent reviews/findings/repair/model-use/result and acceptance projection; depends on V8.
- Windows native generated execution: actual reviewed contract, owner configuration, bounded dispatch/evaluator/result integration, exact containment and active removal/cross-installation/session qualification; adversarial and deliberate mutations still outstanding. Historical read-only compatibility is not current dispatch qualification.

**Proposed sequencing decision:** permit V8 to start once the six old PRs are closed with preserved refs. Keep V7 integration explicitly open, particularly behavioral-contract-dependent native execution and delivery; finish these with V8 rather than require a nonexistent V8 producer before V8 can begin. Work through the existing remaining routes and security gates before cutover; do not mark V7 done or promote any execution path. No V7 sub-slice numbering. No new qualification repetitions unless required by concrete evidence/gate. v1 stays the product until explicitly authorized V10 cutover. The seven Linux M1 routes remain in approved scope unless separately changed by the owner.

**Owner decision required:** approve closing #238–#243 unmerged (preserving refs and recorded contract), and beginning V8 while V7 integration remains open. This is a scheduling/legacy PR disposition decision, not approval to drop parity, enable execution or cut over. Until approved, neither closure nor V8 entry occurs.
