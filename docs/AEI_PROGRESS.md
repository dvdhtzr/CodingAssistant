# CodingAssistant — AEI living progress tracker

**Roadmap:** [AEI_ROADMAP.md](AEI_ROADMAP.md), v1.0, owner-approved direction, 2026-12-15.  
**Status:** AEI-0 started (documentation and read-only inventory). All AEI acceptance markers remain unearned. Production execution remains disabled. No source changes, runtime qualification, or main merge.

> **Locations since 2026-12-22:** the code now sits under `src/`, not `v2/src/`. `CausalReviewerBenchmark.cs` moved to
> `src/CodingAssistant.Investigation` and `D12CausalBenchmarkTests.cs` to `tests/CodingAssistant.Campaigns.Tests`. The
> dated text below keeps the locations it was written with.

## Current checkpoint: AEI-0.1 — roadmap and baseline discrepancy

Owner approved the AEI direction and milestone sequence in conversation on 2026-12-15 and directed proceeding. Roadmap introduces AEI-0 through AEI-10 and makes evidence-driven, fixed-local-model improvement the outcome. Approval is not an authorization for generated-code execution, new permission grants, or merge into main.

Documentation base (GitHub observed on 2026-12-15): main fbb1942f64c9cead5755c5a83e7b507dca6f198f, tree 2756a2d88cf6412e2dea8d3a986c8fce8ddf9d03; feature/engineering-floor-experience f0214bec955ba82ac327ff83788ac728d3a69756 shares that tree. **This is only a documentation base, not a current qualified application baseline.** GitHub can resolve earlier EF6 R2 candidate 62c7a10f2d1dc74c88bbf1ab3799c15485e2f3a1 (tree e3f4f13a33bbd7599cedba2c776367cce79dbebf); owner-reported QA reference protocol running commit 3d4adc742cd212d7d3cb973814ac41eaa0827cde (reported tree 47fcffa2a8c785b7acc7985dacbbc2aa802c27c6) is not resolvable by GitHub connector. Accessible branch handoff leads with December 13 partial EF4.3a source checkpoint, behind owner-reported subsequent qualification. No inference is made about current owner branch, merge status, or whether the runtime candidate is the active checkout.

Read-only review of accessible AGENTS.md, CURRENT_HANDOFF.md, AET_PROGRESS.md, coordinated roadmap, ARCHITECTURE_EXTENSION_A1.md, DEVELOPMENT_PLAN_V2.md, and EXECUTION_PROMOTION_REQUIREMENTS.md confirms a pre-existing approved portable skill registry, exact source/model/resource authority, deterministic evaluator, bounded repairs, project-scoped durable coordination and security gates. Read reference repository concept list, harness analysis, orchestration, memory, skill discovery and advanced tool use. These features are mapping leads; current implementation status must be verified on the exact owner-approved current tree, not presumed. Do not duplicate A1/AK/MCP/V8/EF infrastructure.

**Next action (AEI-0.2):** owner-host read-only diagnostic (exact repo and origin guard, branch/HEAD/tree/clean status, recent commits, upstream and relevant refs, toolchain and installed-model catalog; no checkout/pull/push, no inference or execution). Reconcile current working and candidate baselines, prior acceptance evidence, outstanding EF/QA work and existing authorized roadmap order. Once reconciled, inventory code/tests for skills registry/AK retrieval, MCP broker, agent context assembly, model admission, orchestration/hook enforcement, review and causal evidence, evaluator, memory, Engineering Floor and security. Create a versioned mapping matrix with owners and gaps and benchmark charter for AEI-0 acceptance.

**Blocker to source implementation:** latest owner evidence is not fully reachable from this connector; exact active development baseline must be established first. No intermediate local build required for documentation-only checkpoint.

## AEI-0.2 — owner-host baseline readback and provisional source inventory (2026-12-15 18:58:30 EST)

