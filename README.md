# CodingAssistant

Cross-platform, **local-first** autonomous software engineering assistant. OpenClaw orchestrates; OpenCode does coding; Ollama serves local Qwen models. The approved target is a .NET 10 Minimal API plus React/TypeScript Mission Control, SQLite, SignalR, and Git worktrees.

> **Current status (Nov 19, 2026): M0 GREEN on Dell at the independently reviewed evidence-assurance level.** The local `qwen3.5:4b` / OpenCode runner completed **9/9** frozen coding attempts, followed by M0.18 independent review and nine separate offline acceptance rechecks: **EVIDENCE_REVIEW_PASS / QUALIFIED**. This is *not* a production-grade autonomous developer, a cryptographic historical attestation, or a Windows-host security qualification. **M1 remains YELLOW overall, but its M1.12 Dell integrated coding sub-gate is GREEN:** an explicitly approved, disposable C# repair completed through the real OpenClaw Gateway → ACPX → OpenCode → pinned local Qwen path (6/6 host-verified inference requests, 9 tool calls, 17 ACP events), with independent offline .NET evaluator `VERIFIED` and confirmed container cleanup. Durable-state/crash recovery, broader integrated negative tests and Windows-host qualification remain outstanding. See [current handoff](docs/CURRENT_HANDOFF.md).

## Local inference speed and honest activity signals

Mission Control's M3 activity view shows elapsed time, last **actual host
milestone**, and a 90-second no-progress-signal warning, not an invented
completion percentage. For a bounded, non-agent C# tool-call speed comparison
between pinned `qwen3.5:4b` and coding-specialized `qwen2.5-coder:3b`:

```bash
cd ~/CodingAssistant && python3 tools/m3/compare_coder.py --pull-coder
```

Finish/cancel current M1 runs before benchmarking. This **does not change
the execution pin** or authorize Qwen Coder inside the agent. See
`src/CodingAssistant.Web/README.md` for runtime/deployment details.

## Windows one-click launcher (Visual Studio / local Ollama)

After cloning or updating `main`, **double-click `Start-CodingAssistant.cmd`** in the repository root. The launcher builds the React UI and starts the Windows-local API with autonomous code execution disabled.

**Visual Studio F5 works too.** On Windows Debug builds, the API now **automatically checks and rebuilds the current Vite frontend** when needed, and serves that source-tree build rather than potentially stale `bin/Debug` assets. Open `http://127.0.0.1:5098` and Mission Control **connects automatically**. **No owner token, clipboard, password prompt, or login button is needed on Windows.** The Windows account's DPAPI-protected owner credential remains server-side. The browser receives a temporary, cryptographically authenticated 12-hour bearer via an origin-checked, Windows-only localhost endpoint. It lives only in tab memory and automatically renews when the page reloads; no cookies or browser persistent storage. Cross-site browser requests cannot bootstrap a session. Explicit per-project and per-execution approvals remain mandatory.

The encrypted credential lives outside Git at `%LOCALAPPDATA%\CodingAssistant\owner-token.dpapi`. Restarts reuse it. Stop the server with **Ctrl+C**, and stop an earlier server before starting another on port 5098.

See [Windows/Visual Studio operations](docs/operations/OPERATIONS_VISUAL_STUDIO.md) for detailed F5/launcher instructions and how to intentionally rotate the credential without losing project history.

## Start / restart Mission Control — one simple entry point

**On your first launch after cloning/updating this version:**

```bash
cd ~/CodingAssistant && git pull --ff-only && bash start.sh
```

**After that, click _CodingAssistant_ in the KDE application menu.** You can
also run `bash ~/CodingAssistant/start.sh` at any time, including after a
restart or power failure. No `--refresh`, `--enable-execution`, manual ZIP
extraction, `gh auth`, or .NET installation. The starter:

- Safely fast-forwards clean `main` when online; otherwise runs the cached app.
- Retrieves the *matching* official checksummed GitHub Release (published only
  after Ubuntu and Windows CI both pass), or keeps the previously verified
  installed app if a download fails. No expiring CI artifacts in normal use.
- Checks rootless isolation and reuses an **already verified** offline container
  image; if a safety prerequisite fails, opens **history-only mode**, with AI
  execution disabled.
