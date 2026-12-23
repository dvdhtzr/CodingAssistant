# CodingAssistant — AEI living progress tracker

**Roadmap:** [AEI_ROADMAP.md](AEI_ROADMAP.md), v1.0, owner-approved direction, 2026-12-15.  
**Status:** AEI-0 is closed. AEI-1 is next and has not started. Production execution remains disabled.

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
| AEI-1 | Benchmark framework | PLANNED — next, not started |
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
