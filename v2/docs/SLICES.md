# v2 slice tracker

Branch point: `main` at `a42ea0b` (2026-12-02). Design: [ARCHITECTURE.md](ARCHITECTURE.md). Endpoint coverage: [PARITY.md](PARITY.md).

| Slice | Status | PR | Ported smoke checks | Notes |
|---|---|---|---|---|
| V0 Foundation | Done (awaiting owner-host check) | — (pushed to `rewrite/v2`) | — | 87 tests; see "V0 checklist" |
| V1 Projects, Inference, Activity | Not started | | | |
| V2 Discovery | Not started | | | |
| V3 Architecture & Planning | Not started | | | |
| V4 Delegation | Not started | | | |
| V5 Engineering & Code Atlas | Not started | | | |
| V6 Drafts & Previews | Not started | | | |
| V7 Execution | Not started | | | Security-critical; negative tests first |
| V8 Review, Repair, Collaboration | Blocked | | | Waits for #238–#243 to merge or close |
| V9 Frontend | Not started | | | |
| V10 Cutover | Not started | | | Owner authorization required |

v1 smoke checks to port: Phase 2 acceptance 810, M2 control plane 443, Code Atlas 256 (total 1,509).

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

**Not yet verified:** a Windows owner-host run (DPAPI paths, Windows ACL checks, Visual Studio).

## v1 changes to port

Behaviour merged to `main` after the branch point. Add a row whenever `main` is merged into `rewrite/v2`.

| Merged PR | Area | Change | v2 slice | Status |
|---|---|---|---|---|
| #254 (if merged) | Build | CA1416 suppression for v1 smoke tests | — | Not applicable to v2 (no top-level test programs) |