Owner supplied AEI0_BASELINE_READBACK_COMPLETE. Initial invocation correctly rejected EISC (no modifications); successful invocation verified CodingAssistant repository and origin. Current checkout: feature/ef4-source-authority, HEAD 17f14ab674ca861e0b1ab039b99e62a3e14e1bf4, tree 9607a115102ab15c1699627c4abfd754356c21c5, clean, no configured upstream. Local main and cached origin/main both fbb1942f64c9cead5755c5a83e7b507dca6f198f. Both EF6 R2 62c7a10f2d1dc74c88bbf1ab3799c15485e2f3a1/tree e3f4f13a33bbd7599cedba2c776367cce79dbebf and QA reference 3d4adc742cd212d7d3cb973814ac41eaa0827cde/tree 47fcffa2a8c785b7acc7985dacbbc2aa802c27c6 exist locally; branch containment output was empty for each. This does not establish their ancestry or which is the final integrated EF baseline. Toolchain .NET 10.0.401, Node v22.24.0, Ollama 0.40.22. Models reported: qwen3.6:35b-a3b, qwen2.5-coder:14b, qwen2.5-coder:7b, qwen3:4b, qwen3.5:9b, nomic-embed-text:v1.5, gemma4:latest, qwen3.8:27b, qwen3-coder:30b, qwen3:30b, gemma4:26b. Displayed IDs are abbreviated, not full benchmark pins; collect full digests at AEI-1 and account for runtime changes. No model inference, generated code execution or qualification performed.

Independent readback: GitHub resolves exact EF5 checkout and complete tree (1771 files); the EF6 R2 tree also resolves (1775 files); QA reference commit still does not resolve remotely (422). EF5 CURRENT_HANDOFF.md explicitly records development affected-validation closeout, not final Engineering Floor acceptance. Existing approved EF6/ongoing UX acceptance and related source-authority work must not be displaced by AEI. AEI documentation work may proceed separately; no source integration, publication or merge authorization inferred.

Preliminary source mapping, scoped to exact EF5 checkout only; file presence and inspected contracts are not test execution or proof of candidate behavior:

| AEI scope | Existing implementation / test anchor | Remaining investigation |
|---|---|---|
| AEI-1 benchmark | CodeAtlas/CausalReviewerBenchmark.cs scores predeclared dispositions and unsafe agreement, does not authorize inference/repair/execution; D12CausalBenchmarkTests.cs | Extend benchmark design to independent deliverable acceptance, matched-effort paired controls, frozen holdout; do not conflate a causal-label score with application correctness. |
| AEI-2 skills | Application/Skills/SkillCatalog.cs, SkillService.cs, Domain/Skills/SkillRecords.cs; existing SKILL.md entries requirements-discovery, architecture-tradeoffs, static-web-verification | SkillService already implements project-scoped exact owner review/use receipt; distinguish review from execution or redistribution; determine portable import, applicability, discovery, revocation and experiment gaps against current candidate. |
| AEI-3 context/retrieval | Application/Agents/AgentContextManifest.cs is content-free exact hash/budget/excerpt manifest; Knowledge/RoleKnowledgeContext.cs is host-built exact receipt/scope; KnowledgeRetrievalService.cs, KnowledgeEndpointTests.cs | Reuse AK knowledge retrieval and manifest; measure bounded relevance, selection, leakage and stale rejection. |
| AEI-4 capability/workflow | Application/Capabilities/McpFixtureService.cs explicit owner-controlled fixed loopback read-only qualification; CoordinationSourceAuthorityService.cs, CoordinationSourceLifecycleService.cs; CoordinationSourceFenceTests.cs, McpFixtureEndpointTests.cs | Map transition/hooks and general capability eligibility; MCP fixture is not blanket tool execution; preserve authority, existing jobs/inference fences. |
| AEI-5 roles/models | Application/Inference/RoleModelService.cs, Domain/Inference/InferenceLease.cs, NativeOwnerLeaseTests.cs | Verify fixed digest and specialist handoffs; do not replace role identity or switch mid-assignment. |
| AEI-6 causal diagnosis | CodeAtlas structured causal and independent adjudication types; Application/Review/RepairRecoveryService.cs explicitly separates recovery readback from owner classification/admission; RepairRecoveryServiceTests.cs, D12CausalActualReadbackTests.cs | Reuse exact evidence, bounded recovery and alternate-strategy controls, verify current QA lineage semantics. |
| AEI-7/8 learning | Domain/Knowledge/KnowledgeCuration.cs, KnowledgeCurationPersistenceTests.cs; causal evidence and review records | Existing source curation and evidence are reusable anchors, not proof of verified mistake memory or controlled behavioral improvement. |
| AEI-9 Floor | EF5 handoff and Ef4CoordinationBrowserAcceptanceTests.cs | Reconcile actual EF6/EF7 owner workflow first; do not introduce competing UX. |

**Next action (AEI-0.3):** read-only owner-host ancestry and changed-path reconciliation for exact EF5, EF6 and QA candidates, list retained worktree refs, identify outstanding EF/QA acceptance and the latest integrated source candidate. Extend source-level inventory and propose benchmark charter without modifying application source. Reuse existing acceptance evidence only within exact scope. Do not mark AEI0_BASELINE_AND_MAPPING_PASS until baseline authority reconciled and capability/benchmark charter accepted. No local validation build necessary for document-only work.

