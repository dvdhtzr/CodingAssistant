# R4 — Fast feedback and source-only team integration

Owner approved stopping repetitive isolated model qualification. Use the accumulated R3 evidence as provisional screening, with gaps recorded in R3_REPEATABILITY_PROTOCOL.md. Preserve existing acceptance and execution gates.

## Development loop

- One targeted checkpoint per change; no automatic full-suite run, browser install, npm audit, or live inference when a deterministic test can answer the question.
- Build once incrementally in Release, report build elapsed separately, run selected trusted tests with --no-build --no-restore. Never reuse stale binaries after code changes; stop a running dev server if it locks build output.
- Show scenario start and intermediate checks. If a focused test hangs or hits an unexpected failure, stop with its last output; investigate instead of launching a batch. Aim for seconds or a few minutes, not 30-minute waits; this is a target, not a measured guarantee. Do not artificially shorten production retry, inference, or execution safety limits.
- Full Windows regression only at integration/release or material shared/security change; hosted CI only per existing main policy. Keep full acceptance intact.
- Prefer scripted local tests first, then a single live source-only team attempt, with exact approvals and bounded scope. Avoid switching models repeatedly; observe actual loading costs before changing scheduling. No automatic model reassignment.

## First checkpoint: isolated continuous generation and independent repair

Run:

```powershell
.\Test-TeamIntegration.ps1
```

Reuses the existing full-suite continuous upfront authorization scenario, isolated into a fresh temporary private loopback host/database. Owner approval is synthetic within the fixture; no real projects, live models, generated execution or delivery. It prepares an approved specification/architecture, invokes scripted planner, approves plan + exact bounded repair authorization through production HTTP API, verifies duplicate approval rejected, generation plus two independently reassessed delegated repairs, durable binding and functional verification/delivery gates closed. The fixture bypasses live Product Owner/Architect calls; this is a core downstream host integration test, not proof of all six roles end-to-end. Output marker R4 TEAM FOCUSED PASS. Existing full suite unchanged. Optional individual missing-path and out-of-scope scenarios use -Scenario; don't run them until needed. Owner-host compilation and runtime not yet verified.

Next: inspect first result, reuse already passed R2 exact recovery cases rather than rerunning the entire suite. Add only missing R4 authority/fault checks (premature PO transition, unsupported QA scope, deterministic recovery) and proceed to one live source-only integration with provisional candidates once scripted prerequisites are satisfied. Capture actual model requests, revision and evidence; no G1/G2/G3/G4/G5 pass or execution authorization inferred.
