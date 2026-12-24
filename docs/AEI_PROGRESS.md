# CodingAssistant — AEI living progress tracker

**Roadmap:** [AEI_ROADMAP.md](AEI_ROADMAP.md), v1.0, owner-approved direction, 2026-12-15.  
**Status:** AEI-0 is closed. AEI-1 has started: package AEI-1.1 is built, AEI-1.2 is blocked on one owner
decision. Production execution remains disabled.

## AEI-1 — started on 2026-12-24

**Marker:** not earned. `AEI1_BENCHMARK_BASELINE_PASS` needs every package, and only 1.1 exists.

| Package | State |
|---|---|
| AEI-1.1 — manifest, scorer, evidence bindings, model-free controls | Built on 2026-12-24 |
| AEI-1.2 — versioned fixtures and sealed expectations | **Blocked** on the language decision below |
| AEI-1.3 — paired cohort plan and effort accounting | Not started |
| AEI-1.4 — owner-host preflight and actual baseline trials | Not started; needs the owner's separate authorization |
| AEI-1.5 — baseline report and preregistration | Not started |

### What AEI-1.1 is

Three records and one scorer, in `src/CodingAssistant.Domain/Benchmark`, with no inference, no network
and no new runtime path:

- `BenchmarkCohort` freezes which cases are in the cohort, their publicly stated criteria, the arms it
  may be run in, the pinned model digest, the repeat count and the inference and elapsed ceilings. Its
  `Digest()` covers every one of those, with canonical ordering, so the same cohort written in another
  order is the same cohort and a cohort that says anything different is a different one.
- `BenchmarkRun` is one trial: case, arm, repeat, order, model digest, artifact, project and the effort
  it actually spent. An arm the cohort did not declare is refused, because a trial in an undeclared arm
  can be paired with nothing.
- `BenchmarkEvidence` is one trusted criterion result, bound to the case, the criterion, the cohort
  digest and revision, the artifact, the project, the evaluator and its version, the verification tier
  and an admitted job's receipt.
- `BenchmarkScoring` is the only thing that may say pass. A mandatory criterion passes only on exactly
  one current, applicable, qualified result that passed.

### The arms, and the documentation variable

The declared arms are the charter's A, B and C, plus the pair this milestone was asked for:
`DocumentationGrounded` and `DocumentationSuppressed` — the same harness, the same model digest and the
same budget, with the owner's approved documentation available or withheld. Because the arm is part of
the run and the run is checked against the cohort, the variable is locked by construction: a trial
cannot quietly be run in an arm the cohort never declared, and a pair cannot be assembled across arms
that were not both frozen.

### The controls that are in force

Eighteen model-free controls pass, and each is a way the scorer could have been talked into a pass:

- One good control passes, so the scorer is not merely refusing everything.
- One failed mandatory criterion fails the trial, however well the rest went.
- A protected criterion that did not pass fails the trial even when it was blocked rather than failed.
- Evidence that is missing, duplicated, bound to another cohort revision or digest, to another artifact
  or another project, from an unqualified evaluator, carrying a forged receipt, or offering source
  review where the criterion requires behaviour: each blocks its criterion and none passes.
- A timeout or a protocol error stays itself, with complete passing evidence present, and is not
  recorded as a failure; a trial over a declared ceiling becomes a protocol error.
- A cohort that is not well formed is refused rather than repaired, including a case with nothing
  mandatory in it, which could never fail and so would measure nothing.
- The answers are not in the manifest: a case carries the digest of its sealed expectations and nothing
  that could leak one, proved by serializing everything an agent could be shown and looking for them.

### The decision AEI-1.2 waits on

The documentation corpus is Python. The benchmark cases are not. `static-web` is the only qualified
runtime profile and covers HTML, CSS and JavaScript; `node-server` is unqualified; the C# profile is a
narrow pinned pilot. The charter's cases J1, J2 and R1 to R3 are static-web applications and .NET
fixtures. So documentation grounding, as it stands, cannot change the outcome of a single frozen case:
the variable is locked, and on this cohort it is also inert.

Three ways out, none of them taken without the owner:

1. Pin a JavaScript documentation host, which `static-web` generation would actually use. A second host
   needs a `docs/SECURITY.md` amendment and the owner's approval, as the first one did.
2. Pin a C# host for the .NET fixtures, which ride on a profile that is a scoped pilot only.
3. Keep Python and measure the retrieval layer rather than generated code: relevance, provenance,
   version fencing and no leakage, which is the charter's own "Context" experiment.

Until one is chosen, AEI-1.2 cannot freeze fixtures that the documentation arms would separate.

## AEI-0 — closed on 2026-12-23

**Marker:** `AEI0_BASELINE_AND_MAPPING_PASS`