- Reopens Firefox and retains tasks/history from the private SQLite database.
  The current session requires pasting a **fresh one-time owner token** shown
  in the terminal; it is not saved in a cookie, URL or configuration file.

**Stop** with Ctrl+C or by closing the server terminal. A restart never
automatically resumes an in-flight coding task. An interrupted run may need
explicit **Request model-free reconciliation** in Mission Control before a
new run can begin. Every actual run still needs its distinct exact-plan
authorization and Start click. The engine is limited to the approved
disposable C# fixture, not arbitrary repositories, and issue #76's integrated
adversarial security checks remain a release blocker.

For details see `src/CodingAssistant.Web/README.md`.

## M2 .NET control plane and gated M1 execution integration

The application backend lives in
[`src/CodingAssistant.Api`](src/CodingAssistant.Api). Its .NET 10 Minimal API
provides authenticated loopback HTTP, private SQLite task history, immutable
planning-only hashes, explicit owner approval, idempotent run intents,
durable event replay and SignalR progress.

**Issue #76 integration is in qualification.** A separate, Linux-only,
**disabled-by-default** M1 bridge now supports exact executable-plan previews,
second owner approval of the fully scope- and provenance-bound M1 hash,
one-time admission, and fail-closed cancellation/restart reconciliation.
Only the already-verified disposable C# repair fixture is admissible.
A planning approval alone never launches OpenCode, and arbitrary personal
repository mounts remain forbidden.

See the [M2 control-plane guide](docs/milestones/m2/M2_CONTROL_PLANE.md) and
[M2→M1 operator/security guide](docs/milestones/m2/M2_M1_EXECUTION_ADAPTER.md).
Model-free Ubuntu/Windows checks do not replace required Dell real-runtime
positive and adversarial negative qualification. **M1 overall remains YELLOW.**
The product backlog and technical debt remain in GitHub issues #68–#77.

## Try the interactive MVP today

**First usable vertical slice:** choose one source file and a task, get a proposal from your installed **local Ollama** model, inspect the diff, and explicitly type `APPLY` to save it **only in a disposable copy**. There is no automatic modification of your original project, no autonomous tool execution, and no network service beyond `127.0.0.1:11434`.

