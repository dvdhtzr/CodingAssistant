# v2 slice tracker

v2 lives in `v2/` on `main` (since 2026-12-02; started from `a42ea0b`). Design: [ARCHITECTURE.md](ARCHITECTURE.md). Endpoint coverage: [PARITY.md](PARITY.md).

| Slice | Status | PR | Ported smoke checks | Notes |
|---|---|---|---|---|
| V0 Foundation | Done; owner-host tests green (2026-12-02) | merged to `main` with this change | — | 87 tests; see "V0 checklist" |
| V1 Projects, Inference, Activity | Done; owner-host green | #256 | — | 166 tests; see "V1 summary" |
| V2 Discovery | Done | #257 | — | 226 tests; see "V2 summary" |
| V3 Architecture & Planning | Done; owner-host green (2026-12-02) | #258 | — | 283 tests; see "V3 summary"; 36 of 124 endpoints ported or replaced |
| V4 Delegation | Done; owner-host green (2026-12-02) | #259 | — | 301 tests; see "V4 summary"; 41 of 124 endpoints ported or replaced |
| V5 Engineering & Code Atlas | Done; all four PRs owner-host green | V5a: #260; V5b-1: #261; V5b-2: #262; V5c: #263 | Code Atlas: 173 of 242 check sites unchanged, plus 30 import checks | Landed as four PRs; see "V5 plan" |
| V6 Drafts & Previews | Done; both PRs merged, owner-host tests and V6b EF check green | V6a: #264; V6b: #265 | | 76 of 124 endpoints implemented or replaced |
| V7 Execution | Formal disposition complete; three explicit blocked routes remain | #266–#288, #304 | | See [V7 disposition](V7_CLOSEOUT_DISPOSITION.md). |
| V8 Review, Repair, Collaboration | In progress; review, repair, recheck, work-plan and recovery integrated | #290–#300, #306–#307 | | Active following AO3 final acceptance; 30-route registration audit complete; behavioral acceptance pending; see [coordinated roadmap](COORDINATED_ROADMAP.md). |
| V9 Frontend | Product scope pending; separate G0 Observatory foundation integrated | | | |
| V10 Cutover | Not started | | | Owner authorization required |

v1 smoke checks to port: Phase 2 acceptance 810, M2 control plane 443, Code Atlas 256 (total 1,509). Ported so far: Code Atlas 173 of its 242 `Check` call sites carried unchanged (V5a), plus the 30 import checks (V5c) re-expressed against the v2 API. The remaining 39 exercise QA tools, the v1 ledger's SQLite internals or v1-only APIs; V5b's tests cover the v2 ledger, and the QA checks move with V8.

## V0 checklist

- [x] Solution, `Directory.Build.props`, `Directory.Packages.props`, `global.json`, local `dotnet-ef` tool
- [x] Project skeletons with the dependency rule (§4)
- [x] Domain primitives: typed IDs, `Sha256Hex`, `CanonicalJson`, `ErrorCode` catalogue, `StateMachine<T>`; entities `Project` (identity only), `Job`, `ActivityEvent`
- [x] Host: options binding, loopback-only binding, security headers, owner-bearer and browser-session authentication, `/healthz`, `/api/status`, error mapping with logged 500s
- [x] EF Core `AppDbContext`, first migration (`projects`, `jobs`, `activity_events`), migration at startup before the listener opens, private data directory and file checks ported from v1, SQLite pragmas per connection
- [x] Job runner (§6.5): admission, retries, owner cancel, shutdown → Interrupted, explicit resume only, awaitable completion, serialized state transitions
- [x] Activity outbox, `IActivityNotifier` → SignalR hub (`/api/activity-hub`, long polling only), `GET /api/projects/{projectId}/activity`
- [x] OpenAPI document at `/api/openapi/v1.json` (authenticated). Build-time generation and TypeScript types move to V9.
- [x] Logging policy ([LOGGING.md](LOGGING.md)) with a test that no token reaches any log
- [x] Five test projects, 87 tests: Domain 30, Application 11, Infrastructure 12, Host 24, Architecture 10. Repeated runs show no flakiness (runner 10×, host 5×). The architecture, cascade and auth guards were each checked to fail on a deliberate violation.

**Measured (Linux, SDK 10.0.115):** clean build including restore 12 s, no-op build 1 s, full test run 4 s, `dotnet format` clean. The real host was started on `127.0.0.1:5099` and probed with curl (401 without a token, data with one, `700` data directory, `600` database file, no token in the output).

**Owner host:** `dotnet test --solution CodingAssistant.slnx` reported green on Windows (2026-12-02).

## V1 summary

- **Projects:** create (idempotent per request ID, v1 text rules), list, get, delete (refused while a job is unfinished; cascades). Routes moved from `/api/tasks` to `/api/projects`.
- **Inference:** model-name rules; Ollama catalog (fixed loopback address, ported from v1); configurable model defaults (`CodingAssistant:Models`); per-role model choice; inference scheduler as an options-configured singleton (`CodingAssistant:InferenceCapacity`); inference leases with an `InferenceGate`, which replaces v1's ambient `EngineeringProviderActivity` with an explicit session (queued, started, accepted, stopped or cancelled, plus restart recovery).
- **Activity:** events gained typed columns (category, origin, actor, reference, source hash, model). All 72 v1 kinds and labels were carried over unchanged, plus 7 job kinds. The feed has a category filter. The HTTP activity feed is ported.
- **Windows owner token:** stored with DPAPI in the v2 data directory with v2-specific entropy, so it is separate from v1's.
- **Migration `V1ProjectsInferenceActivity`:** includes a hand-written data fix-up for V0 rows. An upgrade test builds a V0-shaped database and migrates it; with the fix-up removed, that test fails with a unique-index error.
- **Moved to the slices that write the data** (recorded in PARITY): agent handoffs → V2, engineering messages and inference digest observations → V5, agent communications → V8.
- **Tests:** 166 (Domain 55, Application 40, Infrastructure 25, Host 36 with 1 Windows-only skip, Architecture 10). The Host suite was repeated 5× with no failures. The real host was probed with curl.

## V2 summary

- **Agent pipeline (ADR §6.6), used by every later agent:**
  - `AgentInvoker`: inference gate (slot, lease, activity), then a Microsoft Agent Framework `ChatClientAgent` (identity plus policy as instructions, no tools), then the loopback-only Ollama transport.
  - The transport is ported from v1 `LocalMafChatClient`, including `<think>` handling and truncation detection.
  - `AgentPipeline` runs an operation-specific `AgentContract` with bounded correction retries. Rejected text is never persisted or fed back, and rejections are logged as phase plus code only.
- **Product Owner:** v1's interview and specification policies are byte-identical (checked against v1 after raw-string processing), as are the JSON schema, the reply parser and the repeated-question guard. Retry behaviour matches v1 case by case:
  - a malformed or repeated question gets one correction;
  - a second repeat becomes the readiness fallback;
  - a truncated or invalid draft gets one correction;
  - a thinking-only draft is not retried.
- **Interview aggregate (Domain):** holds v1's rules. Turns are bound to the expected sequence, speakers alternate, the model is pinned, there are 12 model-driven answers plus one final answer acknowledged without a model call, any new answer supersedes the specification, and approval binds the exact version and hash.
  - Model calls happen outside any transaction. A reply is saved only if the interview has not moved on.
  - Concurrent turns or drafts collide on primary keys; concurrent approvals collide on a concurrency token.
- **Specification hash:** canonical JSON (`codingassistant-spec-v2`) with a golden-value test.
- **Skills:** SKILL.md files are byte-identical to v1, so the pinned hashes still verify. Review requires the exact `APPROVE LOCAL USE <hash>` phrase. Admission binds review, operation, context hash and model. One `skill_uses` table replaces v1's three.
- **Roster, capabilities and handoffs:** the roster and capability table are v1's, keyed by the `AgentRole` enum. Approval records `SpecificationHandoff` exactly once; `/handoffs` is a view over handoff activity with a `current` flag. The inherited model now comes from Discovery (latest specification's model, else the interview's).
- **Found by tests and fixed:** the pipeline passed one mutable message list into every call record, so later corrections changed earlier records. Each attempt now gets a snapshot.
- **Tests:** 226 (Domain 71, Application 53, Agents 27 in a new project, Infrastructure 25, Host 40 with 1 Windows-only skip, Architecture 10). The Host suite was repeated 5× with no failures. Clean build 14 s. The real host was probed: with no Ollama, an interview turn returns `503 LOCAL_MODEL_UNAVAILABLE` and saves nothing.

## V3 summary

- **Runtime profiles:** v1's registry, unchanged (`GET /api/runtime-profiles[/{id}]`). No profile is executable.
- **Architecture decisions (Domain `PlanningState`):** these are v1's rules.
  - Proposals are append-only revisions per topic. A new one supersedes the previous revision.
  - Options: 2 to 6 for owner proposals, 2 to 4 from the model. Ids are kebab-case. Each text field has a size limit. Any runtime profile named must exist.
  - Every proposal binds the current approved specification and the expected revision.
  - Review needs the exact `APPROVE <hash>` or `DEFER <hash>` phrase. Approval selects one of the offered options.
  - A decision made for an older specification reads as `STALE_SPECIFICATION`.
- **Architecture binding:** readiness is `Ready`, `Incomplete`, `NoDecisions` (v1 `LEGACY_UNBOUND`) or `SpecificationNotApproved`.
  - When both topics are approved for the current specification, their choices are hashed with canonical JSON. A golden-value test pins the hash.
  - `GET /architecture-readiness` replaces v1 `draft-build/architecture`.
  - The static-web file-plan rules (`AsModelInstructions`, planned-file validation, the planning correction) move to V6, where drafts use them.
- **Implementation plans:** v1's outline bounds, unchanged. That means 1 to 8 tasks, dependencies only on earlier tasks, and 1 to 6 acceptance criteria.
  - A plan binds the exact specification and architecture hashes.
  - Approval needs `APPROVE <plan hash>`. A wrong phrase is now `APPROVAL_MISMATCH` rather than v1's `INVALID_INPUT`.
  - Reopening any decision makes the plan `STALE_APPROVALS`.
  - v1's up-front team repair authorization on plan approval moves to V4 (Delegation).
- **Agents:**
  - The Solution Architect and Technical Lead policies are byte-identical to v1; tests pin their hashes.
  - The Solution Architect gets one attempt. Its invalid content is `MODEL_OUTPUT_REJECTED`, where v1 reported a manual-proposal-style `INVALID_INPUT`.
  - The Technical Lead gets three attempts. Each retry carries only v1's safe diagnostic hint, never the rejected text.
  - The optional `architecture-tradeoffs` skill is admitted per call through the shared `SkillService.RunAsync`, which Discovery now also uses.
- **Atomicity:** `EfPlanningStore` reads the latest specification with the Discovery module's own query, inside its write transaction. A specification superseded during inference therefore blocks the save; a store test covers this.
  - A forced-interleaving test makes two reviews of one proposal race. The write transaction and the status concurrency token each stop the second review on their own; with both removed, the test fails.
- **Handoffs:** `ArchitectureProposalSaved`, `PlanProposed` and `PlanApproved` are recorded with their activity. `current` is true only while the subject is still in force.
- **Found by tests and fixed:** the two 201-returning endpoints serialized an un-awaited `Task` instead of the decision.
- **Tests:** 283, as follows:

  | Project | Tests |
  |---|---|
  | Domain | 102 |
  | Application | 53 |
  | Agents | 44 |
  | Infrastructure | 28 |
  | Host | 46 (1 Windows-only skip) |
  | Architecture | 10 |

- **Owner host (Windows, 2026-12-02):** 283 tests, 281 passed, 2 skipped (Unix permission bits; symbolic links need extra rights). The first run caught the policy-hash test depending on the checkout's line endings, since raw strings keep CRLF on Windows. The test now compares LF-normalized text.

  A shared `tests/Shared/PlanningScenario.cs` builds planning histories. The real host was probed with curl: 401 without a token, planning tables created, `409 SPECIFICATION_NOT_APPROVED` before approval, and no token in the log.

## V4 summary

- **Delegation policy (Domain `DelegationState`):** these are v1's rules.
  - The owner may opt in to six routine operations: `SendMessage`, `ScheduleWork`, `WriteSource`, `ReviewCode`, `ReviewAcceptance` and `RequestRepair`. There is no execution, Git, deployment, scope-expansion or approval operation.
  - A proposal binds the exact approved plan (and through it the specification and architecture) and the expected revision. A new proposal supersedes the previous one.
  - Approval needs `APPROVE <hash>`. Revocation needs `REVOKE <hash>` and works even when the plan is no longer current.
  - A proposed or approved policy for an outdated plan reads as `STALE_APPROVALS`.
- **`Authorize(role, operation, revision, hash)`:** this is the check later slices call before any delegated action (v1 `Require`).
  - The role must hold the matching capability.
  - The exact approved revision must include the operation.
  - The policy must still be bound to the plan in force.
  - It never grants anything by itself; each action keeps its own admission checks.
- **Moved to V5:** the routine-repair scope and the up-front team authorization. Both are validated against or claimed by engineering runs, so until V5 they would be authority nothing can check. In v1, plan approval also accepted `teamRepair` and started an engineering run.
- **Atomicity:** `EfDelegationStore` reads the planning state with the Planning module's own query, inside its write transaction (the same pattern as V3).
- **Tests:** 301, as follows:

  | Project | Tests |
  |---|---|
  | Domain | 115 |
  | Application | 53 |
  | Agents | 44 |
  | Infrastructure | 30 |
  | Host | 49 (1 Windows-only skip) |
  | Architecture | 10 |

- **Owner host (Windows, 2026-12-02):** 301 tests, 299 passed, 2 skipped (Unix permission bits; symbolic links need extra rights).

  A race test checks that two proposals for the same revision cannot both be saved. It still passes with the transaction removed, because the primary key catches the duplicate. The real host was probed with curl: 401 without a token, `409 PLAN_NOT_APPROVED` before a plan, the table is created, and no token appears in the log.

## V5 plan

V5 is about four to five times the size of earlier slices (roughly 9,000 lines of v1), so it lands as three PRs in dependency order:

- **V5a, the Code Atlas library:** pure source projections with no database and no HTTP. Engineering runs need it, because completing a task writes an atlas snapshot.
- **V5b, engineering runs:** this turned out to be two PRs.
  - **V5b-1:** the Software Engineer agent; runs and tasks, saved source, receipts and engineering messages; the atlas ledger and replay, path and drift on a run; ZIP export, source readiness and cancel; the agent's read-only atlas inspection.
  - **V5b-2:** resume and source inheritance, and inference provenance (digest observations and source writes). The adaptive work plan moved to V8 (see the V5b-2 summary).
  - Repair-scope and root-cause checks on a run's writes move with repairs to V8. Routine-write delegation and the up-front claim move to V5c.
- **V5c, repository imports:** GitHub archive download, persistence, imported-commit drift and the import file and path endpoints. The routine-repair scope and the up-front team authorization moved on to V8 (see the V5c summary).
- **Moved to V8:** `CodeAtlasEvidence` and the run's `atlas/evidence` endpoint, which are built from QA reviews and repair cycles.

## V5a summary

- **Ported into `CodingAssistant.CodeAtlas`:**
  - the bounded C# syntax indexer, the Roslyn semantic indexer and project references;
  - the JS/TS, Python, Java and HTML/markup indexers;
  - graph diff and path tracing;
  - architecture drift and imported-commit drift;
  - GitHub archive parsing;
  - the agent's read-only atlas tools and inspection gateway.
- **Changes from v1:** the code is v1's apart from three changes:
  - the namespace;
  - v1's `StoreFailure` became catalogued `DomainException` codes (`ATLAS_ARCHIVE_*`, `ATLAS_IMPORT_DRIFT_INVALID` and `ATLAS_SNAPSHOT_CORRUPT`, plus existing ones);
  - `AtlasImportedRepository.TaskId` became `ProjectId`.
