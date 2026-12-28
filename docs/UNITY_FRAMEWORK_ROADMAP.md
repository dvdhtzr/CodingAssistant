# Unity framework roadmap

**Status:** U0 approved; U1–U6 implemented. This document adds no network
capability, no runtime profile and no execution authority.

## Goal

Add governed Unity expertise to CodingAssistant so a project can declare an exact Unity version,
retrieve approved official Unity documentation through the existing RAG path, cite the passages
that influenced a response and refuse stale, missing or mismatched Unity knowledge.

Unity is a framework and editor/toolchain identity layered over a C# language target. It is not a
new programming language. Unity retrieval must therefore bind both identities:

```text
C# target + Unity target + approved Unity documentation snapshot
```

The plan has two deliberately separate tracks:

1. **RAG expertise**, which can finish while execution remains closed.
2. **Unity build/runtime qualification**, which is optional, separately reviewed and does not begin
   merely because Unity documentation support exists.

## Milestones

### U0 — Scope and owner approval

Confirm the first supported Unity release family, the exact official documentation families and the
knowledge purposes allowed for Unity. The initial scope should be narrow: Unity Manual, Unity
Scripting API and only explicitly approved Unity package documentation.

Decide whether package documentation is a separate profile or a later slice. Do not use an implicit
“latest” release, community pages, Asset Store content or arbitrary package URLs.

**Exit evidence:** an owner-approved scope note naming the Unity version range, profile families,
authority, license handling and unsupported cases.

**Decision recorded:** Unity 6.x; official Unity Manual and Scripting API only; C# is required;
package documentation is deferred; build and runtime support are deferred.

### U1 — Host-owned Unity target contract

Extend the existing framework target contract with `Unity`, while keeping C# as the required
language target. Add deterministic Unity version parsing and comparison, canonical version formatting,
target revisioning and a binding digest.

Refuse:

- a Unity framework target without a C# target;
- malformed, preview or unapproved Unity versions;
- a model-supplied or silently substituted version;
- a changed or stale framework target; and
- a Unity target that is not present in the authenticated project contract.

**Exit evidence:** domain tests for valid versions, range checks, C# pairing, mutation, stale grants,
version substitution and digest changes.

**Status:** implemented. Stable Unity 6 editor versions use the explicit `6000.<stream>.<patch>f<build>`
form, are layered only over C#, and participate in the existing project revision and framework digest
bindings. Preview, legacy, implicit and malformed versions are refused.

### U2 — Read-only official Unity registry

Add repository-owned profiles for the approved Unity documentation families. Each profile must bind
exact host/path rules, version behavior, authority, content type, license, parser/chunker versions,
fetch limits and registry digest.

The registry must remain read-only at runtime. A Unity profile must not make fetching available and
must not permit a caller, model or document to add a host, path or package source.

**Exit evidence:** registry tests for exact host, HTTPS, port, path, query, fragment, locale,
version, authority and framework/language pairing, including refusal tests.

**Status:** implemented and explicitly re-bound by owner approval to Unity `6000.7.1f1`. The
registry contains only the English Unity 6.7 Manual and Scripting API profiles at
`docs.unity3d.com/6000.7`; package documentation and localized paths are not admitted. The frozen
corpus binds the resulting registry digest. The offline snapshot/cache itself remains an owner-
provided artifact; this change does not fetch or refresh it.

### U3 — Frozen Unity corpus and offline snapshot binding

Add representative Unity cases to the frozen evaluation corpus:

- MonoBehaviour lifecycle/API lookup;
- serialized fields and Inspector behavior;
- scene and prefab concepts;
- version-specific API behavior;
- package/API lookup where explicitly approved;
- deprecated or obsolete API;
- ambiguous or conflicting terminology;
- prompt-injection-bearing documentation;
- missing and unanswerable questions; and
- a query that must refuse a Unity-version substitution.

Bind every case to an immutable approved snapshot, exact Unity target, profile digest, chunk digest,
authority and citation offsets. Existing offline retrieval must continue to work with fetching off.

**Exit evidence:** corpus completeness, snapshot immutability, provenance, refusal and deterministic
evaluation tests.

**Status:** implemented. Revision 7 re-binds the 8 Unity cases to the owner-approved `6000.7.1f1`
framework target while retaining Manual/API lookup, exact identifiers,
version-specific behavior, deprecated and ambiguous guidance, injection-bearing text, missing
documentation and unanswerable behavior. Unity cases bind C# 12, the exact `6000.7.1f1` framework
target and the approved Unity profile family. Offline manifest tests verify exact profile, path,
content, parser/chunker and framework-version binding. No network refresh is implied.

### U4 — Unity-aware retrieval and role packets

Route Unity requests through the existing retrieval pipeline. Keep C# language sources and Unity
framework sources distinct in packets and citations. Preserve role budgets and make the packet say
when the answer proceeds without sufficient Unity knowledge.

The model may explain Unity documentation; it may not choose the Unity version, alter project policy,
grant tools or authorize execution.

**Exit evidence:** model-free tests for exact Unity API retrieval, C#/Unity separation, citation
binding, cross-version refusal, prompt injection, revocation and durable influence evidence.

**Status:** Implemented. Retrieval diagnostics now carry the host-owned framework and exact editor
version alongside the language target, role evidence records those bounded fields, and the workstation
shows them without exposing retrieved text. Focused tests cover Unity profile selection, C# versus
Unity filtering, exact Unity packet citation metadata and the existing refusal/binding contracts.

### U5 — Workflow and console integration

Expose Unity as a host-owned framework choice on the project contract and show the selected Unity
target, profile, snapshot, authority, citations and refusal state in the existing workstation shell.

