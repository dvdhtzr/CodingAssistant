# Repository Reorganization Plan

Status: **Complete — owner-host QUALIFIED** · Phases A–D executed · merged via PR #232.
This document is a historical record of that reorganization. For the current repository
state see [CURRENT_HANDOFF.md](CURRENT_HANDOFF.md).

> **Qualification:** owner ran `Test-CodingAssistant.ps1 -Full` →
> **WINDOWS_FULL_PASS (144.74s, 2026-11-29)** at reorg tip `fba2074`.
> Evidence boundary (owner): local evidence only — no Linux CI, live-model or
> generated-source execution qualification. Structure-only and behavior-neutral;
> opens no execution gate and changes no security barrier.

This plan reorganizes the repository's file layout for navigability **without
changing behavior**. It is file-structure hygiene only: no logic, no public
contracts, no milestone semantics are altered. It complements — and does not
supersede — [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md),
[DEVELOPMENT_PLAN_V2.md](DEVELOPMENT_PLAN_V2.md) and the AET roadmap.

## Why

The repo is ~536 tracked files. Several areas accumulated as flat piles that
are hard to navigate:

- `src/CodingAssistant.Api/` — **112 `.cs` files** in one folder under a single
  flat `namespace CodingAssistant.Api;`.
- `src/CodingAssistant.Web/src/` — ~50 files: every `.tsx` component next to
  every `.css` file and `api.ts`, no component/style/lib split.
- `docs/` — 74 files flat.
- `tests/` — ~60 loose scripts at the top level.

## Non-negotiable constraints (discovered, not assumed)

