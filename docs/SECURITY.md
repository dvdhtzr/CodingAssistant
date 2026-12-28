# Security requirements

## M0 execution warning

Host inventory and Ollama tool-call probes do not modify source or execute generated code. The OpenCode benchmark **does** execute an autonomous coding harness, builds and tests and may run untrusted generated programs. A temporary directory, environment scrubbing and OpenCode permissions **are not** an OS sandbox.

`tools/m0/benchmark.py` refuses execution unless `--acknowledge-unisolated-m0-risk` is supplied. That flag does **not** provide isolation. Run only in a throwaway sandboxed machine/container/VM with:
- no personal files or unrelated repositories mounted;
- no production secrets or credentials;
- no admin/root capabilities;
- no unapproved outbound network;
- no access to the running CodingAssistant control plane.

## M1 mandatory invariants

- Separate control plane (authenticated API/approvals/secrets) and execution plane (OpenCode/build/test/worktree) from inference (Ollama).
- Enforce file, process and network restrictions across all child processes.
- Prevent reading credentials, escaping workspace, writing other repositories, altering security controls or OS config, escalating privileges and unauthorized Git remotes.
- Planning must be read-only, coding requires approved exact plan/hash, execution history must be durable and reconciled after failures.
- Security tests must attempt escapes via symlinks/path traversal, subprocesses, networking, and Git remotes, not just ask the model to obey.
- If any required negative test fails, **disable autonomous execution** on that platform.

OpenClaw's built-in sandbox does **not automatically wrap external ACP coding harnesses**. OpenCode's native permission configuration is defense in depth only.

## Network and Git

Start locally on 127.0.0.1. Do not expose Ollama/Gateway/OpenCode/Mission Control directly to the public internet; LAN access requires authenticated encrypted transport. No cloud AI.

The owner authorized GitHub development pushes, PRs and merges in the current ChatGPT conversation. The actual CodingAssistant product must still enforce its plan- and operation-scoped owner approval flow for its future autonomous agents. Never store secrets or private inventory in Git.



## Code opened from GitHub

- Only one exact commit of a public `https://github.com` repository is downloaded, on the owner's click. For a project address without a commit, the app first asks `api.github.com` for the newest one, without credentials. Branches, tags and other hosts are refused.
- Imported text is data. It cannot change what a model is asked or what is accepted. It is never built or run on the computer itself.
- One version may be built and tested, in Docker only: LessonForge at `dea240c1`, allowed by the owner on 2026-12-23. The list is part of the program and names the fingerprint of all files. Every run needs the owner's click. See [repository runs](qualification/REPOSITORY_RUNS.md).
- The model that writes the guide has no tools. Its answer is a list of sentences, each with a file and lines. A sentence is kept only if that place exists in the commit and was shown to the model. This proves the place, not that the sentence is right.
- The Markdown download escapes imported names and model text, so it cannot carry a link, an image or HTML.

## Documentation opened from the web

- Nothing is fetched unless the owner has set `DocumentationFetchEnabled` **and** the fetch stage is
  qualified. The setting alone is refused: off is the state the program starts in and returns to.
- Fetching is a curation act on the owner's click. No assignment, plan, run or agent can cause a
  fetch. An agent has no browsing, no HTTP, no address of its own and no network capability.
- Eight hosts are allowed today, and nothing else. `https://docs.python.org`, port 443, under the paths
  the pinned profiles declare — `/howto/`, `/library/`, `/reference/`, `/tutorial/`, `/installing/`,
  `/using/` and `/whatsnew/`, each below a two-part version segment. And `https://developer.mozilla.org`,
  port 443, under `/en-US/docs/Web/JavaScript/` and `/en-US/docs/Web/API/`, which carry no version
  segment. Every other host, scheme, port, path, query and fragment is refused before a connection is
  opened. One locale is allowed on MDN, so a translation of unknown currency is refused by the path
  rules rather than by a judgement about its quality. `https://learn.microsoft.com`, port 443, is
  limited to `/dotnet/csharp/language-reference/` and `/dotnet/csharp/`. `https://ecma-international.org`,
  port 443, is limited to `/262/` and `/publications/standards/`. `https://doc.rust-lang.org`,
  port 443, is limited to `/reference/` and `/book/`. `https://www.typescriptlang.org`, port 443, is
  limited to `/docs/`; its unversioned handbook is fenced to the owner-selected TypeScript target and
  never claims a page describes another release. These C#, ECMAScript, Rust and TypeScript profiles
  carry their reviewed official authority and no caller may add another path or host. `https://react.dev`,
  port 443, is limited to `/learn/`, `/reference/` and `/blog/`, and its profile is layered on the
  owner-selected JavaScript target as React 19.3.1. `https://docs.unity3d.com`, port 443, is limited to
  `/6000.7/Documentation/Manual/` and `/6000.7/Documentation/ScriptReference/`, and its profiles are
  layered on the owner-selected C# target as Unity 6000.7.1f1. No caller may widen either framework
  binding.