## AEI-0.3 — candidate lineage reconciliation (2026-12-15 19:01:17 EST)

Owner-host readback AEI0_CANDIDATE_LINEAGE_READBACK_COMPLETE received. All three git merge-base --is-ancestor comparisons passed. Exact linear lineage: 17f14ab674ca861e0b1ab039b99e62a3e14e1bf4 (EF5 closeout) -> 62c7a10f2d1dc74c88bbf1ab3799c15485e2f3a1 (EF6 R2) -> 3d4adc742cd212d7d3cb973814ac41eaa0827cde (QA reference correction). Exact trees remain as recorded above. EF5-to-EF6 changed-path list includes Product Owner interview/contracts, spec presentation, Floor/owner workflow and regression tests. EF6-to-QA changed-path list includes Ollama transport, independent Lead/QA reviewers, QA assessment, owner workflow/Floor and associated tests; no listed changes to core SkillCatalog/SkillService, knowledge retrieval, MCP or causal benchmark/recovery anchors mapped in AEI-0.2. This is owner-reported path reconciliation, not full readback of unavailable QA source or acceptance. Primary checkout remains clean EF5; detached QA worktree retained; EF7 Guided Investigation worktree at 11d326d7e6cf401979f148752b706b7105767ea5, not included in ancestry comparisons or asserted accepted. Existing owner UX redesign continues independently. No need for another repetitive readback until that work produces a chosen final candidate.

AEI-0.4 prepared [AEI_BENCHMARK_CHARTER.md](AEI_BENCHMARK_CHARTER.md) v1.0 proposed: eight development cases across four families; independent predeclared evaluators and negative controls; held-out variant separation; paired repeated same-model comparison at matched aggregate effort, expanded bounded effort separately, verified-lesson ablation; full model pin/toolchain/fixture/authorization provenance; honest source-only versus behavioral reporting; preregistered primary improvement gate and zero protected regression/security failures; no cloud dependency. Proposed details awaiting owner charter acceptance and AEI-1 cohort lock; no tests or inference run, no application source changed.

**Next action:** owner reviews/accepts benchmark charter and provisional AEI-0.2 capability matrix. Final accepted EF/QA baseline pin and remaining source-level mapping/architecture contract are required before AEI0_BASELINE_AND_MAPPING_PASS. Do not start application code changes against the older EF5 checkout or detached candidate merely because ancestry is valid; no duplicate EF7 work. Once owner-approved final source is selected, recheck exact tree, current authority/execution state, affected inventory and retained acceptance evidence (use existing evidence rather than repeat tests unnecessarily), complete AEI-0 gate, proceed AEI-1 fixture/evaluator design. Documentation-only work does not require owner build. No permission expansion or merge.

## AEI-0.5 — owner charter approval and architecture contract (2026-12-15)

Owner responded “proceed. I like this very much” to explicit recommendation to approve benchmark charter and capability mapping. Record as approval of proposed measurement design and provisional mapping (not acceptance of incomplete AEI-0, not authorization to run inference/generated code, not exact benchmark cohort/threshold lock). [AEI_BENCHMARK_CHARTER.md](AEI_BENCHMARK_CHARTER.md) approval status updated. [AEI_ARCHITECTURE_CONTRACT.md](AEI_ARCHITECTURE_CONTRACT.md) records working v1.0 source-anchored boundaries, reuse/gap matrix, milestone conceptual data contracts and acceptance constraints. Additional read-only inspections at exact EF5 source confirmed embedded pinned three-skill catalog, strict AgentPipeline rejection of certain knowledge plus coordination combinations, single durable JobRunner, fixed owner-local role model configuration with no install/substitution, Host-derived full exact model pins and transaction-local source authority, inert AK3 provenance and explicit bounded recording-policy endpoint. Do not bypass these limits. No source/test changes, no inference, no runtime qualification; only documentation. No repeated owner readback required now.

**Remaining real blocker:** final accepted EF/QA/EF7 source baseline and precise gate readback, not benchmark direction. Wait for the owner-accepted actual integrated Engineering Floor candidate, independently verify exact commit/tree and scope, update affected capability inventory, approved authority/production OFF and regression evidence; complete AEI-0 gate only when obligations are met. Then AEI-1 model-free benchmark fixtures and scorer design/implementation, followed by separately qualified owner-host live comparison under exact permission. Pre-AEI approved work must not be displaced. No additional direction approval needed for already approved charter, unless new material architecture change or scope/authority decision is introduced.