1. **Milestone structure is preserved.** `tools/m0…m4/` and the `test_mN_*`
   naming encode the binding roadmap (AGENTS.md: "original milestone
   definitions take precedence"). We group **around** these, never rename the
   milestone identifiers. Owner decision: *keep milestone structure as-is.*
2. **C# moves are compile-safe.** `CodingAssistant.Api.csproj` uses default SDK
   globbing (`**/*.cs`) and every file already shares the folder-independent
   `namespace CodingAssistant.Api;`. Moving `.cs` into subfolders needs **zero**
   namespace or `using` edits.
3. **`Skills/` asset tree is pinned.** `CodingAssistant.Api.csproj` references
   `Skills/**/SKILL.md` via explicit `EmbeddedResource Include=` paths with
   `LogicalName`. That folder is **left untouched**; skill-related C# goes to a
   new `SkillUse/` folder instead.
4. **`Test-CodingAssistant.ps1` hardcodes ~29 paths** (`tools/m4/...`,
   `tests/test_mN_...`). Any test/tool move is done **in lockstep** with this
   script — it is the owner's primary qualification gate.
5. **~47 docs reference concrete code paths.** Moves cascade into doc edits,
   done within the same phase as the move.
6. **No `dotnet` in the cloud environment.** The Api cannot be compiled here.
   Per AGENTS.md, **only an owner-host `Test-CodingAssistant.ps1 -Full` run
   qualifies a phase.** `node`/`vite` and `python` are available for partial
   self-checks (Web build, reference sweeps). No gate is marked GREEN without
   the owner's host run; progress is recorded in
   [AET_PROGRESS.md](AET_PROGRESS.md).

## Phases (each is a separate reviewable commit; owner validates between phases)

| Phase | Scope | Risk | Self-check here | Owner gate |
|---|---|---|---|---|
| **A** | Fold `src/CodingAssistant.Api/` into domain subfolders (`git mv` only) + fix 4 doc path refs | Low | grep sweep (no stale refs, 0 `.cs` left at Api root) | `Test-CodingAssistant.ps1 -Full` build |
| **B** | Fold `src/CodingAssistant.Web/src/` into `components/ styles/ lib/`; rewrite relative imports | Medium | `vite build` runs clean here | owner build + UI smoke |
| **C** | Group `docs/` into `milestones/ architecture/ operations/ …`; update ~47 cross-refs + AGENTS.md links | Medium | link sweep | owner review |
| **D** | Group `tests/` (keeping `test_mN_*` names) + update ~29 `Test-CodingAssistant.ps1` paths in lockstep | High | path existence sweep | `Test-CodingAssistant.ps1 -Full` |

## Phase A — `src/CodingAssistant.Api/` mapping (112 files → 21 folders)

Pure `git mv`. Namespace stays `CodingAssistant.Api;` for every file. `Skills/`
(embedded SKILL.md assets) and `CodingAssistant.Api.csproj` do not move.

| Folder | Count | Files |
|---|---|---|
| `Maf/` | 6 | `LocalMafChatClient.cs`, `MafAgentTeam.cs`, `MafHandoffStore.cs`, `MafLeadSoftwareEngineer.cs`, `MafQaEngineer.cs`, `MafSoftwareEngineer.cs` |
| `CodeAtlas/` | 16 | `AgentAtlasInspectionGateway.cs`, `CodeAtlasAgentReadOnlyTools.cs`, `CodeAtlasArchitectureDrift.cs`, `CodeAtlasDiff.cs`, `CodeAtlasEcmaIndexer.cs`, `CodeAtlasEvidence.cs`, `CodeAtlasImportedCommitDrift.cs`, `CodeAtlasIndexer.cs`, `CodeAtlasJavaIndexer.cs`, `CodeAtlasMarkupIndexer.cs`, `CodeAtlasPathFinder.cs`, `CodeAtlasProjectReferences.cs`, `CodeAtlasPythonIndexer.cs`, `CodeAtlasRepositoryArchive.cs`, `CodeAtlasRepositoryImportStore.cs`, `CodeAtlasSemanticIndexer.cs` |
| `Collaboration/` | 2 | `AgentCommunicationStore.cs`, `CollaborationCoordinator.cs` |
| `Delivery/` | 1 | `DeliveryEvidenceStore.cs` |
| `Engineering/` | 12 | `EngineeringActivityNotifier.cs`, `EngineeringActivityStore.cs`, `EngineeringAgentRoster.cs`, `EngineeringAtlasLedger.cs`, `EngineeringDelegationStore.cs`, `EngineeringIssueStore.cs`, `EngineeringMessageStore.cs`, `EngineeringProviderActivity.cs`, `EngineeringRoleCapabilities.cs`, `EngineeringRunCoordinator.cs`, `EngineeringRunStore.cs`, `EngineeringSourceLineage.cs` |
| `Evaluation/` | 5 | `EvaluationContractCoverage.cs`, `EvaluationExecutionAuthorizationStore.cs`, `EvaluationPlanBinder.cs`, `EvaluationPlanReviewStore.cs`, `EvaluationPlanningHostConfiguration.cs` |
| `Execution/` | 3 | `ExecutionRunner.cs`, `ExecutionStore.cs`, `RunStore.cs` |
| `Hosting/` | 4 | `ApiHost.cs`, `PrivateDataDirectory.cs`, `Program.cs`, `RunProgressHub.cs` |
| `Inference/` | 4 | `AgentRoleModelSettings.cs`, `InferenceLeaseStore.cs`, `LocalInferenceScheduler.cs`, `LocalOllamaModelCatalog.cs` |
| `Interview/` | 2 | `InterviewStore.cs`, `LocalInterviewModel.cs` |
| `Pilot/` | 11 | `PilotCandidateTransportPlanner.cs`, `PilotExecutionAdmissionStore.cs`, `PilotExecutionResults.cs`, `PilotNativeCleanupConfirmation.cs`, `PilotNativeCleanupResponse.cs`, `PilotNativeGeneratedDispatch.cs`, `PilotNativeOwnerLease.cs`, `PilotProposalBinding.cs`, `PilotQualificationInspector.cs`, `PilotWindowsJob.cs`, `PilotWindowsJobIo.cs` |
| `Planning/` | 6 | `AdaptiveWorkPlanStore.cs`, `ArchitectureDecisionStore.cs`, `DraftArchitecturePolicy.cs`, `ImplementationPlanContract.cs`, `ImplementationPlanStore.cs`, `LocalArchitectureAdvisor.cs` |
| `Projects/` | 4 | `LocalProjectDraftModel.cs`, `ProjectDraftCoordinator.cs`, `ProjectDraftStore.cs`, `ProjectSourceReadiness.cs` |
| `Qa/` | 6 | `QaAcceptanceProjection.cs`, `QaAtlasInspectionGateway.cs`, `QaProjectContext.cs`, `QaReviewCoordinator.cs`, `QaReviewStore.cs`, `QaSkillUse.cs` |
| `Repair/` | 7 | `RepairCycleCoordinator.cs`, `RepairCycleStore.cs`, `RepairProgressStore.cs`, `RepairProposalStore.cs`, `RepairTriageStore.cs`, `RootCauseInvestigation.cs`, `RootCauseRecoveryStore.cs` |
| `Review/` | 4 | `BehavioralContractReviewStore.cs`, `IssueVerificationStore.cs`, `LeadReviewCoordinator.cs`, `LeadReviewStore.cs` |
| `Shared/` | 5 | `HtmlArtifact.cs`, `LocalBrowserSessions.cs`, `LocalHttpActivityLedger.cs`, `RuntimeProfileRegistry.cs`, `UpfrontTeamAuthorizationStore.cs` |
| `SkillUse/` | 4 | `ArchitectureSkillUse.cs`, `ProductOwnerSkillUse.cs`, `SkillCatalog.cs`, `SkillReviewStore.cs` |
| `StaticWeb/` | 4 | `SourceSmokeCoordinator.cs`, `SourceSmokeEvidenceStore.cs`, `StaticWebSourcePreflight.cs`, `StaticWebVerificationScope.cs` |
| `Tasks/` | 3 | `TaskAgentContract.cs`, `TaskBuildStore.cs`, `TaskStore.cs` |
| `Windows/` | 3 | `WindowsDevelopmentFrontend.cs`, `WindowsOwnerTokenStore.cs`, `WindowsSidecarSecurity.cs` |

### Phase A collateral edits (same commit)
These binding docs reference moved files by path and are updated to the new
locations:

- `docs/ARCHITECTURE_EXTENSION_A1.md` → `TaskBuildStore.cs`, `TaskAgentContract.cs` (`Tasks/`), `LocalProjectDraftModel.cs` (`Projects/`)
- `docs/DEVELOPMENT_PLAN_V2.md` → `ApiHost.cs` (`Hosting/`)

### Phase A verification performed in this environment
- `git ls-files 'src/CodingAssistant.Api/*.cs'` returns **0** (no `.cs` left at the folder root).
- No remaining `src/CodingAssistant.Api/<File>.cs` references in `docs/`, `scripts/`, `README.md`, `Test-CodingAssistant.ps1`.
- History preserved via `git mv` (rename detection).

### Owner validation command (Windows host)
```powershell
.\Test-CodingAssistant.ps1 -Full
```
A clean build + existing smoke suite confirms the move is behavior-neutral.
**This phase is not GREEN until that run passes on the owner host.**

## Phase B — `src/CodingAssistant.Web/src/` mapping (DONE, self-verified)

Flat Web source split into three folders; `main.tsx` stays at the root (the
`index.html` entry `/src/main.tsx`).

| Folder | Count | Contents |
|---|---|---|
| `components/` | 34 | all `.tsx` incl. `App.tsx` (everything except `main.tsx`) |
| `lib/` | 2 | `api.ts`, `StudioPresence.ts` |
| `styles/` | 13 | all `.css` |

Reference rewrites (in lockstep, same commit):
- Components importing `./api` / `./StudioPresence` → `../lib/...`.
- `lib/StudioPresence.ts` importing components → `../components/...`.
- `main.tsx`: `./App` → `./components/App`; 13 `./x.css` → `./styles/x.css`.
- Tests (29 files): all three reference forms retargeted — `readFileSync('src/X')`,
  `vite.ssrLoadModule('/src/X.tsx')`, and harness `import '../../src/X'` — plus
  CSS-order assertions updated to the `./styles/` path (literal and regex forms).

### Phase B verification performed in this environment (node + vite present)
- `npm run build` (`tsc --noEmit && vite build`): **clean**, 103 modules transformed.
- `npm run test:workbench`: **123/123 pass**.
- `npm run test:browser`: **blocked by environment only** — the container has
  Chromium build 1243 but the project pins Playwright 1255, so every case fails
  at `browserType.launch` before any application module loads. This is not a
  refactor regression (the same component module graph loads cleanly in the
  workbench `ssrLoadModule` tests); it runs on the owner host.
- All 15 browser-harness `../../src/...` imports and all real test file paths
  resolve to existing files (the only non-resolving strings are mock fixture
  data like `src/View.tsx`, which never were real files).

### Owner validation (Windows host)
`Test-CodingAssistant.ps1 -Full` — includes the Web build and both test suites
with a working browser. **Phase B is not GREEN until that passes.**

## Phase C — `docs/` grouping (DONE, verified)

74 → 75 docs (incl. this plan) grouped; the **13 governance / entry-point /
living-tracker docs stay at `docs/` root** so `AGENTS.md`'s required reads and
the continuation protocol paths are undisturbed.

| Location | Count | What |
|---|---|---|
| `docs/` (root) | 13 | AET_ARCHITECTURE_V1, AET_ROADMAP, AET_PROGRESS, IMPLEMENTATION_PLAN, DEVELOPMENT_PLAN_V2, ARCHITECTURE_EXTENSION_A1, SECURITY, CURRENT_HANDOFF, EXECUTION_PROMOTION_REQUIREMENTS, LOCAL_VALIDATION, REORG_PLAN, PRIVACY_AND_RETENTION, INTEGRATION |
| `docs/milestones/m0/` | 20 | `M0_*` |
| `docs/milestones/m1/` | 5 | `M1_*` |
| `docs/milestones/m2/` | 2 | `M2_*` |
| `docs/milestones/aet/` | 10 | numbered `AET_1..11_*` + `AET_ROUTINE_REPAIR_CONVERGENCE` |
| `docs/qualification/` | 11 | `WINDOWS_*`, `STATIC_WEB_*`, `PORTABLE_IMAGE_*`, `GENERATED_STATIC_WEB_*`, `FRONTEND_DEPENDENCY_GATE` |
| `docs/operations/` | 5 | `OPERATIONS_*`, `OPERATOR_STATUS`, `MISSION_CONTROL_UX` |
| `docs/architecture/` | 5 | `CODE_ATLAS`, `MAF_FOUNDATION`, `AGENT_IDENTITIES_AND_SKILLS`, `MODEL_EVALUATION`, `PROJECT_AWARE_QA_AND_PREVIEW` |
| `docs/phases/` | 4 | `PHASE1/2`, `TECHNICAL_LEAD_PHASE3`, `INDEPENDENT_QA_PHASE5` |

Milestone identity preserved (names unchanged; `M0_*`/`M1_*`/`AET_N_*` kept).

Reference rewrites (same commit): every inter-doc markdown link recomputed to
the linking file's new location; `docs/X.md` mentions retargeted in docs and in
the 2 external files that referenced moved docs (`README.md`,
`src/CodingAssistant.Api/Shared/RuntimeProfileRegistry.cs`). `AGENTS.md`,
`Test-CodingAssistant.ps1` and `tools/m0/benchmark.py` needed **no** change —
every doc they reference stayed at root.

### Phase C verification (this environment)
- Strict link check: **0 broken** across all markdown links in all docs **and**
  all `docs/*.md` references in the 5 external files.
- No `](docs/...)` path-relative markdown links exist (all `docs/` refs are prose).

## Phase D — `tests/` grouping (DONE, self-verified)

Unlike A–C, this was **not** a pure move: every top-level test encodes its own
depth. All 58 `.py` tests find the repo root via
`pathlib.Path(__file__).resolve().parents[1]`, and the `.mjs` tests import repo
dirs via `../tools/` and `../infra/`. `Test-CodingAssistant.ps1` also runs
`python -m unittest discover -s tests`, which silently skips non-package
subdirs. So foldering required editing the test plumbing, done uniformly:

- 71 `.py`/`.mjs` probes moved into `tests/{m0:36, m1:21, m2:2, m3:3, m4:9}`
  (milestone from explicit prefix, else the `tools/mN` the file references).
  The 3 Windows `*.ps1` verify scripts and the 3 `.NET` smoke-test projects
  stay at `tests/` root (already organized; referenced by the ps1 by path).
- `__init__.py` added to each `tests/mN/` so `unittest discover` still recurses.
- Depth fixes: `.py` `parents[1]` → `parents[2]`; `.mjs` `../tools/`→`../../tools/`
  and `../infra/`→`../../infra/`. Path-traversal **test data** (`../etc/`,
  `../home/`, `../unapproved/`, `../outside/`) deliberately left untouched.
- The two `m0_qualification_*` helpers that import each other by bare name get
  their own directory put on `sys.path` so the sibling import still resolves.
- The 9 `.mjs` paths in `Test-CodingAssistant.ps1` updated to their new folders;
  the `unittest discover`/`compileall` lines need no change.

### Phase D verification (this environment)
- `python -m unittest discover -s tests`: **425 pass, 2 skipped** — identical to
  the pre-move baseline (nothing silently dropped).
- The 9 ps1 `node --test` mjs: **204 pass, 0 fail** — identical to baseline.
- `python -m compileall -q tests`: OK. All moved `.mjs` imports resolve. Every
  `tests/*` path in `Test-CodingAssistant.ps1` resolves.

### Owner validation (Windows host)
`Test-CodingAssistant.ps1 -Full` — the JS security suite, Python unittest
discovery and the .NET smoke projects. **Not GREEN until that passes.**

## Status: all four phases executed and QUALIFIED

A (Api) · B (Web) · C (docs) · D (tests) are complete, self-verified in this
cloud environment, and **qualified on the owner host** — `Test-CodingAssistant.ps1
-Full` → WINDOWS_FULL_PASS (144.74s, 2026-11-29) at `fba2074`. Milestone
structure (`tools/m0–m4`, `test_mN_*`, `M0_*`/`AET_N_*`) is preserved throughout.

### Notes on judgement calls (owner may veto any)
- Api leaf homes: `*SkillUse` → `SkillUse/` except `QaSkillUse` → `Qa/`; `Local*`
  split by domain; `RunStore` → `Execution/`; cross-cutting infra → `Shared/`.
- Web: `App.tsx` placed in `components/` (uniform `../lib/api` imports).
- docs: 13 governance/entry docs kept at `docs/` root by design.
- tests: un-prefixed probes bucketed by the `tools/mN` they exercise.