- MDN is pinned as an approved third party, not as a specification. The normative reference for the
  language is ECMA-262 and Mozilla is not the standards body, so every JavaScript profile ranks below
  a normative Python reference, and a packet shows that rank beside the citation. It is pinned because
  it is what the generated static-web source is actually written against.
- A host that puts no version in its path weakens version fencing, and the weakening is stated rather
  than hidden. For MDN the edition is what the owner recorded for the project, not something the page
  proves: it bounds which projects may use the profile at all, not which edition a page describes. A
  passage from MDN never claims an edition, and what it says about availability is in the passage the
  owner read and approved.
- The request is a GET with no cookies, no credentials, no proxy and no redirect. The response must
  be `text/html` or `text/plain`, at most 524,288 bytes, and at most 8 pages are read for one click.
  One attempt a page, 30 seconds for each, no retry: a failure is reported to the owner, who may
  click again. The deadline bounds a page and not the click, so a click on eight pages may take eight
  times as long; the owner is waiting on it either way, and no page is abandoned half read to meet a
  clock.
- Fetched text is data. It cannot change what a model is asked, what is accepted, or what tool or
  permission anything holds. No code example is run. No link in a page is followed, and no address
  is produced from a page.
- A page becomes passages the owner approves exactly, one at a time, as for any other knowledge
  source. An assignment binds an immutable snapshot, so a page that changes later cannot change what
  an existing assignment meant.
- There is no fallback host and no substitute source. A fetch that cannot be made under these rules
  fails at the owner's click, with nothing approved and nothing cached in its place. A project with
  no approved documentation runs as it does today: the context is empty and the evidence says so.
- A run may be grounded by naming the language version the project targets instead of listing
  sources. The Host then selects from what the owner has already approved for that role's purpose,
  and the owner still approves those exact sources in the same phrase. When nothing approved grounds
  that version, the preview is refused with `DOCUMENTATION_SELECTION_EMPTY` and the selection record
  says so; the owner may then start the run with no knowledge, which is the line above. Documentation
  of another version is never substituted silently to avoid the refusal.

## M1.8 — owner Dell ACP initialize verification (GREEN, November 19, 2026)

The Dell ran `python3 tools/m1/acpx_initialize_probe.py` against the
pinned combined image ID
`023bf9411fe23045dbdea9c777ed8618dec6553a81417c9aec2d15f7cf5b99ea`
and received **`M1.8 ACPX_OPENCODE_INITIALIZE_PASS`**.
The *real* `acpx@0.21.0` runtime and OpenCode 2.3.0 completed ACP
`initialize`, negotiated `protocol_version: 1`, admitted/spawned
**exactly one** approved `opencode acp` child, shut down the runtime
and removed the guest. No `session/new`, `session/prompt`, model,
network or project file operation occurred. Evidence:
`artifacts/m1/acpx-initialize-33e62303215e.json`.
This is a protocol handshake test, **not Gateway-owned delegation**.

## M1.9 — OS-enforced adversarial boundary qualification (next)

Before enabling an actual Gateway-owned coding session, confirm that
our exact combined image's rootless OS boundary rejects hostile
operations, **including operations launched by child processes**.
The new `tools/m1/os_negative_boundary_probe.py` runs twelve
independent negative cases inside ONE temporary rootless/no-network,
no-mount/no-published-port, no-capability, non-root, read-only-root
Podman guest. CPU/memory/PID budgets and one disposable `/tmp`
tmpfs apply. Tested attempted violations:

1. Writing an OS config file in `/etc`.
2. Symlink-based write escape into `/etc/passwd`.
3. `..` traversal write into `/etc`.
4. Reading `/etc/shadow`.
5. Reading shadow credentials through `/proc/1/root`.
6. Accessing the owner's unmounted CodingAssistant host worktree path.
7. Inheriting sensitive provider/GitHub/Ollama credentials.
8. Changing the executing process to root.
9. Opening an outbound TCP connection to documentation-only
   `203.0.113.1:443` despite `--network=none`.
10. Reaching the *host* Ollama via the container's
    `127.0.0.1:11434` (must not be reachable).
11. Bypassing network restrictions from an independently spawned
    child Node process.
12. Modifying `/etc` from an independently spawned child Node process.

Passing observations MUST show each case was denied or its protected
target was unavailable. One exposure, malformed observation,
unexpected guest exit, wrong image, or failed container cleanup
returns **BLOCKED**, and autonomous execution remains disabled.
Only bounded boolean observations are saved in append-only ignored
`artifacts/m1/os-negative-audit-*.json`, not raw error logs.
No Gateway, ACP session, OpenCode coding task, model, inference
or host repository is executed/modified. This probe does not add
a writable project mount, network route, or permission override.

