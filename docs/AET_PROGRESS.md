# AET progress — living tracker

Checkpoint: 2026-11-28. Integration baseline inspected: `0b1ef0d4c9691098801f580c4a4feaf0af2bc7ec` (PR #225 merge). This is a status snapshot, not a new roadmap. The [original roadmap](AET_ROADMAP.md) defines the scope; [architecture](AET_ARCHITECTURE_V1.md) defines the approved design. Historical owner reports are not independently reproduced by the GitHub connector.

## Milestones

| ID | Scope (short label) | Evidence/status at checkpoint |
| --- | --- | --- |
| AET-0 | Baseline validation | Owner approved original baseline b306203e; historical implementation proceeded. Full original exit evidence not re-audited here. |
| AET-1 | Communication and authority | Implemented baseline documented in [AET-1](AET_1_COMMUNICATION_AUTHORITY.md); complete acceptance not re-audited. |
| AET-2 | Live activity | Implemented baseline documented in [AET-2](AET_2_LIVE_ACTIVITY.md); complete acceptance not re-audited. |
| AET-3 | Independent reviewer | Implemented baseline documented in [AET-3](AET_3_INDEPENDENT_LEAD_REVIEW.md); complete acceptance not re-audited. |
| AET-4 | Unified issues | Implemented baseline documented in [AET-4](AET_4_UNIFIED_ISSUES.md); complete acceptance not re-audited. |
| AET-5 | Adaptive planning | Implemented baseline documented in [AET-5](AET_5_ADAPTIVE_WORK_PLAN.md); complete acceptance not re-audited. |
| AET-6 | Autonomous collaboration and repair | Substantial infrastructure exists; convergence remains open under [#210](https://github.com/dvdhtzr/CodingAssistant/issues/210). Mandatory independent recheck fix merged in PR #223 (`2a81b8a`, regression fixture `0a0eeb0`); Owner-reported WINDOWS_FULL_PASS (16/16, 525.11s, November 28) on the preceding checkpoint; live-model convergence acceptance pending. |
| AET-7 | Resource scheduling and recovery | Implemented baseline documented in [AET-7](AET_7_INFERENCE_SCHEDULING.md); complete acceptance not re-audited. |
| AET-8 | Qualified build and functional verification | ACTIVE; trusted fixture and native lifecycle qualification reported; generated-source adapter and promotion outstanding. |
| AET-9 | Engineering Floor | Existing UI is reusable; polished six-workstation, real-event, Code Atlas and usability acceptance not established. |
| AET-10 | Delivery gates and retrospective | [Delivery evidence infrastructure](AET_10_DELIVERY_EVIDENCE.md) exists; actual verified automatic delivery not established. |
| AET-11 | Full real-model end-to-end qualification | [Owner-host runbook](AET_11_OWNER_HOST_QUALIFICATION.md) exists; not a pass. |

## Current execution work

- PRs [#217](https://github.com/dvdhtzr/CodingAssistant/pull/217) and [#218](https://github.com/dvdhtzr/CodingAssistant/pull/218) reported merged: native dispatch/recovery and seven-state verification ladder.
- PR [#219](https://github.com/dvdhtzr/CodingAssistant/pull/219) merged at d10af8a; [#220](https://github.com/dvdhtzr/CodingAssistant/pull/220) merged at b51329c, verified via GitHub. Static-web profile is QUALIFIED for the trusted verification lane, with pinned image digests; ExecutableViaRegistry remains false.
- Owner handoff reports WINDOWS_PILOT_JOB_OWNERSHIP_PASS, WINDOWS_PILOT_JOB_IO_INTERRUPTION_PASS, WINDOWS_TRUSTED_INTEGRATED_EVALUATOR_PASS (security 10/10, working 7/7, broken/spoof rejected, cleanup confirmed); Calculation Journal fixture 9/9 Windows and Linux; WINDOWS_FULL_PASS, Phase 2 789 checks, native cleanup 28/28. These are bounded historical results, not live-model or generated-source execution qualification.
- PR [#221](https://github.com/dvdhtzr/CodingAssistant/pull/221) merged at `9e66ec35`: strict local model digest observation and ten model-free assertions. Owner reported full Windows validation passing before merge. Observation is not historical generation attestation.
- All three execution barriers remain closed: RequireExecutablePolicy, EvaluationExecutionAuthorizationStore.Authorize, and requireGeneratedExecutionGrant in static_web_candidate_dispatch.mjs.
- AET-8 branch `feature/aet8-inference-provenance`: digest observation storage `b7d8b83`, accepted lease transaction `4a0dc2f`, transport `0eedbe6`, response/changeset binding `f1c7f4b`, `5c72a1a`, `4886273`, source transaction `fcdc23c`, pre-source fingerprint `3704b43`, empty-source and deletion corrections `a37bcbacf`, `fa82cc8`, model-free fixture `ab8cf90`. Owner reported Phase 2 model-free acceptance PASS (795 checks) at `d3829b5` after fixture naming fix `b6c02a6` and canonical changeset correction `d3829b5`. Owner subsequently reported WINDOWS_FULL_PASS (16/16 stages, 509.65s, November 28) at `6c577c4`; local evidence only, not Linux CI, live-model or generated-source execution qualification. Catalog bracketing is not immutable model attestation; inherited source chain and actual dispatch authorization remain outstanding. No execution gates opened.
- PR #224 merged at `22c3ef4`; inference provenance and transactional source binding accepted on owner Windows host.
- AET-8 branch `feature/aet8-source-lineage`: transactional resume/repair inheritance (`8c635cc`, `c1dcf41`, `726f54d`), bounded recursive lineage validation and all-source-write ledger (`f91a11e`, `63f7b76`), regression fixtures (`8d1fa0a`, `caf0321`). Owner reported WINDOWS_FULL_PASS (16/16 stages, 546.64s, November 28) at `caf0321`. Historical missing evidence remains ineligible; synthetic positive lineage does not establish live-model provenance or execution authority.
- PR #225 merged at `0b1ef0d`; inherited-source provenance accepted by owner-host Windows regression.
- AET-8 branch `feature/aet8-generated-adapter`: deterministic source-lineage digest (`17dd5d0`), single-attempt consent identity and authorization/dispatch provenance checks (`251173e`), model-free regression fixtures (`4ac4efe`). Owner reported WINDOWS_FULL_PASS (16/16 stages, 542.94s, November 28) at `4ac4efe`. The existing closed execution policy remains unchanged; this is not native generated-source adapter qualification.
- Next: merge the adapter binding PR after owner approval and applicable checks, then complete #76 actual host-owned generated-source dispatch integration and qualification, retaining exact single-attempt consent and all existing isolation and cleanup requirements. Obtain exact owner authorization before any generated-source qualification; real Windows positive and negative runs and independent evidence are required. Final policy promotion is separate owner approval. Preserve #92 scope, no auto-replay and independent cleanup evidence. See [execution promotion requirements](EXECUTION_PROMOTION_REQUIREMENTS.md).
- Owner directed AET-6 convergence correction before resuming AET-8. Host now mandates ordinary as well as recovery independent rechecks when recheck is the sole non-escalation action; deterministic issue ordering, existing authority checks unchanged. The existing fixture now tries premature escalation at the recheck boundary. Owner reported `Test-CodingAssistant.ps1 -Full` PASS (16/16, 525.11s, November 28) after code and fixture changes; live two-cycle convergence remains an owner-host gate. Then resume #76 and finish AET-9, AET-10, AET-11 as originally defined, not as renamed in later handoffs.

## Acceptance tracking

All 20 scenarios in the original roadmap remain mandatory. Do not mark any as passed without specific reproducible evidence. This initial recovery has not individually re-audited them. Record each scenario's test command, commit, platform, outcome and evidence boundary as it is validated; absence of evidence is not a pass.

## Continuation protocol

Read AGENTS.md and all three AET documents before changing behavior. Verify live branch/PR state; this snapshot may be stale. Update this file in the same feature PR as substantive milestone progress or qualification evidence, and carry forward the exact next implementation action and genuine owner blocker. Do not replace the original roadmap with a chat summary. Run local checks rather than unnecessarily invoking GitHub Actions. Never merge main without explicit owner authorization. Keep private owner-host logs out of Git.