- **Still no execution:** nothing in the library loads projects, runs MSBuild, restores packages, executes source or reads disk.
- **File budget:** the ECMA and Java indexers are split into partial-class files at member boundaries. One exception is listed in the budget test: `CodeAtlasEcmaIndexer.cs`, at most 545 lines, because it holds one 528-line `Enrich` method ported verbatim. It is to be refactored once these tests guard it.
- **Smoke checks:** a new `CodingAssistant.CodeAtlas.Tests` project carries v1's checks in 18 tests, each one v1 script section with its `Check` calls unchanged. That is 173 of the script's 242 call sites; the other 69 exercise the ledger's SQLite writes, imports, QA tools or the HTTP API, and move with those features.
  - A mutation check confirmed the tests catch changes: widening the path-trace hop limit fails the C# test, and accepting symlink archive entries fails the archive test.
- **Owner host (Windows, 2026-12-02):** 319 tests, 317 passed, 2 skipped (Unix permission bits; symbolic links need extra rights).
- **Tests:** 319, as follows:

  | Project | Tests |
  |---|---|
  | Domain | 115 |
  | Application | 53 |
  | Agents | 44 |
  | CodeAtlas | 18 (173 checks) |
  | Infrastructure | 30 |
  | Host | 49 (1 Windows-only skip) |
  | Architecture | 10 |

## V5b-1 summary

- **Runs (Domain `EngineeringRunState`):** these are v1's rules.
  - A run is admitted against the exact current approved plan. There is one running run per project, enforced by a partial unique index (`BUILD_BUSY`).
  - Tasks start strictly in plan order. Every step re-checks that the plan, specification and architecture are still the ones in force, before anything changes.
  - A completion saves 1-3 complete files, replacing paths ignoring case. It enforces v1's limits (12 files, 120,000 characters, 16,000 per file) and, for a static-web stack, static paths, plus a root `index.html` at finish.
  - Every receipt is bounded and single-line: assignment and completion messages, rejection categories with attempt numbers, atlas inspections (tool, revision prefix and count only), completion, failure and interruption.
  - Source can be downloaded once the run has stopped.
- **Execution:** a run executes as a durable v2 job (`engineering.run`) instead of v1's fire-and-forget task.
  - The handler re-reads the run before every step, so an owner stop, a newer plan or a restart ends it without saving more.
  - Cancel records the owner's stop before signalling the job.
  - At startup, runs left running are marked `PROCESS_INTERRUPTED` with a receipt.
- **Software Engineer:** the two policies (main and atlas inspection) are byte-identical to v1, with hashes pinned. The message sequence, the prior-source budget, the launch-preparation note, the static-web checks, the parser and the diagnostic hints are v1's.
  - The agent pipeline gained a bounded `Consult` verdict: the model's read-only atlas lookups return to it without using one of its three attempts. A third lookup is refused before it runs, as in v1.
  - Pipeline hooks became asynchronous, so receipts are written when they happen.
- **Atlas ledger:** v1's three tables (events, deltas, snapshots) are one `atlas_ledger` table. Each committed change records paths and hashes, the source revision and, when indexing succeeds, the graph delta and graph. Only the newest 64 graphs are kept.
- **Also ported:** v1's source path and content rules (`SourceRules`), the static-web planning rules, the source-readiness report and the static-web preflight. The preflight endpoint was a V7 row; it is ported now because readiness uses the same pure inspection.
- **Known differences:**
  - A final attempt rejected by the transport (truncated or thinking-only) ends with that code rather than v1's `MODEL_OUTPUT_REJECTED`.
  - The run's latest-first ordering breaks timestamp ties by ID, as v1 did.
- **Tests:** 357, as follows:

  | Project | Tests |
  |---|---|
  | Domain | 137 |
  | Application | 53 |
  | Agents | 54 |
  | CodeAtlas | 18 |
  | Infrastructure | 33 |
  | Host | 52 (1 Windows-only skip) |
  | Architecture | 10 |

- **Owner host (Windows, 2026-12-02):** 357 tests, 355 passed, 2 skipped (Unix permission bits; symbolic links need extra rights).

  A host test runs a real engineering job end to end through the job runner. The host suite was repeated 3× with no failures.
  - Mutation checks: dropping graph retention fails the store test, and skipping the binding check before changes fails the domain test.
  - One test flake was found and fixed: two runs admitted at the same fixed time made "latest" ambiguous.
  - The real host was probed with curl: 401 without a token, `503 LOCAL_MODEL_UNAVAILABLE` without Ollama, tables created, no token in the log.

## V5b-2 summary

- **Provenance:** every Software Engineer call observes the exact local model digest before and after it, and records the digest and the response hash on the accepted inference lease (v1 digest observations; only when the digests match).
  - Every save records a source write: the run's source fingerprint before and after.
  - A provenance row is added only when an accepted lease of the same run and task, with the same model, the same source and the exact response hash, proves the save. Otherwise the write is recorded with no lease.
  - The lease query belongs to the Inference module and runs inside the engineering transaction.
  - The lineage digest that later verification checks (v1 `CaptureDigest`, used only by pilot execution admission) ports with V7; the evidence it needs is recorded from now on.
- **Resume:** `POST engineering-runs` with `resumeRunId` creates a new run from the latest failed or interrupted run of the same approved plan. These are v1's rules:
  - only the contiguous completed prefix of tasks is carried;
  - every carried file must belong to a carried task and match its hash;
  - the source run is unchanged;
  - an inheritance receipt records the parent and its source fingerprint;
  - `STALE_SOURCE_RUN`, `RESUME_NOT_AVAILABLE` and `SOURCE_CHANGED` are as in v1.