On the Dell with Ollama running:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/mvp/assist.py --demo --build
```

The built-in demo asks Qwen 4B to fix the frozen C# compile-error fixture. **It shows the actual proposed diff first.** Type `APPLY` only if the change looks correct. The optional `--build` uses the existing immutable local M0.7 toolchain image in a rootless network-disabled Podman container for fixed .NET restore/build; for this demo it also runs the repaired app. A successful demo should print `Total: 15`. If Qwen returns an unusable suggestion, reject it; do not force success or modify the fixture.

### Automatic compiler- and acceptance-feedback correction (interactive)

When `--build` is requested for a C# file, a failed isolated **C# compilation** triggers a correction. With explicit `--run`, a compiled program that exits nonzero and emits recognizable `FAIL:` acceptance assertions can also trigger a correction. Up to **two automatic correction proposals** are permitted per session. Each proposal shows a new diff and requires another exact `APPLY` response. Corrections build on the *last approved disposable copy*, never the original or a failed copy in place. A successful build stops the loop; repeated compiler diagnostics or the two-correction limit also stop it.

For example:

```bash
python3 tools/mvp/assist.py --demo --build
```

If restore, the container image, Podman, or app execution fails without actual compiler diagnostics or recognizable failed-test assertions, the tool stops rather than guessing a repair. Each approved copy keeps its `change.patch` plus `result.json` with its parent run, model and model digest, source hashes, compiler diagnostics, failed-test assertions, and verification outcome. All history remains under ignored `artifacts/mvp/`. No model-generated command is ever run on the host. This is a controlled interactive feature, **not autonomous model qualification**.

### Manual retry of a previous run (still supported)

If a previously approved C# change fails to compile **or fails executable acceptance**, keep its run ID and run:

```bash
python3 tools/mvp/assist.py --retry <RUN_ID> --file Program.cs --run
```

The CLI rechecks the **existing disposable copy** inside rootless, offline Podman, supplies bounded compiler errors or genuine failed acceptance assertions to your local model, shows a NEW diff, and asks you to type `APPLY` again. For a failed acceptance run, use `--file <source-file>` and `--run`; optionally give `--task` to restate the original business objective. The pinned local model identity is preserved. It writes the new change only into **another** disposable copy; both the original project and the prior failed copy remain unchanged. After a successful build, `--run` runs the repaired sample inside the same isolated environment. A missing container image or other infrastructure failure stops the retry rather than giving Qwen invented compiler errors.

## Next challenge — real order-pricing business logic

The `benchmarks/fixtures/04-order-pricing/` project contains a small, multi-class
.NET 10 application with a defect that **compiles successfully** but computes
discounted sales tax incorrectly. Its fixed executable acceptance harness runs
11 independent checks, including a half-cent boundary that prevents rounding
taxable and exempt discounts separately. On the Dell, run:

```bash
python3 tools/mvp/assist.py --project benchmarks/fixtures/04-order-pricing --file PricingCalculator.cs --task "Fix SAVE10 tax: discount all merchandise, then tax only taxable items after their proportional discount; preserve cent rounding, shipping exclusions, signatures and validation." --model qwen3.5:4b --run
```

Review each proposed diff and type `APPLY` only if you approve it. The original
project and its acceptance oracle remain unchanged. `--run` uses the same fixed
rootless, network-disabled Podman restore/build/run commands as the demo.
The result must include `ORDER-PRICING ACCEPTANCE PASS` and
`11/11 checks passed`. If acceptance fails despite successful compilation, the tool captures bounded
failed assertions and offers up to two corrective proposals, **each needing a
new APPLY**. Non-test runtime failures remain blocked. See the fixture README.

#### Resume the failed order-pricing run

To retry the first real Qwen attempt against its historical frozen copy,
which compiled but passed only 5/10 checks:

```bash
python3 tools/mvp/assist.py --retry 20261119T032101Z-1cb9e2cf --file PricingCalculator.cs --task "Preserve the original pre-discount Subtotal, apply SAVE10 once to total merchandise, then compute tax on taxable merchandise after its share of the discount. Keep validation, shipping and rounding behavior." --model qwen3.5:4b --run
```

This reuses the **failed approved copy** as input, rereads live acceptance
failures, and asks for a new diff. The failed copy and the frozen fixture remain
unchanged. The 5/10 result is a real model outcome, not a qualification pass.

### Handling slow local Ollama completions

A Dell CPU may take longer than the earlier fixed 300-second socket timeout to
generate a **complete C# replacement**. The CLI now uses a 600-second default
**socket inactivity** limit for the completion request and accepts
`--inference-timeout 900` (valid range 30–1200 seconds) when the model is slow.
A timeout during the model catalog request is labeled separately. This is not a
total wall-clock deadline and is not proof the model is unhealthy.

For the stronger eleven-check order-pricing benchmark, use:

```bash
python3 tools/mvp/assist.py --project benchmarks/fixtures/04-order-pricing --file PricingCalculator.cs --task "Fix SAVE10 tax: apply the coupon to all merchandise once, round the order-wide discount once, tax only taxable merchandise after its proportional discount, and preserve subtotal, shipping, validation and public signatures." --model qwen3.5:4b --inference-timeout 900 --run
```

If the local server stalls, `ollama ps` shows currently loaded models, and
`ollama list` shows installed models. The CLI never applies an incomplete
response; it prints a phase-specific timeout message and leaves the
unmodified original and previously approved disposable copies intact.
No background retries, no remote-model fallback, and no changed Podman privileges.

### Focused compiler correction after a multi-file edit

A real Dell run completed the two-file checkout challenge with **9/9 passing
acceptance checks** after one failed C# build. Qwen's first
`DiscountPolicy.cs` proposal appended the exact non-code line
`--- END ---`, triggering `CS1022` and `CS0116`.
Both classes were unnecessarily regenerated in the correction round.

The assistant now removes **only that exact terminal marker**, and only when
it follows a closing brace in a C# model response. The cleanup is reported,
not hidden. No general rewrite, arbitrary Markdown stripping, source changes
to originals, or automatic approval is introduced.

If every actual compiler diagnostic names only a subset of the owner-selected
C# files, subsequent automatic corrections request replacements **only for
those implicated files**. Other previously approved classes are copied
unchanged into the next disposable workspace. One new diff and explicit
`APPLY` remain mandatory, and the **entire project** is built and tested again.
If compiler diagnostics refer to unknown/multiple files, all selected files
remain eligible; acceptance-test failures also retry the full selected set.
Saved `--retry` runs retain the original allowed file list but record precisely
which files were re-proposed on each correction.

These targeted changes address the actual **103.6-second unnecessary second
inference** seen in the successful Dell run. They are optimizations, not a
guarantee of a particular runtime or model accuracy.

### Faster and diagnosable local Qwen inference

A real two-file Dell attempt completed its `DiscountPolicy.cs` response but
then spent a long time on `CheckoutCalculator.cs` before returning
`Model returned incomplete output or attempted a tool call`. **No diff was
approved or staged.** This can happen when a thinking model exhausts its
completion-token budget; the old error did not expose the reason.

For **multi-file mode only**, the default Ollama OpenAI-compatible request now
uses `reasoning_effort: "none"` to suppress long internal thinking and
prioritize returning the full source file. You can choose
`--reasoning-effort auto` to restore the model's original thinking behavior.
Single-file mode keeps its previous default unless explicitly overridden.

The CLI also reports per-call generation elapsed time, completion-token usage
when Ollama supplies it, and distinguishes `finish_reason=length` from an
unapproved tool call or other unfinished output. **Truncated output is always
rejected**, and a failed second proposal never partially stages the first.

The latest multi-file checkout retry command is:

```bash
cd ~/CodingAssistant && git switch main && git pull --ff-only && python3 tools/mvp/assist.py --project benchmarks/fixtures/05-multifile-checkout --files DiscountPolicy.cs CheckoutCalculator.cs --task "Support MEMBER20 for members only, retain SAVE10 for everyone, apply discounts once to all merchandise with order-level rounding, and tax only taxable items after their proportional discount; preserve signatures and validations." --model qwen3.5:4b --reasoning-effort none --inference-timeout 900 --run
```

This reduces thinking overhead but may change model quality; the acceptance
checks remain the arbiter. It does not change security boundaries or proof
of qualification; a local Dell run must demonstrate success.

## Next milestone — bounded repository-aware multi-file editing

The MVP now has an explicit **2–3 file** mode (`--files`) for small C# changes
that genuinely span classes. The owner names every editable source file. For
each selected file, the local model receives its full current contents plus
bounded read-only neighboring C# context (including earlier proposals in the
same batch). Unselected neighbor files are never edited; the executable
`Program.cs` acceptance harness is excluded from automatic neighbor discovery.

On the Dell, use the new two-file checkout benchmark:

```bash
cd ~/CodingAssistant && git switch main && git pull --ff-only && python3 tools/mvp/assist.py --project benchmarks/fixtures/05-multifile-checkout --files DiscountPolicy.cs CheckoutCalculator.cs --task "Support MEMBER20 only for members, retain SAVE10 for everyone, apply coupons once to total merchandise and round the order-wide discount once, then tax only taxable merchandise after its proportional discount. Preserve validation, shipping exclusions and public signatures. Repair both selected classes." --model qwen3.5:4b --inference-timeout 900 --run
```

The separate model proposals appear together as **one combined diff**. The
entire batch needs one explicit `APPLY` before any file is edited, and edits
are made together only to a **new disposable project copy**. If the second
model call times out or you reject the combined diff, no batch is staged.
The same fixed rootless/no-network Podman build and executable acceptance
verification is used. Build or recognizable test failures can trigger at most
two additional batch proposals with fresh approval each time. A saved
multi-file run can be resumed via `--retry RUN_ID --model ... --run`.

`05-multifile-checkout` contains two deliberate defects in separate classes:
missing member-only `MEMBER20` support and tax incorrectly computed before a
coupon. Its independent executable contract has **9 checks**.
Deterministic GitHub CI proves that the frozen fixture fails and a known-good
two-file correction passes 9/9. This is **not** proof that Qwen will pass it
until the real Dell run is observed.

**Current limits:** only existing owner-selected source files, 2–3 files per
batch, no new-file generation, no Git commits/merges, no general autonomous
file selection. Single-file `--file` and all earlier behavior remain available.

For your own project (one source file at a time):

```bash
python3 tools/mvp/assist.py --project /path/to/project --file Program.cs --task "Fix the null handling"
```

The workflow copies selected non-secret source/project files into `artifacts/mvp/<run>/project/` (Git ignored), writes the approved replacement there, and saves `change.patch` alongside it. It does not copy Git history, `.env`, `appsettings.json`, dependencies, build outputs or symlinks. Only the explicitly selected file content and task are sent to Ollama. Add `--build` for a Linux-only, fixed offline .NET compile check when a single top-level `.csproj` is present; add `--run` to also execute that project's approved disposable copy inside the same restricted Podman container. No code is merged, committed, or pushed.

**Deliberate shortcut:** this interactive MVP's proposal stage uses Ollama's local OpenAI-compatible API **directly**; it does not start an OpenCode agent. The already validated isolated OpenCode work remains in `tools/m0/`, and the later autonomous workflow will reintegrate it. This first command is meant to produce a useful, reviewable edit now—not claim M0 qualification or production-grade autonomous coding.

## M0 qualification exit / M1 read-only kickoff

The frozen M0 model benchmark on the Dell reached **9/9 verified**.
Independent M0.18 review reported nine fresh isolated evaluator rechecks
`EVIDENCE_PASS` and **QUALIFIED**. The benchmark and append-only audit
sidecars remain local (Git-ignored). For the exact review limitations see
[the independent audit contract](docs/milestones/m0/M0_INDEPENDENT_EVIDENCE_AUDIT.md)
and [current M0 status](docs/milestones/m0/M0_STATUS.md).

**M1 does not yet authorize autonomous coding.** First measure the local
Gateway and Node compatibility without installing or starting anything:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/discovery.py
```