## AEI-0.6 — architecture authorization and integration/AEI-1 preparation (2026-12-15)

Owner explicitly directed “authorized as written. proceed” following presentation of AEI architecture contract. Record as authorization of documented design and existing direction, not acceptance of EF7 or new execution/inference permissions. Architecture contract status changed to approved direction; exact source reconciliation and gates remain prerequisites.

Important independent GitHub readback: main is now 34b3a39146f0d8236b2fc4e3aa26c72a54f3dd60, tree 7d139fa4d268765ab7d2a6fc134844fd599eef2f, PR #339 merged head 41ed43435feb202da9568ebf171077688d32bcd5. M0 Model-Free Checks run 49684877823 completed success at exact main. Compare EF5 closeout -> this main: ahead two, behind zero, seven changed files, including source lifecycle, inference contracts/gate, JobRunner, EF source lease fence and inference stores, coordination source fence tests. No claim of actual-model or production qualification. Main handoff still identifies EF5 affected-validation closeout, not final EF6/7 acceptance. Prior owner EF7 acceptance not found in retrieved recent conversation evidence; exact EF7 candidate 11d326d7 still not resolvable remotely. This is a genuine source-authority integration constraint, not a new roadmap milestone. Preserve the merged source/lease corrections alongside final accepted EF/QA/EF7; verify both lines/changes and local scope before selecting baseline. No integration or source changes performed here. A separate conversation also discusses AEI candidate reconciliation; use this tracker as canonical progress and avoid competing implementation/duplicated readbacks.

Prepared [AEI1_IMPLEMENTATION_SPEC.md](AEI1_IMPLEMENTATION_SPEC.md) — sequential AEI-1.1 through 1.5 deliverables, exact model-free scorer controls, provisional public criterion families, run/evidence shape and integration gate. This is documentation-only design at AEI-0; not AEI-1 code or acceptance. It narrows first action to model-free manifest/scorer and independent good/bad/spoof/invalid/timeout tests when preconditions pass. No inference or generated-execution authorization granted.

**Next actionable step:** obtain final owner-accepted EF/QA/EF7 closeout exact ref/tree plus integrated PR #339 safeguards and retained qualification scope (not another repeated readback before evidence exists). Merge-base/inventory readback and exact current policy, then AEI-0 formal acceptance; start AEI-1.1 implementation and consolidated affected local pre-CI. No additional direction approval needed; explicit actual-model/behavioral scope approvals remain separate. Keep all previous milestones/evidence and production execution disabled.
## Milestone status

| ID | Name | Status |
|---|---|---|
| AEI-0 | Baseline and architectural audit | IN_PROGRESS — charter and architecture authorized; final accepted integrated baseline pending |
| AEI-1 | Benchmark framework | PLANNED |
| AEI-2 | Extensible Agent Skills | PLANNED |
| AEI-3 | Intelligent context management | PLANNED |
| AEI-4 | Governed commands, workflows and hooks | PLANNED |
| AEI-5 | Specialist agents and local model routing | PLANNED |
| AEI-6 | Causal investigation and bounded repair | PLANNED |
| AEI-7 | Verified institutional learning | PLANNED |
| AEI-8 | Controlled self-improvement | PLANNED |
| AEI-9 | Integrated adaptive Engineering Floor | PLANNED |
| AEI-10 | Intellectual leverage qualification | PLANNED |

## Checkpoint record template (append, never fabricate)

- UTC/local timestamp:
- Roadmap version and milestone/work package:
- Repo, branch, exact commit/tree (code and docs refs separately when needed):
- Explicit authority and limits:
- Changed files/contracts:
- Test/qualification commands, pass/fail markers, evidence paths/IDs/hashes, local/CI/model-free/actual model distinction:
- Security gates and retained baseline:
- Status:
- Blockers or deferred work:
- Next exact actionable step:

## Fresh-chat instruction

Read the above roadmap and this tracker at the recorded documentation ref, and read authoritative project/security documents on the actual code branch identified by owner-host diagnostic. Verify repository, branch, commit/tree and current acceptance before modifying code. Continue AEI-0.6 until its real baseline gate passes; do not turn incomplete baseline or planned work into an acceptance claim. Proceed through the ordered milestones when prerequisites and authority are satisfied; use local Windows pre-CI, single copy/paste PowerShell blocks, console and clipboard output. Keep production execution disabled; no merge to main without explicit owner authorization. New ideas go into deferred backlog or an owner-approved versioned amendment rather than changing the roadmap.