| Item | Value |
|---|---|
| Baseline | `main` at `9bccfa59a061ea895a2b57894390780cb1096348`, tree `4e0aa171f634046cc849e678e27b8406fb8ca7d9` |
| Evidence | [Windows acceptance record](WINDOWS_ACCEPTANCE_RECORD.md): all four parts passed on 2026-12-23, with its weak points listed at the end |
| Regression floor | Full local validation on Windows: 2131 backend tests, none failed, 74 skipped |
| Owner approvals | Benchmark charter, capability mapping and architecture contract, 2026-12-15; merge of this close, 2026-12-23 |
| Execution | Closed. No profile is executable, and the second stop is in place: [requirements](EXECUTION_PROMOTION_REQUIREMENTS.md) |
| Toolchain | .NET SDK 10.0.405, Node 26.13.0, Ollama 0.40.25, on Windows |

| Default role | Model | Digest |
|---|---|---|
| Lead, planning | `qwen3.5:9b` | `56671c2ab9385f9cfcb404638e32cd62d88e3501d44822208363c010179a3c90` |
| Software Engineer | `qwen2.5-coder:14b` | `9ec8897f747e246e970bc5cfdda85d22f1123dc2e3d34978a010a75968716849` |
| QA, as used in the acceptance | `qwen3.6:35b-a3b` | `a7eb95c53bcf96b4bdd008d0fab4a5dac88047d9c1a7a9ab88ed453423fbd87c` |

**Mapping.** The capability matrix is in the [architecture contract](AEI_ARCHITECTURE_CONTRACT.md). It was written against the
older commit `17f14ab6`, which is part of the baseline. On 2026-12-23, 28 source and test files that this tracker or the AEI-1
specification names were looked up by name in the baseline. All exist. `CausalReviewerBenchmark.cs` is now in
`src/CodingAssistant.Investigation` and `D12CausalBenchmarkTests.cs` in `tests/CodingAssistant.Campaigns.Tests`. Their contents were not
reviewed again, so AEI-1 has to read each file before it builds on it.

**Discrepancies, and how they were settled**

- The source safeguards of pull request 339 (`34b3a391`) are part of the baseline.
- The EF6, QA and EF7 candidates of December 2026 (`62c7a10f`, `3d4adc74` and `11d326d7`) are **not** part of it. They were never merged,
  and no owner acceptance of them is recorded. `main` took another path, through pull request 340 and the later redesigns. Work that
  exists only there, such as the guided triage page, is not a capability of the baseline.
- Two acceptance steps from older plans stay open and are not claimed here: AET-11 and the EF6 hands-on review. AEI-9 must take them up
  before it changes the Engineering Floor.

The dated checkpoints AEI-0.1 to AEI-0.6 are in the
[earlier version of this page](https://github.com/dvdhtzr/CodingAssistant/blob/9bccfa59a061ea895a2b57894390780cb1096348/docs/AEI_PROGRESS.md).

**Next action:** AEI-1.1 of the [AEI-1 specification](AEI1_IMPLEMENTATION_SPEC.md), the model-free fixture manifest and scorer, when the
owner says to start. Running models or generated code for the benchmark needs its own approval.

## Milestone status

| ID | Name | Status |
|---|---|---|
| AEI-0 | Baseline and architectural audit | CLOSED on 2026-12-23 — `AEI0_BASELINE_AND_MAPPING_PASS` for `9bccfa59` |
| AEI-1 | Benchmark framework | STARTED — 1.1 built 2026-12-24, 1.2 blocked on the language decision |
| AEI-2 | Extensible Agent Skills | PLANNED |
| AEI-3 | Intelligent context management | PLANNED |
| AEI-4 | Governed commands, workflows and hooks | PLANNED |
| AEI-5 | Specialist agents and local model routing | PLANNED |
| AEI-6 | Causal investigation and bounded repair | PLANNED |
| AEI-7 | Verified institutional learning | PLANNED |
| AEI-8 | Controlled self-improvement | PLANNED |
| AEI-9 | Integrated adaptive Engineering Floor | PLANNED |
| AEI-10 | Intellectual leverage qualification | PLANNED |

## Checkpoint record template (append, never fabricate)

- UTC/local timestamp:
- Roadmap version and milestone/work package:
- Repo, branch, exact commit/tree (code and docs refs separately when needed):
- Explicit authority and limits:
- Changed files/contracts:
- Test/qualification commands, pass/fail markers, evidence paths/IDs/hashes, local/CI/model-free/actual model distinction:
- Security gates and retained baseline:
- Status:
- Blockers or deferred work:
- Next exact actionable step:

## Fresh-chat instruction

Read the above roadmap and this tracker at the recorded documentation ref, and read authoritative project/security documents on the actual code branch identified by owner-host diagnostic. Verify repository, branch, commit/tree and current acceptance before modifying code. AEI-0 is closed; do not turn planned work into an acceptance claim. Proceed through the ordered milestones when prerequisites and authority are satisfied; use local Windows pre-CI, single copy/paste PowerShell blocks, console and clipboard output. Keep production execution disabled; no merge to main without explicit owner authorization. New ideas go into deferred backlog or an owner-approved versioned amendment rather than changing the roadmap.