The current OpenClaw Gateway needs patched Node 24/26; the Dell's
previously reported Node 22 is not compatible. A `PREREQUISITES_BLOCKED`
report is expected and safe; we will decide whether to use a separate
rootless Gateway runtime rather than modifying the working M0 toolchain.
See [M1 read-only discovery](docs/milestones/m1/M1_GATEWAY_DISCOVERY.md).

### M1.0 Dell findings and M1.1 isolated Gateway preflight

The Dell's version-only discovery found host Node `22.22.1` (below
OpenClaw's supported runtime), no host OpenClaw, and working Podman
`5.7.0`. We **do not** replace host Node or install OpenClaw globally.
The next M1 check uses the official pinned Gateway image **only** for
an isolated, network-disabled runtime/version check:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/gateway_image_probe.py --prepare
```

The explicit `--prepare` downloads one versioned official GHCR image
into the rootless user image store, not the host's Node installation.
No Gateway, ACP, Ollama or coding session runs. See
[M1 discovery and safety boundaries](docs/milestones/m1/M1_GATEWAY_DISCOVERY.md).

### M1.1 verified official Gateway runtime / M1.2 next check

Dell M1.1 passed with OpenClaw `2026.11.5` and patched Node
`24.22.1` inside rootless Podman; host Node 22 and host OpenCode
were unchanged. The next gate **temporarily starts a real Gateway**
in a no-network, no-mount, loopback-only container and verifies
its documented HTTP health endpoints, then destroys the guest:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/gateway_loopback_probe.py
```