Diagnostics remain bounded: no raw prompts, model responses, secrets, hidden expectations or
unbounded documentation text. The React UI must render Unity metadata through the same shared state
and inspector rules used by the existing profiles.

**Exit evidence:** API, host, frontend, accessibility and browser tests prove project isolation,
exact target binding and safe readback.

**Status:** Implemented. The project contract now exposes a host-owned framework target, with Unity
available only over a C# language target. The workstation can save and read back the exact framework
and version, approved profile and registry digests, snapshot provenance, authority and bounded
citation/refusal state. The full local validation gate passed with 2,520 tests passed, 87 intentional
owner-local qualification tests skipped and all 55 browser tests passed.

### U6 — Unity project static-analysis profile

Before considering runtime support, add a read-only source profile for Unity project structure:
`.cs`, `.asmdef`, `.unity`, `.prefab`, `.asset`, project settings and package manifests, with strict
size and path limits. Treat scenes, prefabs, assets and serialized YAML as data, never as executable
authority.

This slice may inspect references, scripts, package versions and project structure. It must not start
the Unity Editor, import packages, execute editor scripts, run scenes or claim behavioral verification.

**Exit evidence:** static parsing, path traversal, hostile asset, oversized file, package provenance
and honest “not runtime verified” tests.

**Status:** Implemented. The bounded `unity-static-v1` profile reads Unity project metadata,
C# scripts, assembly definitions, scenes, prefabs and serialized assets without executing them. It
reports editor version, package lock/provenance and bounded findings for unsafe paths, duplicate
paths, oversized files, hostile serialized data and missing package locks. The authenticated import
endpoint is project-scoped and every result remains `NOT_RUNTIME_VERIFIED` with execution disabled.
The full local validation gate passed with 2,525 .NET tests passed, 87 intentional owner-local
qualification tests skipped, 186 frontend tests passed and all 55 browser tests passed.

### U7 — Separate Unity runtime qualification design

Only after U1–U6 are accepted, write a separate Unity runtime qualification plan. It must define the
exact Unity editor/player image or host toolchain, license strategy, package cache, platform target,
GPU/display requirements, network policy, resource ceilings, cleanup, crash recovery and independent
behavior evaluator.

This milestone is design-only. It does not add a Unity Docker image, pull packages, start Unity or
change `ExecutableViaRegistry`.

**Exit evidence:** owner-reviewed security amendment and runtime qualification plan with no unresolved
authority or isolation assumptions.

**Status:** Owner-approved design. The [runtime qualification plan](UNITY_RUNTIME_QUALIFICATION_PLAN.md)
and [security amendment draft](UNITY_RUNTIME_QUALIFICATION_SECURITY_AMENDMENT_DRAFT.md) define the
required exact Unity/editor/player bindings, licensing and offline cache boundary, Windows host
scope, no-network isolation, resource ceilings, independent evaluator, cancellation, crash recovery,
cleanup and promotion stops. The owner approved the exact plan, amendment and runbook hashes for
design progression only; no qualification runtime or execution path has been added.

### U8 — Trusted-fixture Unity qualification

If the owner elects to pursue runtime support, qualify a pinned Unity toolchain against hand-written,
non-generated fixtures in a disposable environment. Require positive and negative controls, package
provenance, no host-worktree access, no unintended network, bounded resources, cancellation,
cleanup and independent result validation.

Trusted fixtures do not qualify generated Unity source. A passing fixture run does not open the
execution gate.

**Exit evidence:** owner-host evidence bound to exact image/toolchain digests and qualification
records. Linux or CI evidence cannot substitute for required Windows qualification.

**Status:** Owner-approved runbook and metadata-only admission contract, qualification not run. The
[U8 trusted-fixture runbook](UNITY_TRUSTED_FIXTURE_QUALIFICATION_RUNBOOK.md) and
`UnityTrustedFixtureAdmission` contract define the exact admission record, hand-written fixture
boundary, positive and negative control matrix, cancellation/crash/cleanup procedure and bounded
evidence contract. The contract validates exact immutable inputs, but creates no guest and grants no
execution authority. No Unity guest has been started and no qualification result is claimed.

### U9 — Optional generated-source promotion

Generated Unity execution is a separate owner decision, outside the RAG implementation. It requires
the existing execution-promotion requirements, a qualified Unity runtime profile, a qualified
execution adapter, exact plan/version/source approvals, independent evaluation and explicit owner
promotion.

Until every requirement is accepted, Unity projects remain source-only and may receive static review
and RAG-grounded guidance but no build, test, scene launch or player execution.

## Acceptance boundaries

This roadmap does not:

- enable network documentation fetching;
- add agent browsing or automatic documentation refresh;
- add cloud-model dependencies or model switching;
- execute Unity, C# scripts, editor scripts, scenes or generated programs;
- treat a Unity documentation citation as proof that a project builds or runs; or
- widen the existing Docker repository-run allowlist.

## Recommended delivery order

Complete U0–U6 as the Unity RAG milestone. The owner-approved `6000.7.1f1` rebind is now reflected
in the registry, corpus, offline contracts and tests. U7 design is accepted at the exact owner-
approved plan, amendment and runbook revisions. Do not begin U8 or U9 until a separate owner
authorization names the exact trusted-fixture qualification and its immutable inputs.

The practical next slice is U8 admission preparation: collect the owner-supplied fixture, offline
package cache, immutable toolchain/evaluator identities and Windows host evidence. Until that
separate authorization and evidence exist, Unity remains source-only with read-only static analysis
and RAG-grounded guidance; no Unity Editor, package import, scene launch or generated-code execution
is permitted.
