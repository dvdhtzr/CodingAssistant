# v2 slice tracker

Branch point: `main` at `a42ea0b` (2026-12-02). Design: [ARCHITECTURE.md](ARCHITECTURE.md). Endpoint coverage: [PARITY.md](PARITY.md).

| Slice | Status | PR | Ported smoke checks | Notes |
|---|---|---|---|---|
| V0 Foundation | In progress | — | — | Skeleton committed; see "V0 checklist" |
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

- [x] Solution, `Directory.Build.props`, `Directory.Packages.props`, `global.json`
- [x] Project skeletons with the dependency rule (§4)
- [x] Domain primitives: typed IDs, `Sha256Hex`, `CanonicalJson`, `ErrorCode` catalogue, `StateMachine<T>`
- [x] Host: options binding, loopback-only binding, security headers, owner-bearer and browser-session authentication, `/healthz`, error mapping
- [x] Domain, Host and Architecture test projects; architecture tests (dependency rule, endpoint authentication, file-size budget), each verified to fail on a deliberate violation
- [ ] Application test project (arrives with the first use cases, EF Core and the job runner)
- [ ] EF Core `AppDbContext`, first migration, startup migration, private data directory checks
- [ ] Job runner (§6.5)
- [ ] Activity outbox, event publisher and SignalR hub (§6.7)
- [ ] OpenAPI document generation
- [ ] Logging redaction policy and tests

## v1 changes to port

Behaviour merged to `main` after the branch point. Add a row whenever `main` is merged into `rewrite/v2`.

| Merged PR | Area | Change | v2 slice | Status |
|---|---|---|---|---|
| #254 (if merged) | Build | CA1416 suppression for v1 smoke tests | — | Not applicable to v2 (no top-level test programs) |