No ACP agent, model, cloud AI, Git operation or host source is involved.
This is not yet a production Gateway, an approved coding workflow or
Windows M1 qualification. See `docs/milestones/m1/M1_GATEWAY_DISCOVERY.md`.

### M1.2 Gateway ready; M1.3 ACPX packaging inventory

Dell M1.2 passed all three real loopback health endpoints with a
temporary, isolated Gateway and verified container cleanup.
The next check inspects whether the official version-pinned image
actually includes the optional ACPX plugin and its dependencies:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/acpx_image_inventory.py
```

This is an **offline static image inspection**; no Gateway/ACP session,
model, project files, package install or network access. A missing
optional plugin is a discovery outcome, **not** M1 qualification.
See [M1 discovery and safety boundaries](docs/milestones/m1/M1_GATEWAY_DISCOVERY.md).

### M1.3 finding: ACPX is not bundled; M1.4 pinned build

Dell's offline image inventory confirmed `NOT_BUNDLED`: the normal
OpenClaw `2026.11.5` image starts correctly but lacks ACPX.
Our next **explicit opt-in** step builds a new plugin-enabled image
from the exact reviewed upstream release commit, not the moving `main`:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/acpx_source_image.py --prepare
```

**This operation downloads public GitHub source and build dependencies**
and executes upstream build scripts in rootless Podman. It does not
install host Node, use any paid AI endpoint, modify the original verified
OpenClaw image, or run a model or coding agent. Build logs remain local.
All post-build checks run in separate *offline* containers.
Even `ACPX_IMAGE_PACKAGED_PASS` means packaging only, not ACP readiness.
See [M1 Gateway/ACPX plan](docs/milestones/m1/M1_GATEWAY_DISCOVERY.md).

