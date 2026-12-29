# ADR V2-001 — CodingAssistant v2 rewrite

| | |
|---|---|
| Status | **Approved** by the owner, 2026-12-02 |
| Date | 2026-12-02 |
| Branch | Consolidated into the repository root on 2026-12-19 after the owner-authorized cutover. The former split implementation is retained in Git history; the root solution is now the sole active product path. |
| Supersedes | The *code* structure of `src/CodingAssistant.Api` and `src/CodingAssistant.Web`. It does **not** supersede the product architecture, roadmap, milestone definitions or security gates (see "What does not change"). |

## 1. Context

The product direction (six-agent Autonomous Engineering Team, local-first, owner-approved execution) is sound. The implementation is not a stable base for it:

- **Persistence.** About 60 store classes hand-write SQL against one 84-table SQLite database. Tables have no owner: `engineering_run_files` is queried from 18 files. Schema changes are made by text-searching stored `CREATE` statements. Task deletion mixes a hand-ordered 43-table delete with `ON DELETE CASCADE` on the rest.
- **Composition.** `ApiHost.Build` is a ~1,300-line method with 124 inline endpoints, 17 test-override parameters, business logic in endpoint lambdas, and stores built per request.
- **Background work.** The same `Task.Run` + dictionary + polling pattern is copied seven times. Coordinators wait for each other by polling the database. There is a service locator to hide a dependency cycle.
- **Types and errors.** States and roles are raw strings (`"Running"` appears 68 times in C#). There are 204 error codes, of which about 45 map to an HTTP status. There is no logging at all.
- **Duplicated features.** Five generations of "generate code for a project" coexist, each with its own tables, endpoints and UI.
- **Tests.** The tests are three giant console programs. One took 18 minutes to compile (fixed on `main` in #254).
- **Frontend.** There are 26 polling loops, three SignalR connections, the token passed through 25 components, and hand-written response types per component.

The full review is in issues #244–#252.

The owner chose a **rewrite on a long-lived branch** over incremental remediation (2026-12-02).

## 2. Owner decisions recorded

| Decision | Choice |
|---|---|
| Approach | Big-bang rewrite, now consolidated into the single root solution |
| Parallel work | Rewrite areas not touched by open PRs first; Collaboration/Review/Repair last, after #238–#243 are disposed; owner approved direct v2 port with preserved branches on 2026-12-02 |
| Feature scope | **Port everything**: AET team pipeline, Windows Docker pilot, Linux M1 fixed-fixture runner, project drafts and task builds, static HTML preview |
| Existing data | **Archive and start fresh.** v2 uses a new database file. The v1 database stays untouched and read-only; v1 on `main` can still open it. |
| Persistence | **EF Core on SQLite** (as already specified for M2 in IMPLEMENTATION_PLAN.md) |
| Branch | `rewrite/v2` (2026-12-02); later the same day the owner had V0 merged into `main`, and v2 now develops there (§9) |

## 3. What does not change (binding)

Everything below is preserved exactly. A v2 change that would alter any of it needs separate, explicit owner approval.

- **Technology:** .NET 10, ASP.NET Core Minimal APIs, React + TypeScript + Vite, SQLite, SignalR, Microsoft Agent Framework, local Ollama, Git worktrees. **No** cloud models, microservices, Redis, Kubernetes, distributed runners or additional orchestration engine (IMPLEMENTATION_PLAN.md).
- **Product architecture:** the six roles and their capability limits, including that only the Software Engineer writes source and that the Lead Software Engineer never modifies source (AET_ARCHITECTURE_V1.md). Also delegated authority, versioned delegation policy, adaptive work plan, unified issues, and separate completion states.
- **Security invariants** (SECURITY.md, EXECUTION_PROMOTION_REQUIREMENTS.md, ARCHITECTURE_EXTENSION_A1.md):
  - Authenticated loopback-only control plane, with owner bearer or short-lived browser session.
  - Strict response headers and CSP, and request-size limits.
  - Separation of control plane, execution plane and inference.
  - Planning agents have no tools.
  - Model output is untrusted data.
  - Exact plan/hash owner approval; new revisions invalidate approvals.
  - Execution is disabled by default.
  - Issue #76 and #92 gates stay closed until qualified.
  - No secrets in Git, logs or URLs.
- **Honesty rules:** no invented progress, tests, receipts or agent conversation. Static review is never functional verification.
- **Milestones and gates:** unchanged. v1 qualification evidence (M0 Dell, M1.12, Windows pilot qualifications) applies to v1 code only. **v2 earns its own evidence**, and no v2 gate is reported GREEN without it (§11).
- **UX direction:** V9 evolved the Engineering Studio into the owner-endorsed cohesive conversation-first engineering studio. Its layout and visual interaction may be refined; established Mission Control behavior, accessibility, truthful evidence, exact approvals and existing Observatory functionality are retained. Technology, module boundaries, security and qualification gates remain unchanged.

## 4. Solution layout

The successor implementation is now the sole root application. The former v1 and successor trees are no longer parallel runtime paths; the retired implementation remains recoverable through Git history.

```

  CodingAssistant.slnx
  Directory.Build.props        net10.0, nullable, warnings as errors, analyzers, deterministic
  Directory.Packages.props     central package versions (exact pins)
  global.json                  SDK 10.0.x
  src/
    CodingAssistant.Domain/          pure model: ids, hashes, canonical JSON, roles, states,
                                     state machines, policies, error catalogue. No I/O, no packages.
    CodingAssistant.Application/     use cases per module, ports (interfaces), job + event abstractions.
                                     References Domain only.
    CodingAssistant.Agents/          MAF agents, agent contracts, local Ollama chat client,
                                     response pipeline. References Application.
    CodingAssistant.CodeAtlas/       source indexers (Roslyn, ECMA, Java, Python, markup).
                                     References Application.
    CodingAssistant.Infrastructure/  EF Core DbContext + migrations, repositories, process and
                                     sandbox adapters (M1, Windows job, Docker), OS specifics (DPAPI),
                                     file system. References Application.
    CodingAssistant.NativePilot/     the closed native execution pilot. References Infrastructure;
                                     only Host may reference it.
    CodingAssistant.Investigation/   causal investigation code kept for AEI. References CodeAtlas;
                                     no application project may reference it.
    CodingAssistant.Host/            composition root: auth, endpoints per module, SignalR hub,
                                     hosted job runner and event publisher, static web.
    CodingAssistant.Web/             React app (moved and restructured in slice V9)
  tests/
    CodingAssistant.Domain.Tests/        fast unit tests (state machines, hashing, parsers, policies)
    CodingAssistant.Application.Tests/   use cases and the job runner against in-memory fakes
    CodingAssistant.Infrastructure.Tests/ EF Core against real SQLite files: migrations, cascades, storage safety
    CodingAssistant.Host.Tests/          HTTP integration via WebApplicationFactory, temp SQLite
    CodingAssistant.Repair.Tests/        the repair workflows over the same test host, in a process of their own for speed
    CodingAssistant.Agents.Tests/        agent contracts, parsers and the local model client
    CodingAssistant.CodeAtlas.Tests/     source indexers
    CodingAssistant.Campaigns.Tests/     finished qualification campaigns, kept as evidence
    CodingAssistant.Architecture.Tests/  dependency rules, endpoint-auth coverage, size budgets
  docs/
    README.md lists the current documents; finished ones, including PARITY.md and SLICES.md,
    are in archive/docs
```

**Dependency rule:** Domain ← Application ← {Agents, CodeAtlas, Infrastructure} ← Host. NativePilot sits between Infrastructure and Host. Architecture tests fail the build on any reverse or sideways reference. The Agents and CodeAtlas projects never reference Infrastructure; they reach persistence only through Application ports. Only Host references every application project.

## 5. Modules

Every project uses the same module names. A module owns its tables, use cases, endpoints and events. These are the modules of `CodingAssistant.Application`; an architecture test checks that the list is complete.

| Module | Owns | Slice |
|---|---|---|
| Projects | tasks, deletion, HTML preview artifacts | V1 / V6 |
| Inference | model catalog, per-role model settings, inference scheduler, leases | V1 |
| Activity | activity events, the event reader and notifier (append-only) | V1 |
| Jobs | saved jobs, the job runner, resume and next-step rules | V0 |
| Agents | the contract of one agent call and the authority checks around it | V1 |
| Capabilities | the fixed read-only MCP fixture | V9 |
| Discovery | interview sessions and messages, specification | V2 |
| Skills | skill catalog, skill review and admission | V2 |
| Planning | architecture decisions, runtime profiles, implementation plan, plan contract, adaptive work plan | V3 |
| Delegation | delegation policy, routine-repair scope, upfront team authorization | V4 |
| Engineering | engineering runs, run tasks, source revisions, provenance and inheritance, source lineage | V5 |
| Benchmark | reading a frozen benchmark cohort, and checking a case against what it was frozen with | AEI-1 |
| Atlas | Code Atlas ledger, snapshots and deltas, repository imports, drift, evidence; facts and the checked guide to an import | V5 |
| Drafts | project drafts, task builds, agent contract preview | V6 |
| Execution | run intents and executions, evaluation plan review, binder and authorization, static-web preflight, source smoke, verification scope, delivery evidence, web test lists and their Docker runs | V7 |
| Review | Lead and QA reviews, engineering issues, behavioral contract review, repair proposals, repair cycles, rechecks, recovery | V8 |
| Changes | A change to an imported GitHub commit that the owner describes, proposed by a local model as a patch | V8 |
| Reviews | A review of a saved snapshot that the owner asks for, answered as places in it rather than prose | V9 |
| Collaboration | Technical Lead decisions and triage, delegated repair, approved repair lineages | V8 |
| Coordination | coordination rounds, the planning job, the ports that agent calls check | V9 |
| CoordinationWorkflows | coordinated planning, source and repair preparation | V9 |
| Knowledge | knowledge admission, packets, retrieval | V9 |
| KnowledgeWorkflows | knowledge attached to architecture, planning and job work | V9 |
| Observatory | operational traces and protected capture | V9 |

**Table ownership covers writes.** The store that owns a table is the only code that changes it. Stores may read other modules' tables, because an approval has to be checked against its evidence inside one transaction. When one request changes several tables, the first store opens the transaction and passes its `AppDbContext` to the other owners.

Two tables are shared by every module, and architecture tests enforce their writers:
- `jobs`: `JobTable` adds a job inside the caller's transaction. After that only `EfJobStore` changes it, for the job runner.
- `activity_events`: `ActivityLog` appends inside the caller's transaction. Events are never updated.

The other tables follow the rule by review, not by a test.

**Modules do not use each other in a circle.** An architecture test checks this in `CodingAssistant.Application`. Three choices keep the direction one-way:
- `Coordination` holds only the rounds, the planning job and the ports that agent calls check. `CoordinationWorkflows` runs the coordinated planning, source and repair work, and may use the engineering and review modules.
- `Knowledge` holds admission, packets and stores. `KnowledgeWorkflows` attaches that knowledge to architecture, planning and job work.
- `Review` declares `ILineageContinuation`, the step that follows an approved repair, and `Collaboration` implements it.

When a lower module needs something from a higher one, declare an interface in the lower module and implement it above.

## 6. Cross-cutting design

### 6.1 Identity, hashing, approvals
- **Typed IDs.** Strongly typed IDs (`ProjectId`, `RunId`, …), each wrapping a 32-hex value, validated once at the boundary.
- **Canonical JSON.** `Sha256Hex` value type and a `CanonicalJson` serializer (sorted keys, no insignificant whitespace, invariant number format). It is the **only** way to compute a binding hash, and golden tests freeze its output.
- **Approval records.** Approvals are immutable records of `(subject, revision, hash, approved text, time)`. Admission re-validates every binding at commit time.

### 6.2 States
- Each aggregate's state is a C# enum with an explicit transition table (`StateMachine<TState>`). Illegal transitions throw `DomainException(ErrorCode.InvalidState)`.
- EF value conversion stores the enum as text, and SQL `CHECK` constraints are generated from the enum.
- Roles are an enum (`AgentRole`), with capabilities defined in one table.

### 6.3 Errors
- Error codes are a single `ErrorCode` catalogue. Each code carries its category (Validation 400, NotFound 404, Conflict 409, Unavailable 503, Provider 502, Cancelled 499) and a stable string.
- Use cases throw `DomainException(code)`. One endpoint filter maps it to `{ "error": code }` with the catalogue's status.
- A test fails if any code is thrown without being in the catalogue.

### 6.4 Persistence (EF Core)
- **One `AppDbContext`**, with `IEntityTypeConfiguration` classes in each module's Infrastructure folder.
- **Migrations:** generated with `dotnet ef`, reviewed and committed. They are applied at startup before the listener opens. There is no runtime schema-sniffing.
- **Deletion:** every project-scoped row reaches `projects` through foreign keys with `ON DELETE CASCADE`. Deleting a project is one guarded statement. A test fills every table and asserts that no orphans remain.
- **Concurrency:** optimistic, using `revision` columns as concurrency tokens. Idempotency keys are unique indexes.
- **SQLite settings:** WAL mode, busy timeout, foreign keys on, secure delete. Private file permissions carry over from v1's `PrivateDataDirectory` checks.
- **Database file:** a new file, `codingassistant-v2.db`. The v1 file is never opened by v2.

### 6.5 Durable jobs (one runner instead of seven)
- **Storage:** a `jobs` table holding id, kind, project, binding hash, payload, state, attempt and max attempts, lease, timestamps and error code. Each job has a typed `IJobHandler<TPayload>`.
- **Runner:** `JobRunner` is a hosted service using a bounded channel. It manages per-job cancellation, links to application shutdown, logs exceptions, and persists the terminal state.
- **Lifecycle:** Queued → Admitted → Running → Succeeded | Failed | Interrupted | Cancelled. On startup, Running becomes Interrupted.
  - Resume is **never automatic** for coding or execution jobs. It needs explicit owner action, preserving v1 policy.
  - Other job kinds declare their own resume policy.
- **Next step:** a job that starts another automatic step says so when it succeeds, and the step is saved as Pending with that success. It then ends as Done or Stopped. A pending step counts as unfinished work, so reset and delete wait for it. A step stopped by an error or a restart is recorded in the project history (`JobNextStepStopped`) and is never started again automatically.
- **No polling between jobs.** A handler awaits another job through its completion signal, not by sleeping on the database.
- **Overlap with AET stabilization:** this subsumes the durable action lifecycle that AET stabilization R2 (#242) introduces. R2's final semantics are ported in V8.

### 6.6 Agent invocation pipeline
- **Agent contracts.** Each agent operation is an `AgentContract<TRequest, TResponse>` with:
  - its role and purpose
  - how its model is resolved
  - a prompt builder
  - a JSON schema
  - a parser and a domain validator
  - its retry and corrective-feedback policy
- **Fixed phases** for every operation: admission → inference lease → transport → decode → structural validation → domain/evidence validation → transactional commit. Each phase produces its own diagnostic. Nothing has side effects before admission.
- **Transport.** Inference uses only `IChatClient` (Microsoft.Extensions.AI) against loopback Ollama. Planning contracts have no tools, and the transport rejects any that are supplied.
- **Overlap with AET stabilization:** this subsumes R1's shared response runner (#241). R1's final behaviour is ported in V8.

### 6.7 Events and live UI
- **Outbox.** State changes append rows to `activity_events` in the **same transaction**. The sequence is a global, strictly increasing `AUTOINCREMENT` value; a client reads its project's events after the last sequence it saw.
- **Delivery.** After the transaction commits, the writer calls `IActivityNotifier`, which sends a hint with the project ID to the project's SignalR group. The client then reads by sequence. If a hint is lost (for example, the process stops between commit and send), the client's next read or reconnect recovers it. SignalR is a hint; SQLite is the truth. (Implemented in V0. This replaces the separate polling publisher first proposed here, which would add nothing given the hint-only semantics.)
- **No polling.** The UI subscribes once per project and invalidates queries on events. Remaining polling is limited to documented cases.

### 6.8 HTTP API
- **Endpoint modules.** Each module exposes `MapXxxEndpoints()`, and handlers only bind input, call a use case and return the result.
- **Routes.** Routes may be redesigned. PARITY.md maps every v1 route to its v2 route.
- **Typed client.** The API serves its OpenAPI document at `/api/openapi/v1.json` (authenticated; V0). In V9, the document is generated at build time and TypeScript types are generated from it, so the UI can no longer drift from the API.
- **Authentication.** The middleware is ported as-is. An architecture test asserts that every `/api` route except the browser-session bootstrap requires it.

### 6.9 Configuration, logging, time
- **Configuration.** `CodingAssistantOptions` (bound and validated at startup) holds the data directory, port, inference capacity, per-role default models and the execution-enable flags. The grouped `Models:Interview`, `Coder`, `Reviewer` and `Qa` settings remain compatibility fallbacks; the six role-specific `Models:<AgentRole>` settings take precedence when present. Model names are never constants in code.
- **Logging.** `ILogger` everywhere, under a written redaction policy: codes, IDs, exception types and stack traces are allowed; prompts, model output, source, tokens and secrets are never logged. Logs are written locally only.
- **Time.** `TimeProvider` is injected everywhere, and tests use a fake clock.

### 6.10 Frontend (slice V9)
- **Structure:** feature folders. One `ApiClient` (typed by the generated contract, with abort support) is provided through context, which ends the token prop-drilling.
- **Data and events:** one SignalR provider, and a query cache that the events invalidate.
- **Look and behaviour:** V9 evolved the existing Engineering Studio into the owner-endorsed cohesive conversation-first engineering studio. Its layout and visual interaction may be refined; established Mission Control behavior, accessibility, truthful evidence, exact approvals and existing Observatory functionality are retained. Technology, module boundaries, security and qualification gates remain unchanged.
- **New dependencies:** any new library goes through the frontend dependency gate (#82): exact pins, both audits clean.

## 7. Build and code-quality budgets

These are enforced by architecture tests and CI where practical.

| Budget | Target |
|---|---|
| Clean build, all v2 projects | ≤ 60 s on the owner's machine |
| No-op incremental build | ≤ 10 s |
| Source file length | ≤ 400 lines (exceptions listed in the test) |
| Method length | ≤ 60 lines, guideline; review flag above that. A test stops methods over 150 lines. The few longer ones are listed there with their exact length, which may only go down |
| Test structure | Named test methods only; no top-level test programs |
| Warnings | Treated as errors; .NET analyzers on in all projects (no CA1416 suppressions needed) |
| Formatting | `.editorconfig` and `dotnet format` clean (P0 rules) |

## 8. Porting slices

Each slice lands as its own reviewed PR (to `main` since 2026-12-02, §9). A slice is done when its PARITY.md rows are `Ported`, its tests pass, and its budgets hold.

| Slice | Scope | Depends on |
|---|---|---|
| **V0 Foundation** | Solution, build props, Domain primitives (IDs, hashing, canonical JSON, error catalogue, state machine), Host with ported auth/security headers/loopback binding/health, EF Core context + first migration, job runner, event outbox + SignalR hub, all four test projects, architecture tests | — |
| **V1** | Projects (create/list/get/delete with cascade), Inference (catalog, role models, scheduler, leases), Activity (events, messages, communications, handoffs) | V0 |
| **V2** | Discovery: interview, specification, skill catalog/review/admission | V1 |
| **V3** | Architecture decisions, runtime profiles, implementation plan, adaptive work plan | V2 |
| **V4** | Delegation policy, routine-repair scope, upfront team authorization | V3 |
| **V5** | Engineering runs and source revisions; Code Atlas (indexers, ledger, imports, drift, evidence) | V4 |
| **V6** | Drafts: project drafts, task builds, agent contract preview, HTML preview | V3 |
| **V7** | Execution: M1 runner adapter and run intents, Windows pilot, evaluation, static-web preflight, source smoke, verification scope, delivery evidence. **Security-critical: negative tests ported first; execution stays disabled by default.** | V5 |
| **V8** | Review, Repair, Collaboration, root cause. **#238–#243 closed unmerged with owner approval; V8 may start while V7 integration stays open**; ports their final behaviour (R1 response runner → §6.6, R2 durable actions → §6.5). | V5, V7 |
| **V9** | Frontend restructure onto the v2 API (§6.10) | V1 onward, incrementally |
| **V10 Cutover** | PARITY.md fully `Ported`; v2 equivalent of `Test-CodingAssistant.ps1 -Full` passes on the owner host; requalification per §11; archive the v1 database; make v2 the product (replace v1 folders, launchers and docs, update README and AGENTS.md). **Cutover only with explicit owner authorization.** | all |

## 9. Keeping up with v1

- **Where the active product lives.** On 2026-12-19 the owner-authorized consolidation made the root solution the single active application path. Historical split-tree source remains recoverable through Git history; new work must use the root solution.
- **Behaviour ledger.** v1 behaviour changes merged to `main` after V0 (`a42ea0b`) are recorded in `docs/SLICES.md` under "v1 changes to port". Each is ported in its slice, or listed as already covered.

## 10. Testing strategy

- **Domain tests:** state machines, every transition, canonical hashing golden values, and every model-output parser with malformed, adversarial and boundary inputs.
- **Application tests:** use cases with fake ports and a real SQLite in-memory database, including concurrency, idempotency and stale-revision cases.
- **Host tests:** real HTTP over loopback with fake agents, covering authentication on every route, error mapping, and restart/interruption behaviour.
- **Ported smoke scenarios:** the 810 + 443 + 256 checks of the v1 smoke programs are the behavioural specification. Each is ported as a named test in the slice that owns it, and SLICES.md tracks the count.
- **Frontend:** behaviour tests on rendered DOM and Playwright. No assertions on source or CSS text.

## 11. Qualification and evidence

- **v1 evidence stays with v1.** v1's recorded qualifications describe v1 code. They are not transferred to v2.
- **Model-free checks first.** Before cutover, v2 must pass the owner-host model-free suite, its v2 counterpart of `-Full`.
- **Execution qualifications.** Each execution path v2 ports must be requalified under the existing procedures before it is enabled in v2: the M1.12 fixed-fixture coding turn on Linux, the Windows Docker pilot, and static-web acceptance. Until then the adapters exist but are disabled, exactly as in v1 today.
- **Gate status.** AET gates (G1–G5) and roadmap milestones are reported for v2 only from v2 evidence.

## 12. Risks

| Risk | Mitigation |
|---|---|
| Long branch drifts from product reality | v2 in a separate folder; regular merges from `main`; behaviour ledger (§9) |
| Silent behaviour loss in "port everything" | PARITY.md row per endpoint; v1 smoke checks ported as named tests |
| Security regression in rewritten execution paths | V7 ports negative security tests before code; execution disabled by default; requalification before enabling (§11) |
| Hash or approval semantics change | Canonical JSON golden tests; approval and binding rules specified in Domain with tests from v1 cases |
| Nothing usable until cutover | The consolidated root application is the working product; its local database and safety boundaries remain unchanged |
| EF Core hides SQL behaviour | Generated migrations reviewed; queries for evidence and admission paths kept explicit and covered by tests |

## 13. Approval requested

Owner approval of this ADR authorizes:
1. building the V0–V9 slices as described (in ``, on `main` since 2026-12-02)
2. the new NuGet dependencies listed in `Directory.Packages.props`, all exact-pinned and at least two weeks old

It does **not** authorize any of the following, each of which stays under existing approval rules:
- enabling any execution path
- relaxing any security gate
- merging to `main`
- redefining any milestone

Owner decision executed 2026-12-02: #289 merged at `0d5dbfd1551dbcbe4e95c411cbaee7a24b5a6ba9`; all six stabilization PRs closed unmerged with pinned refs preserved. V8 implementation begins with actual independent Lead review parsing/invocation in existing MAF pipeline, 12 new model-free tests; owner full-suite report for requested checkpoint `4d75ee15`: 818 / 815 passed / 0 failed / 3 skipped (33.250 s), matching native Node-controls expectation; standalone format/build output and exact local HEAD not separately supplied; explicit merge authorization pending. No durable review job/API, QA, optional Atlas tool port, behavioral receipt, fixed roster enforcement, or endpoint parity promotion yet. V7 remains 10/19 complete, 9 staged; V8 0/30 fully ported; no execution or cutover. See `docs/V7_V8_DEPENDENCY_DECISION.md` for the exact continuation contract.


### V9 product-experience amendment — 2026-12-12

Owner explicitly approved the narrow §3 and §6.10 amendment at plan commit `ae4c0ececec144edea5a77e98f5469d5feb55efe` (PR #335). No other architecture rule or authority changes.