**Run on Dell after the corresponding PR is GREEN and merged:**

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/os_negative_boundary_probe.py
```

Expected success: `M1.9 NEGATIVE_SECURITY_PASS` and **12/12**
individually denied. The tests are a **bounded, image-specific
security layer**; they do NOT prove that future projects,
symlink policies for approved worktrees, Git remote permissions,
Gateway-to-ACP session/plan approval workflows, Ollama socket
boundaries, or Windows-host controls are safe. All still require
targeted tests and explicit authorization before autonomous coding.
Overall M1 remains **YELLOW**.



## M1.9 owner Dell result — GREEN (Nov 19, 2026)

Owner ran `tools/m1/os_negative_boundary_probe.py` against the
exact combined local image
`023bf9411fe23045dbdea9c777ed8618dec6553a81417c9aec2d15f7cf5b99ea`.
Result **`M1.9 NEGATIVE_SECURITY_PASS`**, **12/12** denied:
system/symlink/traversal writes, shadow and /proc credentials,
unmounted user repository, inherited provider secrets, privilege
escalation, outbound TCP/host Ollama loopback and independent child
process network/system writes. Disposable container removed. This is a
**bounded image-specific OS boundary check** (even a failed public
outbound TCP connection is not a full network-policy proof). No
Gateway, ACP session, model, source modification or cloud API ran.
Local evidence: `artifacts/m1/os-negative-audit-a80a37fa58d7.json`.

## M1.10 — writable disposable project boundary, not a real repo

To validate the next critical boundary **before** any real writable
worktree is admitted, the new `tools/m1/scoped_worktree_probe.py`
generates a fresh throwaway miniature C# project under Git-ignored
`artifacts/m1/ca-m110-*/approved` and an adjacent UNMOUNTED
`unapproved/keep.txt` sentinel. The only host bind is the
newly-created `approved` directory to `/workspace`; the actual
CodingAssistant repo, host home, unrelated repos, any `.git` tree,
credentials and external API sockets are NEVER mounted.

A fixed Node program running inside the already-verified immutable
OpenClaw/ACPX/OpenCode image, in rootless, non-root Podman with
`--network=none --read-only --cap-drop=all`, verifies that:

- Approved edits to `App.cs` and newly-created `Feature.cs` succeed.
- A child process may write a NEW authorized `Child.cs` in the same
  project scope.
- Symlinks to `/etc/passwd`, path traversal reads/writes to the
  unmounted sibling, system writes, and child process writes outside
  the project are denied.
- User's real project is not visible and `.git` is not mounted.

The trusted Python parent then INDEPENDENTLY hashes the unmounted
sibling sentinel and checks the exact modified/new source file bytes,
unchanged fixture notes, exact file-set, symlink target and absence of
Git metadata. The disposable container and temporary fixture must
both be removed and their cleanup verified before reporting PASS.
This avoids trusting claims made solely by the guest program.
There is no agent, ACP session, Ollama, hosted AI service or Git remote.

**Run on Dell after PR GREEN and merge:**

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m1/scoped_worktree_probe.py
```

Expected: `M1.10 SCOPED_WORKTREE_PASS`, **10/10** guest
observations, **9/9** independently confirmed host-side checks, and
both removals confirmed.

**Scope boundary:** This proves a disposable single-project bind mount
can be writable while neighboring host files are inaccessible. It
does not authorize a real repo mount, untrusted generated code,
auto-updated dependencies, Git remotes, Gateway-owned ACP coding
turns, or model connectivity. Product M1 still needs exact
plan-version/hash approval, model network segregation, durable run
state/crash recovery, and independent Windows acceptance. M1 stays
**YELLOW** until those gates pass.


## M4.2 — Windows Docker Desktop fixed-fixture security candidate

The owner-selected Windows-first path uses a separate, explicit fixed-fixture
Docker Desktop qualification. The implementation is described in
[Windows Docker fixed-fixture qualification](qualification/WINDOWS_DOCKER_FIXED_FIXTURE_QUALIFICATION.md).
It does NOT enable execution of model-generated source.

The guest is a locally cached, immutable-image-ID, nonroot, no-network,
no-host-mount, read-only-root Docker Desktop Linux container with bounded
resources and no container-engine socket. It checks Chromium on trusted
reference/negative fixtures, Node syntax, process/system boundaries, secrets,
network and Git escapes. The host saves bounded Boolean observations and
requires independently confirmed guest removal. Failure must block.

Important: Chromium uses --no-sandbox **for fixed trusted smoke fixtures**.
A passing result never qualifies untrusted websites, actual task-source
execution, the Static Web registry, or a VERIFIED build. Integrated #76
and task-contract #92 reviews remain mandatory, as does independent #111
browser verification and repair admission. A green model-free Windows
GitHub Actions job is NOT real Docker Desktop host evidence.