### M1.4 packaged ACPX; M1.5 verify real plugin registration

The Dell successfully built an ACPX-enabled OpenClaw image from
`v2026.11.5`; **M1.4 ACPX_IMAGE_PACKAGED_PASS**. The next gate
temporarily starts that exact verified image with no network, host
mounts, or port publication. It checks the three Gateway health
endpoints and the ACPX plugin's lazy-registration signal:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/acpx_gateway_activation_probe.py
```

No coding agent, ACP session, Ollama request, cloud provider or host
source file is involved. This is plugin activation only, **not**
Gateway-to-OpenCode functional qualification. See
[the M1 Gateway and ACPX plan](docs/milestones/m1/M1_GATEWAY_DISCOVERY.md).

### M1.5 Gateway ACPX activation GREEN; read-only adapter discovery next

M1.5 passed on the Dell: real Gateway health 200, plugin's own lazy
backend registration observed, and disposable container removed. No
ACP session or model ran. The next test queries a **read-only official
Gateway RPC** for the actual OpenCode adapter installation status and
cross-checks the pinned local agent registry:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/acpx_opencode_rpc_probe.py
```

No `npx` download fallback, model inference, agent spawn, host project,
or published port is permitted. A missing OpenCode adapter is a useful
result, **not** an ACP session PASS. See
[the M1 integration gates](docs/milestones/m1/M1_GATEWAY_DISCOVERY.md).

### M1.6 Gateway/ACPX metadata GREEN; M1.7 offline OpenCode integration

The Dell's real Gateway→ACPX read-only RPC passed; both ACPX and its
independent registry found the OpenCode adapter but not the executable
within the gateway image. Our already-qualified M0 image includes
OpenCode **2.3.0**, so we can copy that runtime into a third local image
without downloads or modifying the host:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/acpx_opencode_image_probe.py --prepare
```

The opt-in operation builds entirely from local immutable Podman images
with `--network=none --pull=never`. It only runs CLI help/version,
ACPX registry inspection and a read-only authenticated Gateway metadata
request in temporary sealed containers. **No ACP session, model inference,
agent action or host project access is authorized.**
See [M1 gated integration](docs/milestones/m1/M1_GATEWAY_DISCOVERY.md).

### M1.7 installed OpenCode GREEN; M1.8 ACP initialize next

The Dell composed the no-network OpenCode 2.3.0 + ACPX Gateway image.
Both the pinned ACPX registry and the real Gateway RPC now report the
OpenCode executable as `installed`. The next test uses **the actual
ACPX runtime** to start `opencode acp`, perform the ACP `initialize`
request and negotiate the protocol version, then stop the child:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/acpx_initialize_probe.py
```

This executes in a disposable rootless/no-network/no-host-workspace
container. It never requests an ACP coding session or sends a prompt;
no model, Ollama or cloud endpoint is involved. A passing initialization
is **not** approval to edit projects; see
[the M1 integration gates](docs/milestones/m1/M1_GATEWAY_DISCOVERY.md).

### M1.8 ACP handshake GREEN; M1.9 adversarial OS boundaries next

Owner's Dell verified the **real ACPX → OpenCode ACP `initialize`**
handshake, negotiated protocol `1`, and removed the temporary guest.
M1.8 is GREEN but Gateway-owned coding sessions remain disabled.
Before granting any such session, run the twelve negative OS-boundary
checks against the exact immutable local image:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/os_negative_boundary_probe.py
```

This executes file/network/privilege **denial attempts in a disposable
non-root, no-network, no-host-mount, read-only Podman guest**. It does
not invoke a model or access your source files. Any failed denial or
container cleanup blocks M1. The twelve checks are not complete M1
security qualification: approval-scoped worktrees, Git remotes and
child-process delegation still require later gates.

### M1.9: 12/12 negative security tests GREEN — M1.10 writable fixture next

The Dell's real rootless Podman test denied all 12 attacks, including
child-process attempts. The next gate verifies that the **only**
writable host mount can be an approved, freshly generated disposable
project, with independent host-side checks of its unmounted sibling:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/scoped_worktree_probe.py
```