- **Adaptive work plan moved to V8.** In v1 it has no production writer: no endpoint, agent or coordinator creates one; only the Phase 2 smoke tests call `Revise`. Its natural writer is the Technical Lead during collaboration, and the open AET PRs (#238-#243) may still change it. The adaptive parts of resume move with it.
- **Tests:** 366, as follows:

  | Project | Tests |
  |---|---|
  | Domain | 145 |
  | Application | 53 |
  | Agents | 54 |
  | CodeAtlas | 18 |
  | Infrastructure | 34 |
  | Host | 52 (1 Windows-only skip) |
  | Architecture | 10 |

- **Owner host (Windows, 2026-12-02):** 366 tests, 364 passed, 2 skipped (Unix permission bits; symbolic links need extra rights).

  A host test proves provenance through the real invoker, gate and database.
  - Mutation checks: dropping the "source the model saw" condition fails a domain test, and turning off digest observation fails the host test.

## V5c summary

- **Repository imports:** these are v1's rules.
  - Only an exact public GitHub commit is accepted: `https://github.com/owner/repo[.git]` with no port, user info, query or fragment, and a full 40-hex SHA. The URL is checked before any network call.
  - The archive comes only from the fixed origin `codeload.github.com`: no redirects, cookies or credentials, at most 16 MiB, never extracted to disk.
  - It is parsed and indexed by the V5a library; graphs are limited to 12 MiB.
  - At most four imports per project. Importing the same commit again returns the saved import without downloading.
  - Every read is scoped to the project, so another project's import ID is `NOT_FOUND`. A file is readable only at a saved path.
  - Six endpoints are ported: list, import, get with graph, file, path and drift between two saved imports.
- **Moved to V8:** the routine-repair scope and the up-front team authorization.
  - The routine-repair scope is validated against repair-cycle state (v1 `IsCoordinationSource`) and is read only by collaboration, repair and root cause.
  - The up-front authorization is consumed by binding a delegation that immediately starts a collaboration, and its stop and recovery read the collaboration table.
  - Porting either now would store authority that nothing can check, the same reason they left V4.
- **Smoke checks:** v1's import checks (lines 2084-2323, 30 call sites) are carried as follows:
  - the URL checks almost verbatim, in Domain tests;
  - the store and HTTP acceptance checks against the v2 API, in Host tests, with the same fixture archive and the v1 check text as assertion messages.
- **Tests:** 388, as follows:

  | Project | Tests |
  |---|---|
  | Domain | 158 |
  | Application | 53 |
  | Agents | 54 |
  | CodeAtlas | 18 |
  | Infrastructure | 40 |
  | Host | 55 (1 Windows-only skip) |
  | Architecture | 10 |

- **Owner host (Windows, 2026-12-02):** 388 tests, 386 passed, 2 skipped (Unix permission bits; symbolic links need extra rights).

  The downloader is tested through a fake HTTP handler; no test touches the network. The host suite was repeated 3× with no failures.
  - Mutation check: dropping the project condition from the file query fails the cross-project test.

## V6a summary

- **Project drafts:** six draft/HTML routes are mapped in PARITY, bringing coverage to 67 of 124 endpoints ported or replaced. Drafts bind the approved specification and architecture; the durable `draft.generate` handler requests a 1–5-file manifest, permits exactly one manifest correction, and rechecks current approvals before model calls and saves. Cancel, restart interruption and ZIP export are source-only operations.
- **HTML preview:** the static HTML artifact is validated and persisted; GET retrieves the latest artifact and POST creates one. Neither drafts nor previews compile or execute generated source.
- **Agents and persistence:** the three v1 policies are ported verbatim and pinned by SHA-256 with LF-normalized policy hash tests. Drafts and previews use the shared agent pipeline and EF stores; migration `V6aDraftsHtml` adds their persistence.
- **Known differences from v1:**
  - No streaming `ModelOutputReceived` events, because the v2 transport is not streaming.
  - Role identity text precedes the prompts.
  - Long inputs are split across messages of at most 17,000 characters.
  - Drafts run as a durable job rather than the v1 coordinator's background task.
  - A final transport-layer rejection retains its error code instead of becoming `MODEL_OUTPUT_REJECTED`.
- **Validation:** implementation commit `71b988c` records 419 tests (418 passed, 1 skipped on Linux). This is historical contributor-reported evidence, not a fresh verification. The documentation session has no .NET SDK. Standalone format/build results and mutation-check evidence were not separately reported.
- **Owner host (Windows, 2026-12-02):** 419 tests, 417 passed, 0 failed, 2 skipped; reported test duration 8.468 s. Tested implementation and documentation checkpoint `9aa6248` (PR #264). The subsequent evidence-only commit changes no code.
- **Merged:** PR #264, owner-authorized, merge commit `8025e87`. V6b implementation was separately authorized after the merge. No execution gate changes.

## V6b summary

- **Contract preview:** authenticated GET and byte-exact JSON download of the legacy M1 wire contract, schema `codingassistant-task-contract-v1`. It binds the current approved specification, actual project objective, latest generated draft's sorted, safe, case-insensitively distinct paths, and the historically qualified model. The 24,576-byte bound and exact UTF-8 hash are preserved. The externally defined wire digest is over the original property order (not the internal canonical JSON representation); the approved specification hash is the current v2 hash. The model name is a narrow historical qualification constraint, not a default or a fallback.
- **Task build admission:** only 1–5 .cs/.csproj files, including at least one .csproj, may prepare a scope. The build and append-only events persist with a unique request ID and project cascade deletion. Repeated requests return the same build only for the same project and exact contract; otherwise IDEMPOTENCY_CONFLICT. Preparation, acknowledgement and start validation read the current specification and latest draft in the same SQLite transaction through the owning modules.
- **State and events:** Prepared → ScopeAcknowledged or Cancelled; ScopeAcknowledged → Cancelled. Acknowledgement requires the exact APPROVE phrase and contract hash. Repeated acknowledgement/cancellation is idempotent; cancellation works even if the approved specification changes. The event cursor retains the v1 1–100 page bounds. Every view reports executionEnabled=false and INTEGRATED_SECURITY_QUALIFICATION_PENDING.
- **Closed start gate:** requires ScopeAcknowledged and the exact current contract, then always returns 503 EXECUTION_UNAVAILABLE. No runtime adapter, job, model call or generated-source execution is attached.
- **Persistence:** additive EF migration `V6bTaskBuilds` and model snapshot authored from the existing migration conventions. Because the continuation environment has no .NET SDK, the migration was not generated by dotnet ef and has not been independently compared with its output. The owner-host test run and EF model consistency check passed (see below). Separate solution-wide format/build output and mutation-check results have not been reported.
- **Tests authored:** eight Domain cases and five HTTP integration cases; cascade fixture expanded. Re-expresses v1 preview/download, non-.NET rejection, exact/idempotent acknowledgement, closed start, cursor replay, stale scope and cancellation checks; adds unqualified-model and cross-project request-ID rejection. Mutation checks are pending. No live qualification claimed.
- **Owner host (Windows, 2026-12-02):** checkpoint `69f460f` (PR #265), 432 tests, 430 passed, 0 failed, 2 skipped; test duration 13.102 s. Subsequent evidence-only changes do not modify code.
- **Owner-host EF verification (2026-12-02):** `dotnet ef migrations has-pending-model-changes --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure` — build succeeded; `No changes have been made to the model since the last migration.`
- **Merged:** PR #265, owner-authorized, merge commit `9edc7ad`. V6 is closed; retain the distinction between passing test/EF checks and unreported standalone solution-wide format/build and mutation-check results. No execution enablement or v1 cutover is authorized.

## V7a-0 — negative-first baseline

- Owner authorized V7 after #265. All new source changes are tests and documentation only; 11 new model-free test cases authored. No .NET SDK in continuation environment.
- **Owner-host Windows (2026-12-02):** checkpoint `e02e09e` (PR #266), 443 total, 441 passed, 0 failed, 2 skipped, 8.641 s. All eleven additional cases accounted for in the passing total; evidence-only changes do not modify tests. Separate solution-wide format/build and deliberate mutation-check results have not been reported.
- See [V7 negative-first verification](V7_NEGATIVE_TESTS.md) for the current test coverage, the remaining v1 negative-test port inventory and mandatory platform containment qualification. No new routes; endpoint coverage stays 76/124.
- **Merged:** PR #266 at `936574a` by explicit owner authorization. V7a-1 authorized. Retain the outstanding format/build and mutation evidence distinction; no adapter behavior before the required mutation checks. V8 remains blocked by #238–#243. No real execution or cutover authorized.

## V7a-1 — M1 intent and authorization domain

- Separate legacy M2 control plans (not the Technical Lead implementation plans), immutable plan versions and exact approval, preserving the v1 PascalCase JSON wire hash and planning-only scope. Reuse the fixed historical M1 qualification model constant from the task-contract boundary; no model selection or call.
- Pure M1 intent state and strict fixed-fixture executable plan validation ported from v1 RunStore, ExecutionStore and M1ProcessRunner.VerifyExactBoundPlan. Exact project/run/plan binding, approved current control plan, separate executable hash, bounded known JSON fields and fixed fixture identity; reject rehashed scope escalation and altered runtime fingerprints. Start always refuses execution even after matching approval. No persisted admission or dispatch is implemented here.
- Negative tests authored first in `0458c72`; domain implementation follows in `88a593a`. 27 test cases (8 facts and 19 inline theory cases). Covers idempotency comparison, stale or wrong planning approval, distinct execution approval, cancelled intent, mismatched fingerprint, malformed or additional plan fields, and no transition from recovery/consumed states back to authorization. Recovery checks here test the transition table only, not a running process, database or crash recovery.
- **Owner-host Windows (2026-12-02):** checkpoint `4e02589` (PR #267), 470 total, 468 passed, 0 failed, 2 skipped, 7.784 s. All 27 additional cases accounted for in the passing total. Evidence-only changes do not modify code. Separate solution-wide formatting/build and mutation-check results remain unreported; no .NET SDK in continuation environment. No new migration, API or adapter. Coverage remains 76/124.
- **Merged:** PR #267 at `da0a680` by explicit owner authorization. V7a-2 authorized: transactional intent/authorization persistence, event sequences and HTTP mappings. Real lifecycle/recovery and the required mutation and platform checks remain outstanding. V8 remains blocked; no execution or cutover authorized.

## V7a-2 — M1 durable control plane

- Test-first HTTP cases committed at `50d9c00`, followed by transactional Application/Infrastructure/Host wiring (`596291e`), schema (`7f8a2c1`), and stale-preview/FK negatives and separate cancellation routes (`8f3f954`). Six new model-free host tests; expected total 476. Owner reported all green on the requested Windows format/build/test and EF consistency validation (2026-12-02); exact counts, timings and command output not separately supplied. Existing cascade test expanded.
- Separate versioned control plans, run intents and event rows, with a project-to-plan-to-run-to-event cascade, global unique request ID, checked enum states, plan-version foreign key and optimistic concurrency tokens. All mutations recheck current authority inside a SQLite transaction. Matching intent request replay returns the same saved record even when cancelled/stale; reusing it for another binding is rejected. Cursor replay remains durable.
- Twelve authenticated routes mapped: seven control-plan/intent routes ported or replaced pending validation; five executable-preview, authorization, pre-start cancellation and closed start routes staged. The production preview source always refuses; a test-only source exercises exact preview and authorization. No client-supplied executable preview, model/process, adapter or dispatch. Start validates intent/approval then refuses; missing or invalid authorization can produce 404/409 before the 503 gate (v1 disabled coordinator returned 503 earlier). This difference is explicit and the five staged routes are not counted as full parity.
- Plain intent cancellation is distinct from cancelling an executable preview; no active execution cancellation or reconciliation implemented. No automatic replay or start is wired. No live process restart or runtime fingerprint acquisition claimed.
- Migration `20261202133000_V7a2M1Intents` and EF snapshot/designer manually authored from established schema conventions, not generated with EF tools. Local format/build/full tests and `dotnet ef migrations has-pending-model-changes --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure` required before acceptance. No SDK here.
- Merged #268 at `3f0b855` by owner continuation authorization. Continue V7 negative-first exact source scope and lineage (including CaptureDigest), source smoke consent/result tests, binder, durable runtime and evidence. Mutation checks remain mandatory before adapter behavior; V8 remains blocked by #238–#243. No execution enablement or v1 cutover authorized.

## V7b — exact source scope and lineage

- Owner reported V7a-2 all green and authorized continuation; #268 merged at `3f0b855`. Exact prior test total and timings were not supplied.
- Tests first at `958e40d`; read-only source and lineage reader plus verification-scope endpoint at `6d732ed`, additional scope/path and ancestry regression cases at `6a50201`. Eleven new cases (ten Host, one Infrastructure). Formatting-only fixes at `0df1cc4` and `16ba0e0`. Owner-host Windows (2026-12-02), checkpoint `16ba0e0` (PR #269): 487 total, 485 passed, 0 failed, 2 skipped, 8.304 s. Separate final formatting/build results not explicitly supplied; mutation evidence pending. No SDK in continuation environment.
- Read current planning, run identity, source and provenance from the same SQLite transaction. Recompute source file hashes, check latest completed run, exact plan/specification/architecture/model bindings, static-web profile, bounded file paths/size and clean preflight. Follow existing V5 source-write, accepted Software Engineer lease and inheritance evidence; incomplete chains, mismatched parent hash, cycles, unproven writes or wrong digest/lease binding cannot yield complete lineage. Bound ancestry to 128 runs and total writes to 4096. No new provenance tables.
- The legacy scope descriptor hash is preserved for valid source. The v2 lineage digest uses canonical hashes of recorded ancestry and write/lease evidence (not a byte-identical v1 lineage digest); the additional reviewBindingSha256 binds both scope and lineage. Strengthening over v1: incomplete lineage blocks the candidate itself. All outputs are GENERATED_NOT_TESTED and executionEnabled=false; no executable authorization exists. No runtime evaluation or admission consumes the review binding yet.
- Endpoint coverage: 84/124 full mappings, owner-host tests green; five M1 routes remain staged. No migration or production runtime adapter.
- Merged #269 at `d4b9a0b` by explicit owner authorization. V7c authorized; port source smoke consent/result integrity negatives and binder/lifecycle/evaluator checks; require the exact review binding in future admission. Mutation and real containment evidence remain outstanding; no adapter behavior until required checks. V8 remains blocked; no cutover.

## V7c-1 — source smoke consent and normalized result integrity

- PR #269 merged at `d4b9a0b`. Negative tests committed first (`aed3cca`), then pure parser and closed consent route (`58e59c6`). Twenty-four new cases (22 Domain, 2 Host). Owner-host Windows (2026-12-02), checkpoint `c3f31cf` (PR #270): 511 total, 509 passed, 0 failed, 2 skipped, 7.384 s. Separate formatting/build output not supplied; mutation and runtime qualification outstanding. No SDK in continuation environment.
- Port v1 `SourceSmokeCoordinator.RequireOwnerConsent`: explicit container-only browser sandbox acknowledgement and exact current scope hash. Strengthen with the combined V7b review binding, full lineage and non-executable candidate checks. Owner-only POST reads current scope via the transactional reader, rejects missing disclosure/stale or blocked source, and returns EXECUTION_UNAVAILABLE even on exact consent. Caller-provided flags or report text confer no authority; no dispatch or persistence side effects.
- Port v1 `WindowsDockerSourceSmokeRunner.ParseRunnerResult` as a pure Domain parser. Exact compact core or full known v1 runner metadata shape, bounded JSON, no unknown or duplicate fields/checks, nine exact checks, consistent counts, mandatory containment and confirmed cleanup for non-blocked results, fixed sandbox declaration and explicit false promotion flags. Full metadata additionally checks no mounts/no network/no model/no runtime qualification, digest shapes and source count. Known blocked codes are retained, arbitrary diagnostics redacted. Complete positive report is only SMOKE_PASS_NOT_VERIFIED; containment failure cannot be a functional test failure.
- The compact parser shape is for compatibility/model-free tests only; neither it nor full metadata establishes trusted identity, pinned image/archive/source equality, independent cleanup or evaluator provenance. The parser is not wired to a runtime or evidence ingestion endpoint; no result is persisted. The new source-smoke POST is staged (84/124 full mappings, six staged). No new schema.
- Merged #270 at `e924dc6` by explicit owner authorization. V7c-2 durable smoke receipt admission/currentness/interruption and evidence readback, with exact independent binding and negative tests before wiring. Binder, adapter, active cancellation, evaluator and platform qualification remain outstanding. Deliberate mutation and remaining V7b adversarial checks must precede adapter behavior; no execution or cutover authorized. V8 still blocked.

## V7c-2 — durable source smoke receipts

- PR #270 merged at `e924dc6`. Initial twelve-case checkpoint (eleven cases authored first at `7189c05`, one additional compact-report case at `ed57c95`); store and domain contracts at `db065ae`, schema at `9ed3e45`. Owner-host Windows (2026-12-02), checkpoint `d3db18f` (PR #271): 523 total, 521 passed, 0 failed, 2 skipped, 11.071 s. EF command reported Build succeeded and `No changes have been made to the model since the last migration.` Separate formatting output not supplied; mutation and runtime qualification remain outstanding. No SDK in continuation environment.
- EF receipt store reuses the engineering module's transactional source/lineage reader and a CodeAtlas pure scope inspector through an Application port. Reservation validates exact current scope and combined review binding, isolation acknowledgement and bounded host pins; unique request identity returns the existing receipt only, rejects rebinding. Report recording requires the same receipt ID, review binding and host-observed artifact pins; full wire metadata and process exit/cleanup observations must agree before a smoke-only pass. No raw report text persists; normalized core only. Historical readback includes pins and reports, recomputes currentness from source/lineage, and never claims VERIFIED.
- Running/Recorded/Interrupted state transitions with immutable identity and optimistic state token. Startup recovery interrupts unfinished rows without replay. Partial unique index on project with cleanup_confirmed=0 denies new reservations while cleanup is unresolved, including interrupted receipts; no reconciliation or cleanup claim is available yet. Future native lifecycle must guard project deletion/cleanup before enabling any execution.
- Authenticated readback route ported; existing source-smoke POST still returns EXECUTION_UNAVAILABLE on valid consent and cannot create a receipt or accept a report. Internal reserve/record operations exercised with controlled fixture observations only; no production runtime adapter or host observation producer exists. Pins supplied in fixtures are not actual pinned image/archive measurements; exact archive-to-source and independently observed containment/cleanup require the qualified binder/adapter. No live smoke run.
- Migration `20261202145000_V7c2SmokeReceipts` and snapshot/designer manually authored, with project/run cascade FKs, state/report constraints and unique request/unresolved cleanup indexes; cascade fixture expanded. Owner-host full suite and EF consistency check passed; separate formatting output not supplied. 85/124 full mappings; six staged.
- Merged #271 at `3f8bda5` by explicit owner authorization. V7d authorized: evaluation binder and native admission negative-first. Remaining V7b adversarial vectors, mutation checks, real host observation producer and containment qualification must precede adapter behavior. V8 remains blocked. No execution or cutover authorized.

## V7d-1 — binder pins, historical attempt exclusion and closed transport consent

- PR #271 merged at `3f8bda5`. Tests first (`af935da`), then read-only pin and pure Domain validation contracts (`fea268c`). Twenty new cases (17 Domain, 3 Infrastructure). Owner-host Windows (2026-12-02), checkpoint `129fc36` (PR #272): 543 total, 541 passed, 0 failed, 2 skipped, 12.494 s. Separate formatting/build output not supplied; mutation and runtime qualification outstanding. No SDK in continuation environment.
- Port exact 12 planning-module and 43 historical pilot-file pin closures from v1; require explicit absolute regular non-reparse paths and matching SHA-256 bytes, deny missing/substituted pins and changed dependencies. Bounded decoded response reader rejects overflow and cancellation. This is a read-only primitive, not a process invocation or enrolled host. Same-account path races and trusted launch identity require separate qualification.
- Port the v1 complete historical attempt exclusion guard: exact named groups including native job/I/O stages, 23 distinct valid attempt identities, reject missing/duplicate/renamed cases or reuse. This validates identity exclusion only, not complete qualification receipt policy, chain digests or historical host provenance.
- Strict v1 candidate transport metadata validator checks exact response keys, selection identity, artifact, policy, adapter, evaluator, engine, source and asset count, byte bounds, digest shape and false promotion flags. No actual transport bytes are created or measured here. Canonical v2 consent preview binds proposal authorization, pilot binding, complete historical evidence digest, source lineage/review binding, runtime profile, attempt, raw descriptor hash, transport hash and actual canonical historical identity input. Exact confirmation and current binding required, then registry gate rejects; even a hypothetical qualified/executable registry cannot bypass the adapter gate. No executable authorization state.
- No new routes or schema; 85/124 complete mappings, six staged. V7d-1 primitives are not registered as a production process, binder, review/admission store or route. No qualification receipts fabricated, v1 unchanged.
- PR #272 merged at `b11f4f2` by explicit owner authorization. V7d-2 authorized: complete historical receipt policy/chain validation, deterministic current source archive and evaluation-plan review binding; respect V8 behavioral-contract-review dependency (no synthetic reviewed contract in production). Then durable proposal/admission single-attempt ledger and trusted host transport with bounded process lifecycle; exact independent host observations and mutation/containment qualification before runtime behavior. V8 remains blocked. No execution or cutover authorized.

## V7d-2a — complete historical summary validation

- V7d-2a (partial V7d-2): tests first (`fbe4816`), then pure Domain legacy-summary validator (`cb77edb`). Seventeen synthetic model-free test cases authored. Owner-host Windows (2026-12-02), reported for checkpoint `b3763f5`: 560 total, 558 passed, 0 failed, 2 skipped, 12.094 s. Separate HEAD, formatting/build and mutation-check output not supplied. No schema changes. No .NET SDK in continuation environment. Require complete job-I/O response schema, 23 distinct attempt identities, exact policy descriptor wire hashes and original/upgraded policy consistency, cross-stage pin consistency, five recomputed legacy sorted-key chain links (including complete/build/dispatch), fixed/interruption separation and explicit false promotion flags. The base digest binds raw receipts unavailable in the summary and cannot be independently recomputed here. No receipt selection/readback, pinned inspector transport, independent raw-receipt/archive inspection or current host pin comparison is wired. No production consent changes, persistence, schema, route, runtime or promotion. 85/124 complete mappings, six staged. PR #273 merged at `786e610` by explicit owner authorization. Next: finish historical inspector binding and proceed with deterministic source archives and approved-plan criteria/review binding. V8 remains blocked; no synthetic approval in production. Mutation and actual platform qualification remain outstanding.

## V7d-2b — pinned historical inspector binding

- V7d-2b (historical inspector binding): #273 merged at `786e610` by explicit owner authorization; authorized working branch fast-forwarded. Shared synthetic fixture and 19 additional model-free test cases authored before corresponding production behavior (`a3c415b`, `78954ce`, `fa860fb`, `42a3db6`); binding implementation `1ee9052`, fixed read-only transport `78522b4` and follow-up pin/path/error corrections through `de4ba4f`. Owner-host Windows (2026-12-02), reported for checkpoint `5adad8f`: 579 total, 577 passed, 0 failed, 2 skipped, 10.745 s. Separate HEAD, formatting/build and mutation-check output not supplied. Exactly ten distinct canonical receipt basenames in selected order; immutable owner-supplied pin snapshot; original 43-file closure plus independently supplied inspector and native I/O bridge hashes; verified canonical Node/Docker paths, rechecked pins before and after inspection. Recompute v1 dispatch 38-file and job 43-file wire digests independently and compare Node/Docker/bridge identities against current pins. Fixed Windows-only Node invocation of the existing v1 historical inspector over stdin with pinned Docker metadata queries, shell disabled, Node overrides removed, 60-second deadline and bounded stdout/stderr; cancellation/kill are best effort, not a cleanup claim. Historical assembly hashes are not substituted for current host identity. New v2 binding hashes exact receipt order, current pin set and validated raw summary. No production DI/HTTP/model exposure, owner configuration loader or historical receipt persistence; no live inspector invocation or actual ten-receipt host acceptance performed. The original JS inspector remains responsible for raw receipts/archives; synthetic responses do not prove that it ran. No new schema or endpoint mapping; 85/124 complete, six staged. No execution promotion, new native execution adapter or V8 review bypass. PR #274 merged at `c5b2373` by explicit owner authorization. Next: deterministic current source archives and approved-plan criteria/review binding; owner-local configuration/real inspection acceptance before production use. Remaining mutation and platform qualification gates are unchanged.

## v1 changes to port

v1 behaviour merged to `main` after V0. Add a row for each such PR.

| Merged PR | Area | Change | v2 slice | Status |
|---|---|---|---|---|
| #254 | Build | CA1416 suppression for v1 smoke tests | — | Not applicable to v2 (no top-level test programs) |

## V7d-2c — deterministic source archives

- V7d-2c (deterministic source archives): PR #274 merged at `c5b2373` by explicit owner authorization. Test-first commit `87cbabf`; archive binding `e263866`, fixed ZIP32 writer `a16e0e7`, reference vector and additional bounds/alias tests `0b299dc`, exact index filename `6852bd2`. Ten additional model-free Host test cases. Owner-host Windows (2026-12-02), reported for checkpoint `c2dc8a6`: 589 total, 587 passed, 0 failed, 2 skipped, 12.146 s. Separate local HEAD, formatting/build and mutation-check output not supplied. Uses V7b's existing transactional verification snapshot and exact combined scope/lineage review binding; checks current approved plan/specification/architecture/model, latest complete source and preflight through the scope inspector. Revalidates ordered manifest, UTF-8 byte hashes/lengths and source fingerprint; 1–12 files, 65,536 bytes/file, 160,000 bytes aggregate plus existing source bounds. Enforces narrower legacy trusted ZIP parser path rules (ASCII safe paths, lowercase supported extensions, exact root index.html), rejects reserved DOS device names, case-aliased directories, NUL, leading BOM and invalid UTF-16 rather than silently changing bytes. Writes a fixed ZIP32 stored-entry wire format with ordinal names, CRC32, fixed DOS date 2000-01-01 and no extra fields, comments, compression, data descriptors, or OS-dependent metadata. Returns defensive byte copies and distinct archive digest and canonical scope/lineage/archive binding. Independent Python struct/zlib reference vector verified via zipfile with SHA-256 `57b931a08d66bbf37e15ac6fb45cac0740d5ac1b7226757ddaf4486f21edff46`; C# golden-vector assertion, framework ZIP roundtrip and negative tests passed in the reported owner-host suite; not independently run here (no SDK). No claim of live JS consumer or platform qualification. Historical ZIP hashes are not reused; future admission must recapture the current binding in the persistence transaction. No schema, routes, production runtime integration or gate changes; 85/124 full, six staged. PR #275 merged at `a98eb89` by explicit owner authorization. Next: V7d-2d approved-plan criteria and review binding, fail closed until the actual V8 reviewed contract dependency. Remaining live inspector acceptance, owner configuration, mutation and platform qualification outstanding.

## V7d-2d — approved-plan criteria and evaluation review binding

- V7d-2d (approved-plan criteria and evaluation review binding): PR #275 merged at `a98eb89` by explicit owner authorization; authorized branch fast-forwarded. Tests first `5d587f6`, criteria capture `491bf4e`, separate review vectors `e1944c3`, coverage `c69e50f`, binding `7c63ada`, rehashed adversarial vectors `24deb28`, stored-outline shape check `2519f85`. Thirty additional model-free Host cases. Owner-host Windows (2026-12-02), reported for checkpoint `32c74c8`: 619 total, 617 passed, 0 failed, 2 skipped, 14.479 s. Separate local HEAD, formatting/build and mutation-check output not supplied. Capture from the existing transactional verification snapshot: exact current archive, source, scope and lineage; recompute the entire approved plan hash from the validated outline and reject unknown/duplicate stored outline fields, malformed or changed criteria. Derive every criterion ID as work-item ID plus one-based ordinal; preserve exact text, bound count and text, immutable criteria and scope, canonical criteria and input binding. No automatic evaluator selection. Explicit future V8 owner-host reviewed behavioral receipt must match project, Reviewed state, contract hash, current plan/specification/architecture/criteria, exact evaluator and structural coverage of all seven fixed Calculation Journal cases; absent/non-current/revoked receipt fails closed. Validate legacy non-executable admission preview, exact candidate and admission wire digests, current archive/source/scope/model/evaluator, qualification metadata, exact normalized reviewed mapping and false promotion flags. Bind raw descriptor hash plus receipt ID, contract, criteria and archive lineage to canonical v2 review digest; exact REVIEW EVALUATION acknowledgement and recaptured binding required. This is pure validation, not durable owner review or a runtime grant. Test-only synthetic mappings are deliberately not semantic approval and have no production registration. V8 still blocked by #238–#243; no actual reviewed contract provider, live pinned planning binder receipt/host verification, persistence or production route wired. No schema/endpoint changes; 85/124 full, six staged. No .NET SDK here; owner-host format/build/test required. PR #276 merged at `5cac415` (full SHA `5cac415ba3367fea209035ca76ae789c6a10757a`) by explicit owner authorization. V7d-2 implementation/owner-host model-free test checkpoint complete; no execution qualification or runtime promotion. V7d-3 is next. Next V7d-3: durable native proposal/admission single-attempt ledger (preserve closed gates; no synthetic V8 review). Outstanding before actual adapter behavior: V7b remaining adversarial and mutation cases, owner-local configuration and live read-only historical inspection/binder compatibility, actual contract review dependency, bounded trusted native transport, lifecycle/recovery and platform containment. V1 remains product until V10 explicit cutover.

## V7d-3 — next: durable native proposal and admission ledger

PR #276 merged at `5cac415` (full SHA `5cac415ba3367fea209035ca76ae789c6a10757a`) by explicit owner authorization. V7d-2 implementation/owner-host model-free test checkpoint complete; no execution qualification or runtime promotion. V7d-3 is next.

- Start from the merged V7d-2 checkpoint on the authorized working branch. Read the legacy native proposal, authorization, admission, transport and recovery stores plus the V7b/V7c transactional patterns and the V7d-1/2 validators before designing the ledger.
- Port negative tests first: exact proposal/current approval/source/lineage/archive/review/profile/historical evidence/transport identities; explicit acknowledgement; global attempt uniqueness and historical exclusion; same-request idempotency without a second reservation; changed binding/replay/concurrent admission refusal; revocation and cancellation; interruption/recovery without automatic replay; unresolved cleanup blocks another attempt. Use real SQLite tests for atomicity, constraints and restart behavior. Keep review/authorization and actual dispatch separate.
- Keep the production gate closed. V8 behavioral-contract review remains unavailable until #238–#243 merge or close and final semantics are ported; do not fabricate reviewed contracts or register a synthetic evidence provider. No live process, container, model, generated code, native launch, or cleanup promotion in V7d-3.
- Follow with bounded trusted native transport, lifecycle/ownership and exact independent cleanup recovery, evaluator and delivery evidence, and platform containment. Complete remaining V7b adversarial and deliberate mutation tests, owner-local configuration and actual read-only inspection/binder compatibility before adapter behavior. Requalification and explicit execution promotion remain separate.
- Endpoint parity unchanged: 85/124 full, six staged, 33 not complete or staged. V8 then V9 then V10 explicit cutover, with v1 remaining the product until then. No change to approved architecture or security gates.

## V7d-3a — review and proposal state rules (owner-host model-free tests green; merged)

- First bounded part of V7d-3, not the complete durable ledger. Legacy review/proposal/admission stores distinguish Previewed/Reviewed, Proposed, Prepared, Authorized, Consumed, and recovery; the two executable-policy stops remain mandatory.
- Negative-first Domain tests `82e2325` and Host binding tests `87662d6`; implementation `df49a4e`, `2d4a304`, `969f8b3`, `dcc54e2`, `c126527`; exact rejection-code and same-bytes/changed-lineage test additions `e006e80`, `aebbcc1`.
- Canonical native evaluation identity is captured only after existing V7d-2d validators recapture current approved plan, specification, architecture, model, exact source/scope/lineage, archive and its binding, criteria, input, candidate/admission, independent behavioral review/contract/evaluator and the exact current registry descriptor. The domain identity is a value, not a proof of provenance; future persistence must reconstruct it, not accept claimed digests from callers.
- Explicit review Previewed → Reviewed, cancellation and interruption; separate proposal bound to one reviewed record, request identity and canonical authorization hash. Review acknowledgement uses the full v2 review hash, not the legacy admission hash. Exact currentness required for proposal and authorization checks. Revocation/interruption is terminal. Even correct authorization fails at registry/adapter policy. No executable state or launch/cleanup claim.
- Owner-host Windows model-free suite (December 2, 2026), reported for PR #277 checkpoint `3b7c42a`: 647 total, 645 succeeded, 0 failed, 2 skipped, 16.090 s. All 28 expected additional cases accounted for against baseline 619. Standalone local HEAD, formatting/build and deliberate mutation-check output not supplied; no SDK in continuation environment. No schema change or runtime qualification.
- Next after owner-host validation and explicit merge: V7d-3b transactional EF/SQLite review/proposal and prepared admission records, trusted recapture port, exact historical and transport binding, uniqueness/idempotency/concurrency, cancellation/revocation/restart and unresolved cleanup constraints. Persist only non-executable states until required gates and V8 review provider exist. Real SQLite tests must cover competing requests and rollback. No production provider, route, migration, reservation, dispatch or execution grant added by 3a. No parity change (85/124 full, six staged).

## V7d-3b-1 — transactional review and proposal persistence (owner validation green; merged)

- PR #277 merged at `63e3c838a262d63082223797a12a3f1b52023acf` by explicit owner authorization; working branch fast-forwarded.
- Negative-first Host tests `f535944` specify real SQLite round-trip, exact retry and cross-project rejection, missing/revoked review and changed lineage, atomic cancellation/revocation, restart and competing proposals. Additional constraint, tampering and rollback vectors `f995592`. Eleven new cases; expected 658 total (656 pass, two skips if green).
- `EfNativeEvaluationLedger` recaptures existing authoritative engineering verification snapshot and trusted review/preview evidence inside one transaction, using the CodeAtlas inspector and the existing V7d-2d validators. No caller-provided identity is accepted. Future V8 evidence reader is an explicit infrastructure seam; fixture reader is test-only and no production provider or route is registered.
- Durable review/proposal identities, exact request retry, global unique request keys per operation, unique full review identity and one proposal per review. Stored identity and authorization hashes are recomputed. EF state concurrency tokens and SQLite uniqueness/foreign keys/check constraints; no Authorized/Consumed or launch state. Cancellation revokes proposal in same transaction; startup recovery-only entry point interrupts pending reviews and proposals without replay. No actual execution or cleanup claim.
- Owner Windows validation at `469863e`: format clean, build succeeded (6.2 s), EF confirmed no pending model changes; all Host tests passed, full suite 658 total / 655 passed / 1 failed / 2 skipped (20.189 s). Existing project cascade fixture did not populate the new ledger. Test-only correction `6ae83e7` seeds reviews and proposals for both projects and checks deletion, survival and orphan absence without weakening existing assertions. Owner rerun at requested correction checkpoint: 658 total / 656 passed / 0 failed / 2 skipped (18.145 s). No production code or schema changes after successful EF check. Standalone rerun format output and local HEAD not separately supplied; no deliberate mutation run. Migration `20261202160500_V7d3NativeEvaluationLedger` owner-validated; explicit merge authorization pending.
- V7d-3b-2 next: prepared admission table, exact historical receipt/transport/consent binding, globally unique attempt identity and historical exclusion, exact/conflicting retry, concurrent reservation, revocation/recovery and unresolved cleanup blocking. V7d-3 remains incomplete until those tests pass. No runtime authorization or qualification; V8 dependency remains closed. Endpoint parity unchanged (85/124 full, six staged).

## V7d-3b-2 — prepared native admission reservations (owner tests and EF check green; merged)

- PR #278 explicitly merged at `4d9f604e3ef9557a473174104403a6ca12a4b6f7`; owner Windows baseline 658 total, 656 passed, zero failed, two expected Windows skips; prior EF model check green.
- Negative-first admission tests `637feda`, shared fixture and restart correction `b6bb0ae`, `884d9f3`; isolated fixture and additional database/rollback/historical retention/cleanup tests `8cbf4af`, `6045861`. Nineteen new cases; expected total 677, 675 passed, two skips. Synthetic evidence is test-only.
- One SQLite transaction reconstructs current approved engineering source, lineage, independent behavioral review, binder candidate/plan/archive/criteria/profile and proposal authorization; trusted pilot reader supplies historical inspection pin binding and read-only transport metadata. Full historical summary chain and 23 historical IDs validated, transport selection derived from current candidate, dispatch digest, upgraded policy/adapter, evaluator, source and asset count; consent additionally binds full Job-I/O history, lineage/review/profile, proposal and exact descriptor/transport bytes. Retains exact bounded descriptor JSON and the historical binding and complete history digests. Retry and authorization recapture before matching; no execution or runtime qualification granted.
- Durable Prepared/Revoked/Interrupted admission, unique request/proposal/attempt/consent, FK to proposal and independent attempt key; minimal global attempt exclusions retain both historical IDs observed in successful preparations and fresh reservations after cancellation, restart and project deletion. Cancellation/revocation cascades in the same transaction; startup interrupts pending rows without replay. No Authorized/Consumed states; correct confirmation still fails at registry/adapter gates.
- Host-wide unresolved cleanup fence checks independent native attempt cleanup-pending flag and existing unresolved smoke receipts. A prepared reservation does not imply a possible launch or cleanup confirmation. Native cleanup flag is exercised only via SQL fixture, with no production setter or clearance path; exact native launch claim, recovery identity and independent cleanup observation remain subsequent work. No synthetic review/transport provider or production endpoint is registered.
- Owner Windows validation for requested checkpoint `3e9b002`: 677 total / 675 passed / 0 failed / 2 skipped (19.898 s). All 19 expected new cases accounted for. EF migration `20261202163000_V7d3NativePilotAdmissions` pending-model check: build succeeded, no changes since last migration. Separate standalone format/build output and local HEAD were not supplied; deliberate mutation checks not run. Explicit merge authorization pending. No runtime qualification.
- V7d-3 durable planning/reservation implementation has green owner tests and EF consistency; PR #279 merged by explicit authorization. Next V7d native trusted transport and lifecycle/ownership work (exact milestone to be confirmed against roadmap after validation), exact independent cleanup recovery, evaluator/delivery and platform containment. V7b adversarial and mutation tests, actual pinned owner-local inspector/binder compatibility and V8 independent behavioral review dependency remain outstanding; no execution promotion. Parity unchanged (85/124 full, six staged).

## V7d-4a — trusted native transport capture and pinned preview request (owner tests green; merged)

- PR #279 explicitly merged at `765077a6783420f7696bb4fe49051113950fee01`; owner Windows baseline 677 total, 675 passed, zero failed, two expected Windows skips; EF pending-model check passed. V7d-3 durable non-executable ledger implementation/owner-test checkpoint complete. Working branch fast-forwarded to main.
- Negative-first Host capture tests `91b5d7c` and Infrastructure pinned-wire request tests `f3cf1bd`; implementation `d9f4481`, `e81461c`, `c53b29f`, `4049012`, `cc60494`, `0e71fed`; additional policy/receipt and fixture checks `61b6217`, `1779007`. Twenty-one additional model-free cases (six Host, fifteen Infrastructure); expected total 698, 696 passed, two skips.
- `CaptureTransportAsync` reads exact source and independent review inside a SQLite transaction, reconstructs the approved archive/criteria/contract and full evaluation identity through the existing CodeAtlas inspector, requires current reviewed proposal and exact authorization digest, then commits before future external inspection/preview I/O. Immutable snapshot includes exact camel-case scope/criteria, reviewed contract, qualification metadata, archive base64 and asset count. Re-read required after preview; no public route or grant.
- `PilotTransportRequest` constructs only the existing eight-field `prepare-candidate-transport` stdin request and seven-field selection. The fixed preview script is part of the pinned 43-file closure; no arbitrary script/flag selection. Exactly ten distinct historical receipt basenames are bound to the inspection; only the first seven go into the unchanged legacy transport request; the separate trusted evaluator receipt cannot overlap. Recompute full historical inspection binding and validate all 23 attempt exclusions; transport selection uses the dispatch evidence digest, while the full Job-I/O evidence digest remains separately bound. Validate archive bytes and scope identity, evaluator and exact image/registry/seccomp/PID policy, canonical base64, input/response byte bounds and strict preview descriptor. Completion requires exact before/after database snapshot and historical binding and rechecks file pins. Only synthetic metadata fixtures tested; the actual legacy bridge has not been invoked. This is not evidence of process ownership or host/runtime qualification.
- No schema change, native process launch, Docker action, generated code execution, production DI or provider registration. No runtime or execution gate change. Owner Windows full-suite report for requested checkpoint `e9f9918`: 698 total / 696 passed / 0 failed / 2 skipped (24.781 s), accounting for all 21 expected additional cases. Separate standalone format/build output and local HEAD not supplied; no schema change so EF pending-model check not requested. Actual native preview invocation, deliberate mutations and platform qualification not performed. Explicit merge authorization pending.
- Next V7d-4b: port fixed read-only preview invocation with Windows Job Object ownership at process creation, exact inherited-handle list, pinned executable/script/config/environment, bounded concurrent pipes and deadline, cancellation/termination and independent job membership/empty checks. Keep transient preview job identity separate from durable dispatch attempt. Re-inspect actual pinned historical evidence and recapture current DB snapshot outside external I/O, compare atomically during admission. Do not substitute ordinary Process.Start for native job containment. Fixed-control owner-local qualification before any native generated dispatch. Then native lifecycle/ownership claims, exact independent cleanup recovery, evaluator/delivery and platform containment. V8 independent behavioral review, owner-local configuration, V7b adversarial/mutation gates and explicit execution promotion remain outstanding; parity unchanged (85/124 full, six staged).

## V7d-4b — Windows native preview ownership and atomic recapture (owner tests green; merged)

- PR #280 explicitly merged at `371313bbcea41f70e7b7f4de837e009865ba2b02`; owner Windows baseline 698 total / 696 passed / zero failed / two expected Windows skips. Authorized branch fast-forwarded and verified identical to main.
- Negative-first tests `6768618`; 19 new ownership/environment/byte-limit/worker cases (including actual Windows Job Object creation, independent query, collision and absence), five additional inspector/preview tests (four opt-in Windows Node controls, one pre-cancel test), six SQLite snapshot substitution cases. Owner Windows full-suite report for requested checkpoint `fd834c4`: 728 total / 726 passed / 0 failed / 2 skipped (22.231 s), matching the native-controls-enabled expectation (without pins four additional cases would skip). Standalone format/build, local HEAD, Node path/hash and individual test output not separately supplied. No actual legacy receipt/Docker compatibility or generated runtime qualification; deliberate mutation tests outstanding. Explicit merge authorization pending.
- `NativePreviewJob` uses a unique transient Local\\CodingAssistant-PilotPreview name independent of durable dispatch attempts. Exclusive create rejects existing name; non-inheritable owner job handle, kill-on-close, no breakaway flags. Fixed pinned Node and transport bridge only, shell-free UTF-16 command/environment, PROC_THREAD_ATTRIBUTE_JOB_LIST and HANDLE_LIST applied at CreateProcessW, exact three inherited child pipe ends; create suspended and use a separate query handle to verify exact child membership before resume. Close query handle before resume, terminate exact process handle on failed initial ownership check. No arbitrary command API.
- Explicit child environment allowlists Windows identity/path necessities, replaces pin values, denies nonempty NODE_ / DOCKER_ / OpenSSL overrides, rejects NUL/duplicate allowed names and excessive environment size. No inherited arbitrary secret variables or process-wide environment mutation. Owner configuration and real default local Docker context compatibility still require owner qualification.
- Strict UTF-8 request byte cap, separate long-running synchronous pipe workers for bounded stdout (16000 bytes), stderr (8192 bytes), stdin and exit; fail-fast coordination, 60-second linked deadline, cancellation, termination and independently confirmed empty job, bounded worker shutdown, final pin recheck and named-job absence on success. Nonzero exit, unexpected stderr, malformed/oversized metadata and uncertain ownership/IO block. Job termination is not Docker cleanup proof. Actual frozen historical inspector remains the existing separately pinned read-only implementation (not converted to this preview job).
- `PilotNativePreviewCoordinator` is internal/unregistered: recapture exact DB inputs, inspect full historical evidence, build pinned preview, invoke transient native job, re-inspect historical evidence and recapture DB inputs outside external I/O, require exact current metadata, then reserve only inside existing transaction. `NativePilotEvidence` now requires full immutable snapshot; admission/closed authorization recapture and compare exact scope/criteria/contract/qualification/archive/proposal and identity in the write transaction, no stale or cross-attempt reader. No actual production provider, public endpoint, generated launch, cleanup claim or execution authority.
- Owner-local opt-in fixed Node controls: on Windows set `CA_V2_NATIVE_TEST_NODE` to exact absolute node.exe and `CA_V2_NATIVE_TEST_NODE_SHA256` to its lowercase SHA256; test-only fixture creates harmless pinned scripts in private temp directory, checks real successful launch/pipe EOF, overflow, stderr and cancellation after child + descendant ready marker with independent PID exit checks. These are native process controls, not live legacy bridge/receipt/Docker compatibility or generated source qualification. If pins are absent the four cases skip; explicit opt-in evidence is needed for the native lifecycle checkpoint. Use trusted Node installation, no reparse-point paths. Run local format/build/full tests; no schema changes, EF check not required. No deliberate mutation run.
- Next: exact native dispatch ownership and durable possible-launch/recovery identities, independent cleanup observation, evaluator/delivery and platform containment; owner-local config/actual ten-receipt and pinned preview bridge compatibility, V7b negative/mutation gates and V8 behavioral review still outstanding. Keep runtime/adapter gates closed; parity unchanged (85/124 full, six staged). No production generated execution, runtime promotion or cutover.

## V7d-4c-1 — durable possible-launch identity and independent cleanup fence (owner tests and EF check green; merged)

- PR #281 explicitly merged at `34c497cb2dfa03417a035bd1d4c43cde0a2c456d`; owner Windows baseline 728 total / 726 passed / zero failed / two skips, matching the opt-in native-controls expectation. Authorized branch fast-forwarded, verified identical to main.
- Negative-first Host tests `de6e54a`; 12 additional SQLite/closed-gate cases covering exact persisted identity, deletion/restart, revocation, malformed persisted fields, atomic rollback, conflicting ownership, independent fence even if attempt marker is missing, rechained historical substitution, and schema constraints. Owner Windows full-suite report for requested checkpoint `d763dc6`: 740 total / 738 passed / 0 failed / 2 skipped (19.364 s), matching the native-controls-enabled expectation. Owner confirmed EF pending-model verdict: no changes since last migration; build succeeded. Separate standalone format output, local HEAD, Node pins and individual test output not supplied. Explicit merge authorization pending. No runtime qualification.
- `NativeDispatchObligation` captures exact reserved admission, proposal authorization, consent, descriptor/transport, full historical binding and evidence, engine, upgraded policy, image, candidate, archive and deterministic `Local\\CodingAssistant-Pilot-{attemptId}` job identity. Reconstruct consent and validate the actual historical chain and transport against the prepared admission; digest protects accidental/substituted recovery identity. Recovery integrity does not depend on current project or current profile. Not an executable grant or proof of actual launch.
- Independent `native_dispatch_obligations` table references only the permanent attempt exclusion, not a project/admission/proposal FK. Unique attempt, admission, job and identity; schema restricts states to PossibleLaunch/Interrupted and exact deterministic job name. Host-wide fence checks obligation presence independently of the existing attempt flag. The internal persistence primitive requires a caller-owned SQLite transaction, verifies exact current stored reservation/proposal identity and pending cleanup fences, and atomically writes the independent row plus possible-launch flag; caller must commit before any future launch. It is not registered/called by production dispatch and does not establish owner lease or authorization; tests exercise it explicitly via test assembly visibility. Read-only pending inventory rechecks integrity; no clear/delete or confirmation API. Revocation/startup interrupts without replay or clearing, even after project deletion.
- `BeginDispatchClosedAsync` delegates to the full current admission/consent and dual registry/adapter checks; even exact confirmation cannot create a launch claim. No Authorized/Consumed states, process launch, dispatch bridge, runtime promotion or HTTP route. No synthesized V8 evidence.
- Additive migration `20261202181500_V7d4NativeDispatchObligations` and target/snapshot manually authored because SDK unavailable. Owner Windows full suite and EF model consistency confirmed as above; deliberate mutation checks not run.
- V7d-4c-2 next: exclusive owner-local native lease (cross-process contention and stale owner recovery), exact job/claim commit ordering and guarded lifecycle composition; require actual trusted historical/transport revalidation under lease before claim. Then exact independent cleanup observation and terminal/orphaned obligation reconciliation, evaluator/delivery and platform containment. Do not connect generated dispatch or enable execution without explicit promotion and V8 review. Actual pinned owner-local inspector/bridge compatibility, mutation/adversarial V7b qualification and V8 remain outstanding; endpoint parity unchanged (85/124 full, six staged).

## V7d-4c-2 — exclusive native ownership and guarded claim commit (owner tests green; merged)

- PR #282 explicitly merged at `18c646dc1a7e34df67387f08f25fcdff91ed0a0a`; owner Windows baseline 740 total / 738 passed / 0 failed / 2 skipped; EF pending-model check confirmed. Authorized branch fast-forwarded and verified identical to main.
- Eight additional tests: five lease controls (including real Windows cross-process lock contention and abrupt owner death), three Host controls for live-owner recovery refusal, fresh evidence substitution and disposed lease rejection; existing claim tests now require lease and independently verified commit. Expected Windows total 748 / 746 passed / 0 failed / 2 skipped with Node opt-in. Without Node opt-in four additional skips; Windows process-death test skips on non-Windows.
- `NativeOwnerLease` uses the permanent owner-private `pilot-native-owner.lock` file and exclusive OS sharing, bound to the exact v2 database directory. Rejects missing, relative, redirected and non-local Windows paths, unsafe ACLs/file types, disposed/mismatched leases; never deletes the lock file or takes over a live owner. OS handle release after death does not attest cleanup. Scope is one private database directory, not all unrelated installations or a malicious same-account process; Unix file sharing is for model-free controls, not native execution.
- `PilotNativePreviewCoordinator` now retains the same lease through pinned historical inspection, native read-only transport preview, reinspection, DB recapture and reservation. Extracted owner-only fresh evidence capture returns a lease-bound reader which checks exact proposal/attempt and pins. No production registration. Actual legacy owner receipts/bridge compatibility remains unqualified.
- `PersistPossibleLaunchAsync` requires a live database-bound lease and caller transaction, fresh current admission evidence, full reconstructed consent/transport/history and exact obligation identity before atomic write. `CommitPossibleLaunchAsync` composes claim commit then independent transactional committed-state verification; failure after commit leaves pending obligation. A rolled-back, interrupted, missing or mismatched claim cannot pass the committed check. No process launcher or execution authority is returned. Internal persistence-only helpers have no production dispatch caller; future qualified owner must pass both gates before claiming and retain lease through launch and independent cleanup.
- Native ledger startup recovery acquires the same exclusive lease before interrupting records; refuses live owner, does not replay or clear. Other host startup services are not covered by this lease; this is not a general single-instance host lock. Revocation and project deletion remain conservative fences, not cleanup evidence.
- No schema changes, generated dispatch, runtime promotion, HTTP route or new production provider. .NET SDK/Windows unavailable here; owner format/build/full tests required, no EF check needed. Deliberate mutation runs outstanding.
- Next V7d-4d: exact independent cleanup observation, terminal/orphaned obligation reconciliation, archived journal and container absence evidence under the same owner lease; then evaluator/delivery/platform containment. Actual native dispatch integration and promotion remain blocked by explicit qualification and V8 independent behavioral review; parity unchanged (85/124 full, six staged).

- V7d-4c-2 owner Windows first run on `c880206`: 748 total / 745 passed / 1 failed / 2 skipped (22.342 s), only `Windows_cross_process_lease_refuses_live_owner_and_reacquires_after_death` failed at immediate acquisition after observed process exit. Live-owner rejection and Host suite passed. Test-only correction `b11f7f6` asserts child liveness and exact lease-unavailable error before kill, confirms exit, then observes eventual successful exclusive reacquisition with a bounded five-second window, retrying only lease-unavailable. The precise underlying I/O status was not exposed, so delayed OS release is a hypothesis, not established root cause. No production lease relaxation, file deletion, force takeover or cleanup inference. Owner Windows rerun for requested checkpoint `376893f8`: 748 total / 746 passed / 0 failed / 2 skipped (21.576 s), matching native-controls-enabled expectation. Cross-process death/reacquisition control now passes; exact original I/O cause remains unconfirmed. Standalone format output, local HEAD and individual test output not separately supplied. No schema changes; EF check not required. Deliberate mutations and production runtime qualification outstanding. Explicit merge authorization pending.

## V7d-4d-1 — exact independent read-only cleanup observation (owner tests green; merged)

- PR #283 explicitly merged at `5b2e877af50f0b599ad24413d7965943ceb22794`; owner Windows baseline 748 total / 746 passed / 0 failed / 2 skipped; authorized branch fast-forwarded and verified identical to main.
- Negative-first Host tests `19f5360`; 28 additional cases: exact read-only wire contract, 16 malformed/substituted response cases, terminal/orphan/lease preflight, distinct observer closure and pin changes, environment overrides, actual Windows exact named-job absence (even empty existing job blocks), and two opt-in harmless fixed Node transport controls. Owner Windows full-suite report for requested checkpoint `b1b3ec4`: 776 total / 774 passed / 0 failed / 2 skipped (28.264 s), matching Node-opt-in expectation. Both new native fixed controls passed by aggregate counts. Standalone formatting, build output, local HEAD, Node pins and individual test output not separately supplied. No schema changes. Actual legacy journal/Docker compatibility, deliberate mutation runs and runtime qualification outstanding. Explicit merge authorization pending.
- `NativeCleanupObservationRequest` serializes only `inspect-exact-cleanup` plus exact six-field legacy recovery identity; no supplied container ID, mutation operation, source or command. Strict 4096 UTF-8 byte response limit, exact eleven fields, duplicate/extra/missing keys rejected, schema/status/exact attempt-engine-policy/removed flag and three false authority flags, lowercase full container and journal digests. Legacy response archiveSha256 is archived-journal digest, NOT input source archive hash. Structural validation is not provenance or cleanup confirmation.
- `EfNativeCleanupRecovery` captures and revalidates exact interrupted obligation and permanent pending nonhistorical attempt in a lease-bound SQLite transaction; surviving admission/proposal must match exact persisted bindings and be terminal, orphaned project can recover without its deleted records. Ambiguous identity, prepared admission, active possible launch, missing or damaged fence, disposed/wrong lease block. No write, clear or confirmation transition.
- `NativeCleanupObservationPins` snapshots separate exact closure (frozen historical 43 files plus `native_cleanup_observation_bridge.mjs` and `native_exact_cleanup.mjs`), pinned Node/Docker, canonical binding. No active recovery bridge or arbitrary script selection. Existing historical closure unchanged. Verify before/after transport. `PilotPreviewEnvironment.BuildCleanup` sets the legacy CA_PILOT_DOCKER pins, restricts inherited env, rejects redirected LOCALAPPDATA, resolves OS folder. Existing preview environment stays unchanged.
- Existing transient Windows Job Object transport now uses private fixed read-only invocation factories for preview and cleanup observation only; same suspended creation, exact handle list, independent child membership, concurrent bounded pipes, termination/empty/absence checks. Cleanup 90-second deadline and 4096-byte stdout cap. Exact deterministic dispatch job absence independently queried before and after observation; only ERROR_FILE_NOT_FOUND is accepted (an empty existing job is insufficient). No active recovery/dispatch invocation.
- Internal/unregistered `NativeCleanupObservationCoordinator` requires Windows, same exclusive lease, exact terminal identity, existing owner-private nonredirected OS-local legacy journal root, pinned files, independent observation, recapture and job absence after external I/O. The actual pinned legacy JS checks full archived journal, exact identity, durable container ID, independent name/ID/label absence queries, engine stability and no active journal. Synthetic fixed Node tests exercise transport only; no actual Docker/journal/owner configuration compatibility or provenance qualification claimed. A separate confirmation transaction must repeat current identity/lease/pin/job checks before releasing any fence.
- No schema changes, no persistent cleanup confirmation, no active removal, no generated dispatch, no production registration or gate promotion. Existing global fence remains intact. Owner Windows full suite green as above; no EF check needed. Deliberate mutation runs outstanding.
- Next V7d-4d-2: durable immutable independent cleanup confirmation and exact transactional fence discharge (including terminal/orphaned identity and replay semantics), owner-local active cleanup recovery as a separately pinned operation followed by independent observation, then actual owner qualification. Evaluator/delivery/platform containment and V8 independent behavioral review still outstanding. Endpoint parity unchanged (85/124 full, six staged).

## V7d-4d-2a — durable independent cleanup confirmation (owner validation green; merged)

- PR #284 explicitly merged at `573684a319ef27cc36b4a77424633a6ef8bd00fe`; owner Windows baseline 776 total / 774 passed / 0 failed / 2 skipped (28.264 s); authorized branch fast-forwarded and verified identical to main.
- Nine additional Host cases (five facts and four tamper cases) exercise receipt/flag atomicity, post-project-deletion survival and permanent attempt exclusion, orphan confirmation, rollback, exact replay and changed pins/journal rejection, forged structural metadata/nonterminal refusal and damaged/missing receipt fence. Owner Windows full-suite report for requested checkpoint `0949d606`: 785 total / 783 passed / 0 failed / 2 skipped (39.106 s), matching Node-opt-in expectation. Owner subsequently confirmed all green and EF verdict: no changes have been made to the model since the last migration. Build succeeded. Exact local HEAD and per-test output not separately supplied. Explicit merge authorization pending. Synthetic metadata exercises persistence only, not provenance or live native cleanup.
- `NativeCleanupReceipt` stores immutable exact attempt/recovery identity, request digest, observer pin binding, full container and archived journal digests, exact response JSON and digest, timestamp, canonical receipt digest. Separate retained table references only the permanent dispatch obligation with restricted deletion. No project FK, no execution authority, no artifact verification.
- `PersistCleanupConfirmationAsync` requires the same live database-bound owner lease and transaction, revalidates terminal/orphaned identity and exact response, writes the receipt and clears the attempt pending marker together. Original obligation remains interrupted and retained (its CleanupConfirmed property stays false; authoritative confirmation is the separately verified receipt). Exact storage replay returns original receipt/time; changed evidence or observer binding conflicts. No production mutation/delete endpoint. Internal storage primitive is tested using synthetic metadata; it is not itself proof of provenance.
- The owner-local unregistered `NativeCleanupObservationCoordinator.ConfirmAsync` acquires the lease, captures exact terminal request, invokes the pinned independent observer, recaptures and rechecks private journal root, then commits through the wrapper that rechecks pins, dispatch job absence, lease and exact identity inside the transaction. This path accepts no caller-supplied observation; actual native compatibility remains unqualified. Already confirmed attempts are rejected by observation preflight; exact persistence replay does not rerun an observer.
- Global admission fence now requires each retained obligation to have an intact exact receipt and a nonhistorical cleared attempt marker. A missing/tampered receipt, pending marker, or inconsistent obligation remains fail-closed. Recovery inventory excludes only verified confirmed obligations. New attempt IDs may be reserved after clean fence; old IDs remain permanently excluded. Source-smoke fence unchanged.
- Additive migration `20261202202000_V7d4NativeCleanupReceipts` and target/snapshot manually authored without SDK. Owner Windows validation and EF pending-model check confirmed green as above. No production gate change, active removal, generated dispatch or runtime qualification.
- Next V7d-4d-2b: separately pinned exact active recovery bridge, terminal-only mutation under same owner lease, independent read-only observation afterward (never persist active recovery output as confirmation), then actual owner-local compatibility and negative qualification. Deliberate mutations, evaluator/delivery/platform containment and V8 review remain outstanding. Endpoint parity unchanged (85/124 full, six staged).

## V7d-4d-2b — exact active recovery followed by independent confirmation (owner tests green; merged)

- PR #285 explicitly merged at `3569ca1c72c167033cf83b94179a52d24e00e504`; owner Windows baseline 785 total / 783 passed / 0 failed / 2 skipped (39.106 s), build and EF pending-model consistency confirmed. Authorized branch fast-forwarded and verified identical to main.
- Twelve additional Host cases cover exact active request identity and separate job namespace, three active/independent identity-container-journal disagreement controls, immutable separate active bridge pin and shared observer closure validation, nonterminal/disposed lease preflight, pre-cancellation, existing recovery job refusal, four opt-in fixed native subprocess controls (success with independent agreement, disagreement, nonzero exit, overflow). Owner Windows full-suite report for requested checkpoint `ac4836d1`: 797 total / 795 passed / 0 failed / 2 skipped (32.875 s), matching Node-opt-in expectation. Owner also supplied complete `node --test tests/m4/test_m4_native_exact_cleanup.mjs` output: 28 passed / 0 failed / 0 skipped (440.7865 ms). Standalone formatting, build output, local HEAD and individual .NET test output not separately supplied. Actual live Docker/journal compatibility and deliberate mutations outstanding. Explicit merge authorization pending. Synthetic scripts are harmless and do not attest actual journal/Docker cleanup.
- `NativeActiveCleanupRequest` derives only the fixed `recover-exact-cleanup` operation from the exact six-field observation identity. No supplied command/container ID/source. Response is strictly validated against the same wire contract but returns a distinct `NativeActiveCleanupOutcome` containing identity, container and archived journal digests only, never a receipt or raw observation bytes. Independent observation must agree on all three.
- `NativeActiveCleanupPins` adds a separately owner-pinned fixed `native_active_recovery_bridge.mjs` to the same immutable read-only observer closure and binaries. No active bridge is accepted in the observer closure. Both sets verified before/after active operation and before independent confirmation. No changes to legacy JS or historical qualification closure.
- `NativePreviewJob` uses a private third fixed host-operation factory, bounded 4096-byte response / 90-second deadline, restricted cleanup environment, existing exact Windows membership/handle/pipe/termination checks. Active job name is deterministic `Local\\CodingAssistant-PilotRecovery-{attemptId}`, distinct from dispatch and transient observer jobs. Generic preview creation/query API still rejects recovery job names. Active recovery must revalidate terminal/orphan obligation under the live database lease before and after I/O, and require original dispatch and recovery job absence. Independent observation and confirmation also refuse an existing or inaccessible recovery job (even empty).
- Internal unregistered `RecoverAndConfirmAsync` holds one exclusive lease across exact terminal preflight, private existing OS-local legacy journal root validation, pinned active cleanup, recapture, separate pinned read-only observation, outcome agreement, recapture and confirmation transaction. It persists only independent observation evidence, never active output. Failed active operation, failed observation, mismatch, cancellation or ambiguous recovery leaves the fence pending. Legacy active adapter retains the recovery lock, rejects live/reused owner PID and uncertain create, verifies exact identity/engine/container ownership, does not resume generated work, archives only proven cleaned journal; no retry/takeover relaxation.
- No new schema change, production registration, API endpoint, generated dispatch, runtime promotion, or execution authority. Per-database lease and Windows Local job namespace limitations remain; real owner-local pinned journal/Docker compatibility and cross-installation/session safety must be separately qualified before any production use. Fixed transport tests exercise the lower-level internal boundary without touching the real journal root; full real coordinator compatibility remains unverified. Owner Windows full suite and existing JS exact cleanup negative controls green as above; no EF check needed. Deliberate mutation testing not yet run.
- Next: V7d-4e owner-local native cleanup compatibility/negative qualification and evaluator/result delivery/platform containment as specified in the remaining V7d roadmap. V8 independent behavioral review and execution promotion remain blocked; endpoint parity unchanged (85/124 full, six staged).

## V7 closeout — fixed scope, no further numbered sub-slices

PR #286 merged at `96e9eae384a118354b475b0343ac178232000d51`; owner baseline 797 .NET tests (795 pass, 0 fail, 2 skip) and 28/28 JavaScript exact-cleanup controls. Branch fast-forwarded and verified identical to main before this change.

**Owner direction (2026-12-02): stop multiplying V7 checkpoints.** V7d-4e is the consolidated qualification checkpoint. Subsequent work is one V7 integration/closeout backlog, not a new hierarchy of V7d-4e-* or V7x-* milestones. Fix concrete failures without expanding the approved scope. Report blockers explicitly; do not declare V7 complete merely because model-free tests pass.

### V7d-4e: owner-host compatibility

Run `v2/Test-OwnerQualification.ps1` from a clean owner Windows checkout. It selects the original ten receipts using `CODINGASSISTANT_TEST_PILOT_RECEIPTS`, explicit `-ReceiptNames`, or only unambiguous exact stage/status matches. Ambiguous/missing selection stops and lists candidate basenames; the historical inspector validates the full chain, not just stage/status. Existing active journal blocks. No live container creation/removal, network fallback, model or generated program is launched. Existing historical qualification remains private and unchanged.

The new opt-in `NativeOwnerQualificationTests` invokes the actual v2 historical inspector with pinned current binaries and closure; verifies 23 historical IDs; reads the exact historical working control's archived identity and exercises the actual pinned v2 Job Object read-only cleanup observer twice. Both observations must match the historically bound archived journal digest. The in-memory reflection fixture is test-only because historical IDs are permanently excluded from product admission; no possible-launch record, production DB, receipt or authority is created. It does not test actual interrupted active removal or full generated dispatch. Test-only pin capture is not production enrollment.

Owner Windows report for requested checkpoint `76d36d2e`: **798 .NET tests / 796 passed / 0 failed / 2 skipped (33.574 s)** and `V7_OWNER_READ_ONLY_COMPATIBILITY_PASS`. Counts match full opt-in expectation. The script's success marker follows checked JavaScript controls, format, build, full .NET test suite and final active-journal absence check; individual command output and local HEAD not separately supplied. Automatic receipt discovery was ambiguous; explicit ordered selection resolved it without changing code or historical evidence. No new active removal, generated dispatch, production enrollment, runtime promotion or delivery qualification established. Explicit merge authorization pending. Ordinary native-controls-only run: 798 total / 795 passed / 3 skipped. The runner reports `V7_OWNER_READ_ONLY_COMPATIBILITY_PASS` only after successful regression/build/format and opt-in read-only compatibility; no SDK or Windows/Docker available here, so the recorded owner report is not an independently rerun result.

### Finite V7 integration/closeout acceptance

Recounted directly from PARITY.md: V0–V6 75/75; V7 10/19 complete, 6 staged, 3 not started; V8 0/30. Overall 85/124 complete, 6 staged, 33 not started. Nine V7 rows remain:

| Existing scope | Exit deliverable |
|---|---|
| M1 execution plan GET/POST, authorization, start, cancel | Complete adapter/lifecycle integration with exact authorization and closed defaults (five staged rows). |
| M1 recovery and result | Complete the missing recovery and honest result readback routes. |
| Source smoke | Complete the staged runtime adapter and independent evidence path. |
| Delivery evidence | Complete the missing evidence readback with honest unverified/blocked status and explicit dependency on V8 behavioral review. |

Finish the necessary existing evaluator/dispatch/result integration and owner-local configuration, not speculative new infrastructure. Close the remaining adversarial and deliberate mutation checks already recorded in V7_NEGATIVE_TESTS.md. Qualify the actual Windows host containment and lifecycle, including single-owner/cross-installation/session constraints, against canonical EXECUTION_PROMOTION_REQUIREMENTS.md. No live generated execution or promotion without the existing separate exact owner authorization and real V8-reviewed contract; cross-session and cross-installation safety are not established. If a dependency cannot be completed within V7 because V8 supplies it, report the exact blocked route/gate to the owner rather than silently moving or marking it complete. Production execution remains closed. V7 closeout is accepted on verified deliverables and explicit disposition of blockers, not test count.

V8 is still blocked: verified #238–#243 all open and unmerged. Resolve those existing PRs by merge or explicit close with owner approval; then port the 30 V8 routes and their behavioral review/repair/collaboration semantics. V9 frontend, V10 cutover (explicit owner approval) remain unchanged. v1 is still the product. No new roadmap scope introduced.

## V7 integration and closeout — route integration (owner tests green; merged)

- PR #287 merged by explicit authorization at `cc10b41a2f9f9f31a7a96d6f8df0fd6e9c0625bf`; working branch synchronized and verified identical. Owner baseline 798 / 796 passed / 0 failed / 2 skipped and V7_OWNER_READ_ONLY_COMPATIBILITY_PASS.
- Implemented missing owner-authenticated M1 result and recovery routes, with exact persisted executable plan validation before result readback, explicit unavailable/null result, and durable startup recovery of Starting/Running/Cancelling states into RecoveryBlocked with atomic monotonic event append and no replay. Recovery request rejects non-recovery states and returns unavailable for blocked states until the distinct Linux M1 cleanup adapter is qualified. Windows pilot cleanup does not certify Linux M1 reconciliation. No new runtime registration or launch.
- Implemented project-scoped delivery-evidence readback in a single SQLite transaction: current approved plan, latest source, lineage validation, work status, source hashes, architecture, verification strategy, risks, artifact metadata and bounded smoke history. Pending cleanup is queried independently of the history limit. All acceptance/verification/execution flags stay false, with explicit independent review, qualified verification and product acceptance blockers. V8 review/repair/findings/model-use and accepted result integration remain incomplete, so the route is staged rather than fully ported.
- Eight new Host cases cover M1 plan-bound result readback and owner auth, three stranded active states and idempotent recovery, delivery owner/project boundaries, actual current source projection, invalidated lineage and smoke evidence without promotion. Owner Windows full-suite rerun for requested corrected checkpoint `71736518`: 806 total / 803 passed / 0 failed / 3 skipped (31.705 s), matching the ordinary Node-controls-enabled expectation (includes opt-in actual historical compatibility skip). Initial six Host failures traced to the missing exact recovery event/state pair; corrected in `ac0d9ad` and negative assertions strengthened in `288abb4`. Exact local HEAD and standalone format/build output not separately supplied. Explicit merge authorization pending. With explicit owner qualification: 806 / 804 passed / 0 failed / 2 skipped. No SDK or Windows runtime here; owner full-suite rerun green as above; standalone formatting/build output not separately supplied. No schema changes.
- PARITY now maps all 19 V7 routes: 10 fully ported/replaced, 9 staged, 0 missing. Overall 85 full / 9 staged / 30 not started (all V8). This is route coverage progress, NOT completed execution parity. Nine V7 rows remain to complete. No new milestone numbering.
- Remaining existing blockers: separate M1 Linux fixed-fixture preview/start/cancel/recover/result adapter and qualification (Windows is not equivalent); source-smoke runtime and durable cleanup; native generated dispatch/evaluator/result and delivery integration, actual independent V8 review; existing adversarial/mutation/containment requirements. #238–#243 still open. Resolve their disposition and exact V8 dependency rather than claiming completion from closed routes. No generated execution, promotion or cutover authorized.

## V7/V8 dependency disposition — owner approved and executed

PR #288 merged at `ae8882503c6a85311c1a7135a3d1686227f42658` by explicit owner authorization; working branch synchronized. 806 total / 803 passed / 0 failed / 3 skipped. See [V7/V8 dependency decision](V7_V8_DEPENDENCY_DECISION.md) for verified exact old PR heads, ancestry, preserved qualification evidence, direct v2 port requirements and the nine staged V7 route dependencies. Proposed: close #238–#243 without merging v1 code or deleting their branches, then begin V8 while V7 integration remains open. Owner approved; #289 merged and #238–#243 closed unmerged with all branch refs verified intact. No parity promotion, execution permission or cutover. No additional numbered V7 slices.

Owner decision executed 2026-12-02: #289 merged at `0d5dbfd1551dbcbe4e95c411cbaee7a24b5a6ba9`; all six stabilization PRs closed unmerged with pinned refs preserved. V8 implementation begins with actual independent Lead review parsing/invocation in existing MAF pipeline, 12 new model-free tests; owner full-suite report for requested checkpoint `4d75ee15`: 818 / 815 passed / 0 failed / 3 skipped (33.250 s), matching native Node-controls expectation; standalone format/build output and exact local HEAD not separately supplied; explicit merge authorization pending. No durable review job/API, QA, optional Atlas tool port, behavioral receipt, fixed roster enforcement, or endpoint parity promotion yet. V7 remains 10/19 complete, 9 staged; V8 0/30 fully ported; no execution or cutover. See `v2/docs/V7_V8_DEPENDENCY_DECISION.md` for the exact continuation contract.

## V8 — Lead review workflow integration (owner validation green; merged)

PR #290 merged by explicit authorization at `2c68ff36752f8833e93b4785fc0c123d656fdd75`; working branch fast-forwarded and verified identical. Owner baseline 818 / 815 passed / 0 failed / 3 skipped (33.250 s).

- Four authenticated Lead review routes now mapped: POST /api/projects/{projectId}/lead-reviews, GET /latest, GET /{reviewId}, POST /{reviewId}/cancel. The start request names the exact current source run and source digest; no model choice, findings, status or execution grant from HTTP. Admission requires current plan/specification/architecture, latest reviewable saved source with proven lineage and exact configured installed local model digest.
- LeadReviewRun and its Job are created in one SQLite transaction with activity receipts, unique active review per project and FK ownership. Existing JobRunner signals the committed job; duplicate claims are prevented. No separate scheduler. A lost signal or crash leaves durable interrupted work on restart; no automatic replay. Cancellation records terminal review state before signalling job cancellation. Model calls occur outside transactions, source and cancellation are recaptured before each file and on corrective retry, and all file reports are committed together only after rechecking the exact current binding.
- AgentInvoker brackets Lead inference with model digest observation and response SHA; acceptance requires a unique exact role/project/reference/source/model/digest/response lease per file. Reports are revalidated against exact saved files, bounded, hashed and stored privately; historical readback does not imply current authority and rechecks lineage and lease evidence. All review results are static and verified/ExecutionEnabled remain false. No model/source writes, evaluator grant or delivery promotion. New Lead default qwen3.5:9b, taken from host configuration; test host explicitly selects fake installed 30B fixture. Full fixed-roster enforcement across other roles and project settings remains pending.
- Migration `20261202210000_V8LeadReviews` is additive, with manually authored EF snapshot/designer following previous migration conventions. Owner format/build/full tests and EF no-pending-model-changes validation required. Eight new Host cases cover actual scripted job/inference path and report readback, current exact source/lease bindings, owner/project access, duplicate admission and durable cancellation, restart interruption, stale lineage, missing lease rejection, multi-file coverage and invalid model responses. Owner Windows full suite for corrected checkpoint `c72e390b`: 826 total / 823 passed / 0 failed / 3 skipped (36.470 s). EF pending-model-changes check: `No changes have been made to the model since the last migration.` Initial aborted run corrected three test defects (activity count, cascade fixture, waiting on resumable Interrupted state); formatting corrected separately. No production logic or schema changes in those corrections. Explicit merge authorization pending.
- PARITY: V7 unchanged 10 complete/9 staged; V8 four routes staged/26 not started. Overall 85 full/13 staged/26 not started. Not yet complete: optional bounded read-only Atlas consultation, durable incremental/partial report readback (this implementation deliberately commits complete review atomically), active cancellation race qualification, review-to-findings/collaboration integration, QA and independent behavioral-contract review. Finish these as part of existing V8 workflow, no new numbered sub-milestones. No V7 execution gate change or v1 cutover.

## V8 — QA Engineer integration (owner validation green; merged)

PR #291 was already merged at `ee81b5e872eb7d34b7883c3bfb3cf911942a8b54` when the authorized merge was attempted; exact validated contents and identical main/working branch verified. Baseline owner report: 826 total / 823 passed / 0 failed / 3 skipped (36.470 s); EF no pending model changes.

- Four QA routes mapped: POST /api/projects/{projectId}/qa-reviews, GET /latest, GET /{reviewId}, POST /{reviewId}/cancel. They reuse the Lead review admission, source-bound job runner, transaction, report bounds, activity and startup recovery. Existing table/entity names retained deliberately; durable job kind discriminates roles, with separate QA binding namespace and per-file inference references. Existing Lead binding and report JSON hashes remain unchanged. One active review across both roles per project is a conservative scheduling decision; no concurrent Lead/QA review of that project yet. Role-scoped reads, completion and cancellation cannot act on the other role's review.
- QA uses owner-local `Models.Qa` (default qwen3.6:35b-a3b), no request override, no automatic pull/cloud fallback. Test host explicitly selects installed small:3b fixture. Existing model selection endpoints and remaining fixed roster enforcement are not yet reconciled.
- Independent QA static assessment accepts exact plan criterion IDs/text, bounded manual checks, grounded primary excerpts, and positive/cross-file indicators from complete bounded host-admitted companion web files only. Blocking hypotheses without literal primary evidence rejected; uncertain omissions belong in manual checks (stricter than legacy optional excerpt). Malformed/ungrounded optional evidence rejected for bounded retry rather than silently dropped. No actual testing. Current coverage projects exact criterion identities, reports concerns and indicators independently, and always RequiresTesting. Stale historical reports remain visible without current coverage/authority. QA cannot grant verification, delivery or execution.
- 11 new model-free Agents cases and five Host workflow cases. Owner Windows full-suite report for requested checkpoint `805627b8`: 842 total / 839 passed / 0 failed / 3 skipped (33.009 s), matching ordinary Node-opt-in expectation. EF build succeeded; `No changes have been made to the model since the last migration.` Standalone format/build output and exact local HEAD not separately supplied. No migration or EF mapping change; no live model run performed. Explicit merge authorization pending.
- PARITY: 85 full / 17 staged / 22 not started. V7 unchanged 10 complete / 9 staged; V8 eight routes staged / 22 not started. Remaining review parity includes incremental reports, Atlas, QA skill scope, legacy engineer-inspection handoff, exact finding grouping/linkage, active cancellation races and collaboration/recheck integration. Next integrate engineering findings and existing V8 repair/collaboration routes; avoid another numbered milestone series. V7 remains open; execution and cutover remain disabled.

## V8 — Engineering findings and repair proposal workflow (owner validation green; merged)

PR #292 owner-authorized merge verified at `f0fb44f3e4c1c280e4867dd155c2d148232e5678`; working branch fast-forwarded and verified identical. Owner baseline: 842 total / 839 passed / 0 failed / 3 skipped (33.009 s), EF build succeeded and no pending model changes.

- Five authenticated project-scoped routes implemented: GET engineering-issues (latest or explicit runId), POST repair-proposals, GET repair-proposals/latest, GET and POST repair-proposals/{proposalId}/triage. Read-through projection groups exact repeated findings within one run/source/plan and origin, retains each original review/path/index and lease/response identity, distinguishes current proof and latest review, and never closes a finding on a newer clean review or classification. Historical source snapshots and stale findings remain visible; missing source lineage or review receipt invalidates current authority. Bounded history fails closed above 200 review records per role and 200 proposals per run, rather than silently omitting unresolved findings.
- One immutable proposal per exact latest completed Lead or QA review, with source, lineage, plan, specification, architecture, model/digest, review binding, report hash and exact findings. Current proof is recaptured in one transaction. Replay of identical current proposal returns original ID; conflicting content fails. Durable append-only owner classifications use exact proposal hash, expected revision and original case-sensitive path/index. Exact repeated classification is idempotent; contradictory replay and stale source/review are refused. A proposal is not an instruction to the Software Engineer. Classification choices match v1; ungrounded hypotheses may not become implementation defects. Advisory paths derive only from classified implementation defects after all findings are classified. No agent or HTTP caller may widen write scope through triage.
- Design: reuse the existing independent review ledger and its exact inference proof; no copied mutable engineering issue table. One new repair_proposals table with FKs to project, review, run, unique review identity and revision concurrency token. Migration `20261202230000_V8RepairProposals`, snapshot/designer manually authored using existing EF conventions; owner EF consistency check required. Existing project cascade fixture now seeds the new table. Activity catalog count updated.
- Eight new model-free Host cases exercise grouped repeated and distinct role findings, exact durable Lead/QA proposal/triage, no source-write authorization, owner/project/role/hash/path/index/revision guards, superseding clean review, lost receipt, complete triage and ungrounded hypothesis, historical run retention. Owner Windows suite reported 850 total / 847 passed / 0 failed / 3 skipped (30.064 s); EF build succeeded and no pending model changes using Infrastructure as startup project. Standalone formatting/build and exact local HEAD not separately supplied. No live model run performed. PR #293 merged by explicit owner authorization at `9cc3f09d0efe96163d5ce20c2ead39e3a55f3c64`.
- Deliberate boundaries: this is the owner triage workflow, not yet a delegated Technical Lead model classification, actual scoped source repair cycle, independent recheck, root cause recovery or collaboration. Candidate paths are advisory and are not a write grant. Next implement actual owner-approved scoped repair cycle using existing engineering source inheritance/write provenance, job runner and independent rechecks, then collaborative control plane. Do not pretend the five staged routes constitute full behavioral parity.
- PARITY: 85 full / 22 staged / 17 not started. V7 remains 10 complete / 9 staged; V8 13 routes staged / 17 not started. No new numbered sub-milestones, runtime execution enablement, product acceptance or v1 cutover.

### Scoped repair guard — first implementation checkpoint

Negative-first tests `032a011f`, pure guard `e16d5c36`: exact existing case-sensitive path scope, source fingerprint and content integrity, no new paths, no no-op replacements, existing change-set validation and total source bound. Six model-free cases; expected 856 total / 853 passed / 0 failed / 3 skipped. This is a pure guard only, not yet wired into persistence, source inheritance or repair admission. No route or schema changes. Next wire durable owner approval and exact lineage/lease-bound repair admission and save through existing engineering pipeline; independent rechecks remain required. No execution promotion. Owner local format/build/test required.

Owner Windows validation of PR #294: 856 total / 853 passed / 0 failed / 3 skipped (32.843 s). Merged with explicit authorization at `29ab2360dfaa8f9daebed3a1acde0cceb4b524ce`. Standalone format/build and exact local HEAD not separately supplied. No schema change. Continue durable repair admission and inheritance.

## V8 — durable owner-authorized scoped repair source generation (owner-authorized merge; merged as PR #295 at 848fce5; negatives PR #296 at 07c9b8b)

Implemented the first integrated repair vertical slice on `claude/eloquent-euler-98hff6`, building on the merged scoped-repair guard (PR #294) and the unmerged domain primitives. Scope is source generation only: the repair produces unverified, scoped source; nothing executes and no finding is closed.

- **Admission** (`POST /api/projects/{projectId}/repair-cycles`): requires `ownerAuthorized: true`, the exact proposal and snapshot hash, and an exact subset (1–3) of the proposal's classified implementation-defect paths. Candidate paths alone grant nothing. Every finding must be classified first. The proposal must belong to the latest run, which must be idle. The reviewed parent is verified through a pinned path that does not require the parent to remain latest. The repair child run, its inheritance receipt, the durable job and the activity are created in one transaction. The job payload binding (proposal, triage, review evidence, parent source and lineage, plan/specification/architecture, paths, model and digest) is canonically hashed into the job's binding SHA-256. An exact replay of the current cycle returns it; it creates nothing new. A second active run is refused.
- **Job** (`engineering.repair`, `RepairCycleHandler`): recaptures authority before inference (payload digest, job state, latest child, plan approval, inheritance, parent lineage, triage revision and pinned review evidence) and re-checks the model digest before and after the model call. Inference runs outside any transaction through the existing Software Engineer MAF/Ollama pipeline (`SoftwareRepairAgent`, same model, same `AgentPurpose.SoftwareEngineer`). Output is accepted only when `ScopedRepair` agrees; the host re-applies the same check.
- **Save**: one transaction re-reads the child and requires the exact accepted lease for the repair reference (`engineering:{child}:repair:{proposalId}`), model, digest, parent source and response hash. It writes provenance, the source-write receipt and the Code Atlas ledger entry. Original file work-item attribution is preserved and unrelated files and the parent are untouched.
- **Failure and interruption**: a failed repair's child is `RepairFailed`; an owner cancel or restart leaves `RepairInterrupted`. Neither is reviewable, resumable or a successful revision. Cancel records the owner stop before signalling the job. Restart interruption does not replay model work.
- **Readback**: `GET /api/projects/{projectId}/repair-cycles/latest`, `GET …/repair-cycles/{cycleId}`, `POST …/repair-cycles/{cycleId}/cancel`. Views report `verified: false`, `executionEnabled: false`, `findingsState: "Open"`. `sourceWriteAuthorized` is true only while the repair is in flight.
- **Schema**: none. Reuses `engineering_runs`, `jobs`, inheritance, source-write, provenance and lease tables. `dotnet ef migrations has-pending-model-changes` reports no changes.

Changed shared behaviour, each covered by domain or host tests: `HasReviewableSource` excludes stopped repair phases; `Finish`/`Interrupt` record repair-specific phases; `Resume` refuses repair children; the verification reader refuses stopped repair children and requires a generated repair with at least one exact write; `CurrentAsync` gains an opt-in `pinnedParent` that relaxes only the latest-run requirement.

Local validation observed on this machine (Windows, branch `claude/eloquent-euler-98hff6`, uncommitted at the time of writing):

- Baseline before changes (commit `6180f7f`): 859 total, 846 passed, 0 failed, 13 skipped.
- Red first: four new host tests failed with NotFound before the endpoint existed; domain tests failed to compile against the new contract.
- Domain `RepairInheritanceTests`: 6 passed (including new negatives: wrong model or source lease, out-of-scope or unchanged replacement, failed and interrupted children not reviewable or resumable).
- Host `RepairCycleWorkflowTests`: 4 passed (admission refusals, positive generation with immutable parent and exact provenance, out-of-scope output failing safely, exact replay and stale-parent refusal).
- Full suite: 866 total, 853 passed, 0 failed, 13 skipped (29.065 s). The 13 skips are the existing owner-local native qualification tests that need an explicit Node path.
- `dotnet format --verify-no-changes`: exit 0. `dotnet build`: succeeded with warnings treated as errors.
- EF: `No changes have been made to the model since the last migration.`

Not yet implemented or verified (explicit gaps, not claimed):

- Independent Lead/QA rechecks of the original findings against the repair child. Findings remain Open.
- Follow-up (validated locally): host negatives now cover cancel-before-late-save, restart interruption without replay, cross-project refusal and a tampered binding. They pass against the existing behaviour; the scripted Software Engineer gained a gate so an answer can be held in flight. Full suite: 870 total, 857 passed, 0 failed, 13 skipped; format exit 0.
- A host-level assertion of the Code Atlas ledger entry for a repair save.
- Retry after a failed or cancelled repair from the same proposal is refused (`STALE_SOURCE_RUN`) because the failed child is now the latest run. A retry flow needs an owner-visible decision and is deliberately not implemented here.
- `GET …/engineering-runs/{runId}/repair-progress`, the cycle list, and `…/resume-collaboration` remain not started. Delegated Technical Lead classification, adaptive planning, collaboration, root-cause investigation, convergence and live-model qualification remain not started.

Endpoint parity after this slice: 85 fully ported; 26 staged; 13 not started (from 22 staged and 17 not started). V7 is unchanged (10 complete, 9 staged). V8 staged routes: 17; not started: 13. Execution, verification and cutover remain closed.

## V8 — independent repair recheck (local validation green; `037e4c8` is on `main`)

- Route: `POST /api/projects/{projectId}/repair-cycles/{cycleId}/recheck` (owner-authorized; succeeded repairs only).
- Deterministic gate first (`RepairRecheckGate`): OutOfScope, ExcerptPresent, Missing, Passed. A cited excerpt still present is NotAddressed without a model call.
- Passed findings go to the origin's role (Lead or QA) and must receive one verdict each: Addressed, NotAddressed or UnableToDetermine.
- Verdicts are returned, not persisted. Every finding stays Open; the engineering-issues readback is unchanged by a recheck.
- Deliberate deviation from the approved design: synchronous, not a durable job. Durable job, persistence and owner disposition are the next slice.
- Validation: domain gate 4/4; recheck host 3/3; full v2 suite 877 total, 864 passed, 0 failed, 13 skipped; format exit 0.

## AET-4 — owner disposition of static issues (local validation green; merged to `main`)

- Route: `POST /api/projects/{projectId}/engineering-issues/{issueId}/disposition` (owner-authorized flag in the body; see the decision record for its limits). Refusals: 400 `INVALID_INPUT`, 404 `NOT_FOUND`, 409 `STALE_REVISION`, with no write.
- Eligible: Lead Software Engineer findings in `Architecture` or `Maintainability`. Originally `Minor` or `Advisory` only; widened to any severity by owner decision on 2026-12-03 (`f61b12e`, see the AET-6 section below). Correctness, security, performance, testability and QA acceptance findings stay Open.
- Append-only ledger `issue_dispositions` (migration `V8IssueDispositions`). `EngineeringIssue.State` is derived from it; nothing else (recheck, repair, zero findings) closes an issue.
- Decision record: `v2/docs/AET4_OWNER_DISPOSITION_DECISION.md`. Plan: `docs/milestones/aet/AET_4_DISPOSITION_PLAN.md`.
- Validation: domain policy 15 cases and state 11; application service 9; persistence 6; host endpoint 5. Full Domain, Application, Infrastructure, Architecture and Host suites green at the last green step; EF reports no pending model changes.
- Not done: owner identity check, refusal reasons in responses, lookup across earlier runs, reopen route, recheck non-interaction host test, owner-host run.

## AET-6 scenarios 7 and 9 — work plan, repair recovery, Scenario 2 severity (merged to `main` as PR #300 at `7eac7d5`)

Twenty-six commits ahead of `main`, plus the pre-merge review fixes below. Merged by owner authorization after the owner's local verification; this closes V2 completion plan step 1. Step 2 (close V7) is active.

- **Scenario 7, operational work plan.** `WorkPlanGraph` (revisioned; mandatory dependencies fixed; at most seven dependencies per package), strict `TechnicalLeadReorganization` parsing, `WorkPlanService` under a current `ScheduleWork` delegation with exact plan and source binding. Routes: `GET /api/projects/{projectId}/work-plan` and `POST /api/projects/{projectId}/work-plan/proposals`. The proposal route calls the Technical Lead; a malformed reply is retried and then refused as `MODEL_OUTPUT_REJECTED`.
- **Scenario 9, repair recovery.** Deterministic `RepairProgress` and `RepairRecovery` rules (continue, change strategy once, escalate; budget eight cycles). `RepairRecoveryService` runs after a completed recheck or Lead review; a strategy change starts the repaired child run's Lead review and then its proposal, and classification and admission stay with the owner. Readback: `GET /api/projects/{projectId}/repair-proposals/{proposalId}/recovery`. Engineering runs record their repair `strategy` (`Primary` or `Alternate`).
- **Scenario 2.** Owner disposition of Lead findings at any severity, found from the run they came from even after a newer run is current.
- **Schema.** `work_plan_revisions` (key: project, approved plan hash, revision) and `engineering_runs.strategy`. Migrations `V8WorkPlanRevisions` and `V8RunStrategy`; EF reports no pending model changes.
- **Pre-merge review fixes (2026-12-03).**
  1. The work plan is bound to the current approved plan. A plan that is only proposed is refused with `INVALID_STATE`; a newly approved plan starts a fresh graph at revision 0; an append under a superseded plan is refused with `STALE_IMPLEMENTATION_PLAN`.
  2. The caller-supplied `POST …/work-plan/reorganizations` route is removed (owner decision). Reply text reaches `WorkPlanService` only from the Technical Lead call. `WorkPlanRevised` records actor `TechnicalLead`, origin `AgentProposal`, the model, the plan hash and the revision.
  3. Proposals run on the project's installed Technical Lead model (`RoleModelService.InstalledAsync`, now shared with planning), resolved in the endpoint so `WorkPlanService` keeps no model dependency. An uninstalled choice is refused with `MODEL_NOT_INSTALLED` and nothing is written.
  4. The unmerged migrations `V9WorkPlanRevisions` and `V10RunStrategy` were replaced by `V8WorkPlanRevisions` and `V8RunStrategy`, because V9 and V10 name the frontend and cutover slices.
- **Known gaps, carried to V2 completion step 3.** Repair progress counts `UnableToDetermine` as resolved and does not see new findings from the child run's review, so the "new grounded blocking concern" rule cannot fire outside the domain tests; a failed or interrupted cycle never gets a recheck and is reported as in flight indefinitely; `NarrowScope` paths are not checked with `SourceRules.IsSafePath`; a non-domain exception during recovery fails a review or recheck job whose result is already saved. The work-plan proposal records no inference lease, as planning does not. Scenario 9 is recorded MF-partial.
- **Validation (local Windows, before commit).** Full solution: 1026 total / 1013 passed / 0 failed / 13 skipped (the skips are the opt-in native qualification tests). `dotnet format --verify-no-changes` exit 0, after fixing import order in four test files (two of them, `EngineeringEndpointTests` and `RepairRecoveryWorkflowTests`, already failed the check on this branch). `dotnet build` succeeded with 0 warnings. EF: no pending model changes. The two moved Technical Lead model tests fail when the endpoint is mutated back to the Interview default. Owner-host rerun still required.
- **Parity.** Unchanged: 85 full / 26 staged / 13 not started. The new routes are v2 additions with no v1 row.

## V2 completion step 2 — V7 closeout disposition (pending owner authorization)

Closes V2 completion plan step 2 against a disposition artifact rather than a new slice, per
owner direction recorded in the "V7 closeout — fixed scope, no further numbered sub-slices"
section above: V7 closeout is accepted on verified deliverables and explicit disposition of
blockers, not test count, and dependencies V7 cannot complete are reported to the owner by
exact route rather than silently relabelled.

- **Artifact:** [V7_CLOSEOUT_DISPOSITION.md](V7_CLOSEOUT_DISPOSITION.md). Walks each of the
  nine staged V7 rows, names the single blocker per row (ExecPromo per
  [EXECUTION_PROMOTION_REQUIREMENTS.md](../../docs/EXECUTION_PROMOTION_REQUIREMENTS.md) or
  V8Review), and assigns one disposition.
- **Six Honest-closed rows** (both execution-plan endpoints, execution-authorization,
  execution-cancel, execution-recover, result): code is complete; the fail-closed response
  is the specified behaviour; blocker is execution promotion, not a V7 gap. Reclassified in
  [PARITY.md](PARITY.md) to `Ported (honest unavailable; <named blocker>)`.
- **Two execution-promotion rows** (`POST /runs/{runId}/start`, `POST source-smoke`) and
  **one V8 row** (`GET /delivery-evidence`) remain `Staged` with the named blocker in the
  notes column. No reclassification.
- **Code change:** none in this step. The Linux M1.12 preview adapter landed separately
  under `27e5600e` and is referenced in the honest-closed dispositions; the start throw
  stays. No `executionEnabled` flag is flipped anywhere.
- **Parity after step 2:** 91 Ported/Replaced, 3 Staged, 30 Not started (all V8) = 124. The
  AET-6 Scenario 9 MF-partial note and the V2 completion step 3 known-gaps list above are
  unchanged.
- **Validation required before merge:** `dotnet format --verify-no-changes`, full owner-host
  Windows suite (expected totals unchanged by documentation-only change), and
  `dotnet ef migrations has-pending-model-changes` reports no pending changes.
- **V2 completion plan:** step 2 closes on this artifact once owner-host validation and
  explicit merge authorization land. Step 3 (carried AET-6 gaps and V8 continuation) remains
  active and unchanged.


## V8 autonomous workflow continuation — initial recovery and route audit (2026-12-06)

Base main e6eaebbd4a89ee520a22adaa9c36f148b85012cf (#310), verified merge tree identical to accepted PR head. Branch feature/v8-autonomous-workflow. All 30 legacy V8 endpoints reconciled against current registered groups: 17 direct, 6 partial related replacements, 7 absent; no behavioral acceptance reclassification. See PARITY.md. Existing engineering messages/delegation/work plan are building blocks, not full collaboration lifecycle. Preserve exact source, task, authority, cancellation and provenance boundaries. No production activation or AO4, no generated execution, no new milestone.

First implementation fixes the three carried repair-recovery accounting defects in one coherent change: exact passing Addressed rechecks remove only matching grounded blocking concerns; UnableToDetermine/NotChecked/NotAddressed remain unresolved. Stable evidence keys distinguish concerns on the same file, and latest exact-source Lead/QA reviews contribute grounded blocking concerns, not new write authority. Validate cycle/recheck hashes, proposal identity and recheck verdict identity before trusting progress. Failed/interrupted/cancelled cycle or unsuccessful recheck without committed verdicts reports NoProgress and an explicit escalation/stop state; no automatic retry or new source authorization. Retain committed recheck evidence even while completion callback runs; existing #307 post-commit non-domain exception isolation remains. A successful cycle without recheck is awaiting independent evidence, not closed. Readback adds cycleInFlight and stopped metadata; stop escalation is readback/decision evidence, not a new autonomous dispatch loop. No schema/dependency change.

Added host regressions for uncertain verdict, same-path new concern, failed recheck and stopped repairs (failed/cancelled/restart interruption), retaining productive four-cycle and repeat-no-progress tests. Remote source inspection only; Windows format/build/full model-free backend and EF validation required. No model runs. Remaining V8 deliverables: durable cross-role communications and delegated collaboration admission/stop/resume; classification/root-cause/adaptive plan; complete convergence and authorization-wide budget enforcement (including failure/cancellation and child QA lifecycle), exact multi-file recheck identity review, scoped run progress and cycle inventory; truthful delivery/Atlas evidence and behavioral route acceptance. Verify #306 and #307 guards rather than reimplement them. Review order is existing V8 scope, not extra milestones. No PR merge without new explicit authorization.


### V8 recovery validation correction

Owner full suite at f79016a0 reported 1243 total, 1213 passed, 3 failed, 27 skipped (format and build passed; EF stage not reached). Focused VerificationScopeTests reproduced the same three HTTP 409 failures in alternate-cycle admission readback, repeated no-progress escalation, and productive four-cycle progression. New uncertain-verdict, new same-path concern and failed recheck tests passed, as did failed/cancelled/interrupted repair tests. Source inspection identifies the historical child-review path: CurrentAsync called without captured source invokes CaptureAsync, which rejects non-latest runs before pinnedParent can apply. Commit c0bef5d0 explicitly captures the historical child's exact source and ancestry via EfEngineeringVerificationReader, then supplies it to the existing pinned-parent CurrentAsync contract. No global latest-source guard is relaxed; project/run identity, review binding, lineage, fingerprint and accepted lease checks retained. Recovery readback test helper now includes HTTP error body on assertion failure. Windows regression and EF consistency remain required. No inference or production activation.


### V8 recovery regression accepted on owner host

Owner reported `V8_RECOVERY_REGRESSION_PASS` for requested exact checkpoint `f4989c5ef87553a1ede1ed53ac0431ac133338c2`, remote head verified before recording. The supplied guarded command requires clean Observatory worktree, expected branch/commit, format, build, complete backend suite and EF pending-model check all successful. Individual final counts/timings not supplied; do not reuse earlier failed-run counts as final results. No actual-model runs required. Initial recovery regression batch is qualified, PR #311 still requires separate explicit merge authorization. Further collaboration work may proceed on a separate descendant branch without changing the validated implementation under review. V8 overall remains open; preserve execution and authorization gates.


### V8 durable collaboration continuation — communication admission contracts

Branch `feature/v8-collaboration` descends from owner-host qualified PR #311 evidence-only head dff557056bd6dab6437e20dbd8be74928a9e37e7. PR #311 is ready, not merged; separate explicit merge authorization remains required. Initial communication admission implementation at 3d42d9ce3e448051b3800b1bb18564389dc673fd and 7e377bd883a5c2f752b215e765c22c289eb06dd6 ports the v1 role/kind allowlist, host-owned context versus untrusted draft, exact current source and delegation checks, exact replay, same-conversation reply bounds (64 messages, depth 8), and reference shape validation for evidence-bound challenges. Domain tests cover invalid roles/kinds, fabricated completion/assignment/verification receipts, revoked/stale/cross-project context, exact replay, summary and reply limits. Application port specifies atomic assignment/invocation/evidence validation and metadata-only activity with the message append. No runtime publisher, EF table, migration, HTTP route, actual collaboration lifecycle or delegated source-write authority has been added. The port is not registered; no model invocation or behavior activation. Next complete durable SQLite persistence, assignment/accepted-invocation/issue/architecture binding and read-only cursor endpoints, then collaboration admission/cancellation/resume using existing job and delegation gates. Migrations must be generated with dotnet ef and reviewed, not invented by hand; Windows owner-host compilation and tests required. Keep validation consolidated with substantive implementation where practical. No new milestone or parity reclassification.


### V8 collaboration persistence and session lifecycle (2026-12-06)

PR #311 explicitly authorized and merged into main at fc2e8a40c0002596fe0d547fa1711d1b291c7cb7. Verified merge tree identical to validated evidence-only PR head. Active branch feature/v8-collaboration. Implementation commits 0f8c408e, bbe986a2, a594dc79 and 850f8eb2 add exact-source/lineage and approved-policy-bound coordination sessions, one active session per project, exact confirmation/idempotency, monotonic session revisions, stop without requiring current authority, startup interruption and explicit resume only against the same current binding. Policy digest recomputed from persisted immutable operation names before trusting collaboration authorization. AwaitingDecision is a durable checkpoint, not a running job; view has DispatchEnabled=false, RepairAuthorized=false, ExecutionEnabled=false, Verified=false.

Agent communications are stored as bounded product conversation proposals (not Observatory protected captures or activity content). Internal-only publisher requires an exact current session epoch, source/plan/policy, durable task assignment, role capability, accepted local inference lease tied to the canonical invocation reference and hash of the raw structured reply, exact evidence and challenge references, bounded reply chains and exact replay. Raw reply not persisted; append and metadata-only agent-proposal activity commit together. Owner-only GET cursor, inbox/outbox and project isolation. No HTTP publishing or agent impersonation. Dedicated inference producer is NOT wired yet; host tests seed synthetic accepted leases to verify the persistence boundary, not actual model behavior. New endpoints represent partial V8 counterparts, not accepted behavioral parity. No runtime/repair/source-write or Observatory activation change. New collaboration and communication tables require EF-generated migration. No dotnet SDK in assistant environment; owner-local Test-V8Collaboration.ps1 generates the exact three schema files, builds, validates EF and runs full model-free backend regression. Explicit -PublishGeneratedMigration publishes only generated migration files on draft feature branch after schema consistency passes; no merge. Follow with genuine Technical Lead decision/communication invocation and job-owned orchestration, upfront exact repair budget/path grants and revocation/stop propagation, classification/root cause and adaptive plan, convergence and honest delivery acceptance. No new milestone.


### V8 collaboration persistence owner-host qualification

Owner reported `V8_COLLABORATION_PERSISTENCE_PASS` for the guarded launcher at f25e0439beb290fbc727de9bd029f01a6723d71e. Remote verified generated migration commit 8cfce4fc339ce58930c13b8ad3d8991e3ae53f63 changes exactly three authorized EF files; reviewed Up/Down: creates only collaboration_sessions and agent_communications with bounded-state/depth constraints, unique active session/project, unique message/project and lease, ordered cursor indexes and cascade references; rollback drops those tables only. Model snapshot agrees. Marker requires format/build before migration, generated format/build, EF consistency and full backend regression; detailed final counts/timings not supplied. No real model inference was requested. PR #312 remains unmerged pending explicit owner merge authority. Persistence/lifecycle checkpoint qualified, not autonomous behavior. Continue real TL decision invocation and durable dispatch separately on descendant branch, keeping #312 evidence-only after validation. No additional execution, repair or activation authority.


### V8 Technical Lead orchestration continuation — receipt-bound producer

Owner-host qualified #312 retained at evidence-only head e9d038cc82f5e9eb61acb63ebc6aba6b272783e4, ready for explicit merge approval. Separate feature/v8-collaboration-orchestration descendant adds a receipt-bound local MAF agent invocation returning the exact accepted lease ID, response hash and observed model digest; strict pre/post digest check for this path, legacy invocations retain existing behavior. TechnicalLeadCommunicationAgent emits one bounded structured message proposal from host-supplied assignment/review context; no tools, auto retries, repair permissions or dispatch. Model-free adapter regression added. Not yet wired to a durable decision job or automatic publication; next integrate session/assignment authority at admission, pinned local roster, cancellable durable job lifecycle and atomic decision/communication commit, then independently gated downstream actions. No new migration or runtime activation in this change. Remote source implementation only, Windows validation to be consolidated with orchestration integration. No merge without explicit authority.
