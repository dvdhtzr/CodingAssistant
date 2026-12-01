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


## Owner-host scripted result and live pilot (December 1)

Continuous: 9 checks, 3.78s harness / 4.68s process. Missing-path and out-of-scope together: 15 checks, 1.87s harness; out-of-scope 0.75s, escalated REPAIR_SCOPE_VIOLATION. These are focused source-only results, exact owner HEAD/build duration not supplied. No new compilation or isolated model tests needed before the live pilot on the same source.

First live R4 pilot: launch normal Windows Start-CodingAssistant.cmd from the R3/R4 integration feature branch, no execution bridge, default inference capacity 1. Create a new disposable project `R4 Counter Pilot` with objective: single root index.html, offline vanilla HTML/CSS/JS counter initially 0, increment, decrement (negative allowed), reset to 0, no storage/network/accounts/frameworks/dependencies, no additional features. Provisional selections for this project only: PO/SA/TL/Lead qwen3.5:9b, SE qwen2.5-coder:14b, QA qwen3.6:35b-a3b; explicit owner choice only, no automatic switching. Review exact draft spec, static-web architecture and plan. If approval UI offers combined team repair authorization, scope to index.html with at most two repairs; approve only exact content and path if available. Otherwise use normal explicit approval and source-only generation/collaboration; no inferred repair authorization. Stop and capture first actual blocker or terminal source-only status (including AwaitingVerification). Observe Lead before QA, provider request progress and exact saved source; don't run generated code, force a defect, approve additional scopes blindly, or claim G1/live convergence qualification from this minimal pilot. Existing G1 journal scenario and other R4 fault tests remain open. No arbitrary wait for hung work: if progress stalls, capture current activity, elapsed and status and use normal cancellation if needed. No changes to timeout/retry policies. Record HEAD and model selections, terminal state and first blocker; do not paste secrets. This pilot tests real workflow without claiming final delivery.


## Live pilot correction (December 1)

Owner pilot generated source successfully; old default Lead qwen3-coder:30b took ~72s for review and Technical Lead qwen3.5:9b classified six concerns as specification ambiguities before LEAD_ESCALATION. Earlier upfront handoff REPAIR_SCOPE_VIOLATION was separately displayed; actual source manifest and findings not provided, so exact initial missing-path cause unconfirmed. Correct model defaults for new work: PO qwen3.5:9b (advertised via catalog, preselected if present; missing remains blocked); SA/TL inherit approved spec model (normally 9B, existing explicit overrides preserved); SE 14B; Lead 9B; QA 35B-A3B. No existing run/approval rewritten, no automatic downloads. Repair approval prepopulates conservative explicit filenames from plan summary/tasks/criteria; owner can edit or clear and must explicitly approve, ambiguous/no names remain blank, no authority expansion. Saved-source repair selection defaults to existing candidate files when enabled. Do not present historical upfront failure as current coordination failure. Technical Lead now receives exact approved specification in production coordination and distinguishes genuine ambiguity from unspecified coding preferences; Lead policy requires material grounded blocking concerns and retains real security concerns. No automatic dismissal/downgrade of Critical/Major findings. Owner validation pending; existing pilot source/review history preserved, cannot claim a rerun succeeds. Focused frontend unit/browser scope tests and R4 team smoke, not whole regression.


## Owner final model policy — no model selectors

Owner explicitly rejected per-project selection or overrides. Production host locks roster: PO/SA/TL/Lead 9B, SE 14B, QA 35B-A3B. Existing preference rows and historical model receipts retained but ignored for new work. No UI selector or change-model controls; actual recorded model remains visible read-only. PO requests omit model and host selects it. Missing configured models fail closed, no fallback. Existing interview initial model preserved as historical, future turns use fixed PO. Existing test fixture assignment mode is explicit code-only with an injected fake catalog and cannot reopen a locked production database; normal startup always locks. Dedicated isolated fixed-policy regression checks old preference ignored, old specification ignored and writes refused. No execution gates changed. Legacy HTML utility no longer offers model selection; uses its existing separate baseline, not a team role. Local validation pending.


## Existing-project recovery after the fixed roster (December 1)

The second live retry invoked only Technical Lead (one decision), reused the 30B Lead review from 15:14, and escalated again. It did not test the new reviewer. The current source and delegation are still saved. Production coordination must require a new Lead review when the completed review is from an obsolete roster model, instead of reusing it in an initial-source session. Existing linked repair recovery remains separately governed. If the replacement review omits a historical Major/Critical finding, independently reassess that exact finding on unchanged source using the fixed reviewer and existing durable recheck admission. Explicit FindingNotSupported with exact source evidence and concrete rationale can withdraw only that historical claim; omission alone does not resolve it. StillPresent or InsufficientEvidence retains the blocker. No functional verification, execution permission, or delivery granted. Once the actual host evidence admits only AwaitQualifiedVerification or Escalate, the host records the verification checkpoint without asking the model to choose. Preserve previous review/decision receipts and exact delegated scope. Local validation and live counter retry remain pending.