No real repository, `.git`, host secrets, Ollama, Gateway coding
session or model is mounted or executed. Both the guest and the temporary
fixture must be removed. This does not approve a real coding run; see
[M1 security limits](docs/SECURITY.md).

### M1.11 — Gateway-owned ACPX diagnostic (model-free)

M1.9's 12/12 OS negatives passed on Dell. M1.10 adds an independently
gated disposable scoped-worktree test. The next probe exercises the
Gateway's own ACP backend doctor in the same sealed image:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/gateway_acp_doctor_probe.py
```

This may create temporary Gateway session bookkeeping, but does not
ask for an ACP coding session, prompt, Ollama or project access.
Both provider and host network are disabled. The diagnostic must
return a strict real ACPX/OpenCode protocol-1 result or fail closed.
See [M1 status](docs/milestones/m1/M1_STATUS.md).

### M1.11: diagnose Gateway ACP doctor CLI failure safely

Owner Dell verified the Gateway healthy on all three endpoints, but
the fixed Gateway-owned `/acp doctor` command returned a nonzero
exit. Container cleanup passed; M1.11 is still **BLOCKED**.
The updated probe records only a classified failure category and
exit code, never raw token-bearing logs or CLI output:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/gateway_acp_doctor_probe.py
```

Do not enable networking, cloud models, host worktrees or unrestricted
adapter downloads to bypass this issue.

### M1.11 — correct Gateway-owned ACP doctor without CLI slash commands

The old `agent --message '/acp doctor'` route returned a nonzero exit
despite healthy Gateway endpoints. The pinned CLI source warns that
slash commands in CLI agent turns may bypass command handling and
fall into ordinary agent execution. We now use a tiny authenticated
Gateway RPC diagnostic plugin, layered offline onto the qualified
M1.7 image. No source checkout, host Node, model, cloud, or Ollama
configuration changes are required:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/gateway_backend_rpc_probe.py --prepare
```

Only an exact no-parameters `operator.read` diagnostic may call the
Gateway-registered ACPX backend's `doctor()`. A valid response must
prove ACP protocol 1; invalid/absent output remains **BLOCKED**.
All runtime operations remain rootless, no-network, no-host-mount
and removed after use. M1 autonomous coding is **not** enabled.

### M1.11 Dell GREEN; M1.12 first approved real Gateway coding turn

M1.11 `GATEWAY_OWNED_ACP_DOCTOR_PASS` is now real owner-verified Dell evidence.
The next `M1.12` slice uses a **fixed disposable C# repair fixture** only:
Gateway calls ACPX/OpenCode with pinned local Qwen through a private Unix
broker, then independent offline .NET verification. It requires exact plan
hash approval and is not general-purpose repo access. After its PR is merged
and CI GREEN, run on Dell:

```bash
cd ~/CodingAssistant && git switch main && git pull --ff-only && python3 tools/m1/approved_gateway_coding.py --prepare
```

After reviewing the fixed disposable task, **copy and paste the entire
`APPROVE <full 64-character plan hash>` line printed by the tool**.
Typing `APPROVE` alone intentionally results in `NOT_APPROVED` and starts
no coding session. Press Enter to decline. The exact plan hash may change
after a runner/image update, so always use the currently printed line.
A mocked CI success is **not** a real M1.12 runtime pass.
See [M1 current status](docs/milestones/m1/M1_STATUS.md).

## Quick start: safe checks

Requires Python 3.10+ and a running Ollama instance. These checks do not install software or launch an autonomous coding agent.

On Linux:
```bash
python3 -m unittest discover -s tests -v
python3 tools/m0/preflight.py --model qwen3.5:4b
python3 tools/m0/inference_probe.py --model qwen3.5:4b
```

On Windows (PowerShell):
```powershell
py -3 -m unittest discover -s tests -v
py -3 tools/m0/preflight.py --model qwen3.5:9b
py -3 tools/m0/inference_probe.py --model qwen3.5:9b
```

Local results appear under `artifacts/m0/` (ignored by Git). Don't commit machine inventories, model execution logs, secrets, or credentials.

## Roadmap

| Milestone | Description | Status |
| --- | --- | --- |
| M0 | Host inventory, Ollama/OpenCode model feasibility, repeatable 3×3 benchmarks | GREEN on Dell; Windows separate gate |
| M1 | OpenClaw → ACP → OpenCode, externally enforced security boundary and approvals | YELLOW — M1.11 Gateway/ACPX doctor GREEN on Dell; approved coding turn unverified |
| M2 | ASP.NET Core API, auth, SQLite, state machine, reconciliation | NOT STARTED |
| M3 | React Mission Control, SignalR, supervision and evidence UI | NOT STARTED |

## M0 tools

- `tools/m0/preflight.py`: read-only host and Ollama inventory
- `tools/m0/inference_probe.py`: one local tool-call probe
- `tools/m0/benchmark.py`: **opt-in** three-task, three-repeat OpenCode runner
- `tools/m0/qualify.py`: evidence-based primary-model acceptance
- `benchmarks/fixtures/`: disposable .NET and React source inputs
- `benchmarks/acceptance/`: independent acceptance verification
- `docs/`: architecture progress, security and operations

**Warning:** The M0 benchmark has no built-in OS-enforced sandbox. It must only run in a separately isolated disposable environment. `--acknowledge-unisolated-m0-risk` acknowledges this; it does not make execution safe. See [security guidance](docs/SECURITY.md).

## Approved constraints

One active managed task initially; plan approval bound to version/hash; untrusted coding only after independent OS-enforced restrictions; evidence-based verification; no cloud AI requirement. Windows and Linux must pass their own acceptance gates before claiming support. GitHub operations for development of this repository may be performed under the owner's Nov 18, 2026 authorization; the **product's** future autonomous agents still require scope-bound approval for remote Git operations.

## Next Dell check — OpenCode model discovery

After the initial Dell prerequisites and Ollama tool-call probe pass, update your clone and run:

```bash
cd ~/CodingAssistant
git pull --ff-only
python3 tools/m0/opencode_probe.py --model qwen3.5:4b
```

The probe only checks whether OpenCode can **discover** your locally installed Qwen model. It does not ask an agent to write code, and it does not turn M0 GREEN. See [M0.3 discovery instructions](docs/milestones/m0/M0_OPENCODE_DISCOVERY.md).

## M0.4 — rootless isolation preflight (Dell)

Model discovery passed on the Dell (owner-reported). **Before running any model-generated code**, [check Podman rootless isolation](docs/milestones/m0/M0_ISOLATION.md). This is a negative-test preflight, not full M1 security authorization.

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m0/sandbox_probe.py
```

