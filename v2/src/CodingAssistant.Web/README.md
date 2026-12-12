# V2 Web — Engineering Studio and standalone Observatory

V9.1 adds a separate root Engineering Studio bundle. The original AO1–AO5 Observatory bundle remains independently available under its existing opt-in flag. Historical AO qualification commands below retain their original scope.
Build against the existing same-origin Windows v2 host. Uses the exact already-pinned v1
frontend dependencies and lockfile as its initial dependency baseline; no new package versions.
Do not use a Vite dev proxy for browser session bootstrap (origin security is intentional).

From `v2/src/CodingAssistant.Web`, using Node 22 (with experimental type stripping):

```powershell
npm ci
npm audit --omit=dev
npm audit
npm test
npm run build
# If the pinned Playwright Chromium is not installed:
npx playwright install chromium
npm run test:browser
```

Then from `v2`:

```powershell
$env:CodingAssistant__ObservatoryEnabled = 'true'
dotnet run --project src/CodingAssistant.Host
```

Open http://127.0.0.1:5099/observatory or the launcher at http://127.0.0.1:5099/.
The existing v1 product at :5098 is unchanged. V2 root serves the separately built product shell; the root returns a safe missing-build response if not built. With the flag absent/false, Observatory routes
are not mapped. The shell contains no project data; API and SignalR retain existing
authentication/CSP and browser-session checks. On non-Windows the existing browser bootstrap is unavailable; the product accepts an explicitly configured owner token in memory only. No authentication bypass is introduced.

AO1 uses existing project/activity/role-model/lease endpoints with hand-authored TypeScript
DTOs matching current wire shapes (generated OpenAPI client remains V9 work). Only the
session bootstrap POST and SignalR Watch subscription are used; no execution endpoints.
All events are durable, read by project/cursor; one connection and serial readback loop,
hint + five-second reconciliation, 200 events/page, 10,000 event browser window, 100 rows
rendered/page. Global sequence gaps are not project data loss. The UI identifies older
events outside its window, does not purge database history. Run selection uses exact
EngineeringRun/EngineeringMessage or engineering lease references only; unlinked events
are not guessed. Lease snapshots are bounded to the most recent 200; no claim that a role
with no observed active lease is idle. Pause freezes presentation only. No raw capture,
streaming, native tool use or inferred reasoning. Direct shell refresh bootstraps a fresh
in-memory session, reads the durable history again, and never resumes execution.

The browser test uses clearly labeled test-only intercepted API responses and a temporary local static server; it covers rendered DOM, project isolation, pause, filters and refresh. Its hub deliberately fails so it demonstrates degraded REST readback, not real SignalR delivery. Existing Host ActivityTests cover real hub behavior.

For a disposable real-model acceptance run from v2, after building both projects, run `./Test-Ao1Live.ps1 -Model <exact-installed-tag>` (default port 5100). The script starts an isolated v2 host/database, opens Observatory, asks the owner before requesting one local Product Owner interview, reports only durable metadata and stops only its own host. No generated source execution or existing database modification. It does not qualify all AO1 gates.

Owner-local acceptance: open second browser window while existing v2 source-only workflow
is run via its existing authorized API; verify exact event sequences, run selection, refresh,
disconnect/reconnect, filters and pause/return live; compare API readback and lease IDs.
Run the existing v2 format/build/test/EF checks. Measure §9 targets on the Windows host;
do not claim them passed from source inspection. A v2 Engineering Studio launch link remains
a V9 integration dependency; current link is the explicit temporary v2 launcher.

### Consolidated quantitative qualification (owner-local Windows)

Use the dedicated `CodingAssistant-Observatory` worktree; fetch the feature branch and verify the exact intended commit before invoking `v2/Test-Ao1Acceptance.ps1 -ExpectedCommit <full-sha>`. The script refuses dirty/wrong-path/wrong-commit checkouts, checks every native exit code, and restores process environment and directory. The explicit opt-in host test starts two isolated real loopback Kestrel hosts with private throwaway SQLite databases. It uses no production fixture endpoints, actual provider calls, source execution or native controls. A test-only Node/Playwright child uses real browser session, SignalR, API and compiled DOM; private stdio triggers bounded fixture operations. It measures 100 commit-to-DOM timestamps, 1,000 offline-backlog reconnect with exact all-row comparison, first 100 rows of a 10,000-event project, 20 search interactions, and five paired 20-job workloads (off vs enabled and connected). Output report in temp directory; budget failures fail the test. These are Operational model-free measurements, not all-role live-model or streaming/capture qualification. A separate actual-provider run remains required for browser event/lease ID confirmation.

## AK1 knowledge workspace (development)

With explicit owner approval for local feature testing, enable CodingAssistant__KnowledgeEnabled=true and CodingAssistant__ObservatoryEnabled=true; open /observatory?workspace=knowledge#knowledge. Default API availability is off. Owner-confirmed source/index/search/recommendation requests are distinct; no automatic retry, no generated source execution. AK1 remains unqualified until the consolidated acceptance gate passes.

### AK2 MCP fixture workspace (qualification only)

After building the frontend, explicitly launch the trusted inert fixture in a separate owner terminal from `v2`: `dotnet run --project src/CodingAssistant.Host --no-launch-profile -- --serve-ak2-fixture 5197`. It exposes only fixed read-only facts at `http://127.0.0.1:5197/mcp` and does not start the project host or Ollama. In the normal v2 host, set `CodingAssistant__ObservatoryEnabled=true`, `CodingAssistant__McpFixtureEnabled=true`, and `CodingAssistant__McpFixturePort=5197` before startup. Open `/observatory?workspace=mcp#mcp`. Preview and confirm a project-scoped grant, then separately preview and confirm one local-model invocation. Refresh durable receipts or revoke authority; no automatic mutation retry. Only the pinned SE fixture purpose and fixed owner-configured port are available. Do not point the host at an untrusted server; name/version/schema pins do not authenticate another local process. No production role activation, generated source or execution. The default is off. Owner-local feature qualification uses `v2/Test-AK2Acceptance.ps1` once complete.

## V9.1 foundation

The product root uses the verified generated core contract, typed project API, project-scoped query cache, one long-poll activity connection, explicit project management, and light/dark presentation. Other engineering stages are deliberately not connected until their actual generated schemas are reviewed. Build produces two separate bundles; no automatic feature opt-in. Run `v2/Test-V9Foundation.ps1` at the exact branch revision for targeted schema/shell regressions and next-contract evidence. Full V9.7 acceptance remains required.