If Podman or its container image is not yet installed, follow the one-time setup instructions in the linked document. No agent executes during this test.

## M0.5 — allowlisted local Ollama bridge feasibility

The Dell passed M0.4's seven rootless Podman isolation checks (owner-provided evidence). Next, use the [M0.5 local inference IPC preflight](docs/milestones/m0/M0_OLLAMA_BRIDGE.md) to prove a network-disabled container can reach **only** a local, read-only Ollama metadata broker via a private Unix socket. This still doesn't run OpenCode or generated code:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m0/bridge_probe.py
```

**M0 remains YELLOW.** A passing broker preflight is not an approved autonomous coding run.

## M0.6 — pinned inference inside the isolated Dell container

M0.5's seven broker checks and loopback were **reported PASS on the Dell**. The next step is a single bounded, model-pinned Ollama inference call over container-local HTTP → private Unix socket; it is **not** OpenCode execution and does not run AI-generated code. See [M0.6 instructions](docs/milestones/m0/M0_PINNED_INFERENCE.md).

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m0/inference_transport_probe.py --model qwen3.5:4b
```

M0 remains **YELLOW** until independent safe coding-evaluation evidence is available.

## M0.7 — offline development toolchain image (Dell)

M0.6 **isolated, model-pinned inference PASS** was reported on the Dell with all eight checks. Next, verify that OpenCode, .NET 10, Node and Git can **start without networking** inside an isolated container. The toolchain build intentionally downloads official dependencies, then executes its checks with `--network=none`. No coding agent or model call occurs.

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m0/runtime_image_probe.py --build
```

Details and expected results: [M0.7 runtime image](docs/milestones/m0/M0_OFFLINE_RUNTIME.md). **M0 remains YELLOW** pending full safe coding and model qualification.
