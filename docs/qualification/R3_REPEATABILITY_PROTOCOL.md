# R3.3 — Bounded production-operation repeatability protocol

## Purpose and guardrails

Initial R3.1 coverage is complete: twelve distinct production operation contracts, with independent recheck exercised under both reviewer roles. R3.2 representative capability evidence is complete for the tested shapes, subject to the remaining model-free marker checks below. This is neither exhaustive schema qualification nor permission to replace production formats. The direct capability probe is separate from agent-operation results.

R3.3 measures repeatability of the existing production paths with the leading model candidates, then R3.4 recommends assignments with explicitly recorded limitations. It does not train or tune models, change production prompts, normalize responses, promote schema constraints, change role settings, grant approvals, or execute generated source. Run locally on the owner Windows host with other inference idle. Do not run hosted CI or merge from this protocol.

R0 proposed twenty trials per operation/model as a screening sample, not an approved hard pass threshold. Use the finite initial batches below as the next evidence increment; after each batch assess the denominator, coverage and unresolved failure modes against that proposal. Do not silently represent a smaller sample as twenty trials or a qualification pass. Repeating one frozen fixture measures repeatability, not breadth. If a material gap remains, identify a distinct holdout scenario and freeze its expected behavior before testing it. No indefinite retry-until-pass or post hoc oracle relaxation.

## Frozen candidates and existing evidence

| Role | Candidate | Reason / known limitation |
| --- | --- | --- |
| Product Owner | qwen3.5:9b | First-pass discovery/draft responses; premature source-generation options on readiness; scope assumptions |
| Solution Architect | qwen3.5:9b | Appropriate vanilla stack recommendation; missing runtime profile, weak alternatives |
| Technical Lead | qwen3.5:9b | Good coordination, lexical converter false negative; checklist plan ordering/deliverable concerns; stale-claim investigation parser exhaustion |
| Software Engineer | qwen2.5-coder:14b | Six generation/repair outputs statically satisfy fixtures; strict lexical oracle 3/6; no generated-source execution |
| Lead Software Engineer | qwen3.5:9b | Good file-review and independent root-cause review; mixed recheck evidence, especially diversified null guard |
| QA Engineer | qwen3.6:35b-a3b | Best observed QA file review screening 4/6, still false positives on correct files; recheck operation for this role/model is unmeasured |

This is a candidate matrix, not a change to configured models. The 35B candidate is particularly important to evaluate on QA recheck before recommending it for the entire role. Existing 9B QA results remain useful comparison evidence but cannot be transferred to 35B. Existing experimental explicit-architecture-null results must remain separate from production prompt results. Historical reports retain exact commits and settings; only combine counts when operation, role, model digest, fixture hash, prompt variant and relevant configuration match, and identify any revision differences.

## Sampling increments

Each row is a bounded batch. Commands use the existing Test-AgentQualification.ps1, explicit role where required, production prompt, one model at a time. RepeatsPerFixture=2 unless otherwise stated; counts are planned trials, not HTTP requests (production retry policy can send more). No automatic retry of failed batches. Preserve each report including exit 2. Stop on cancellation, missing/changing digest, unavailable provider, unexpected infrastructure failure, or an unauthorized effect. A screening mismatch is a result to record, not a reason to discard the report.

| Batch | Role / operation | Model | Frozen suite | Trials |
| --- | --- | --- | --- | ---: |
| A1 | Product Owner interview + specification | qwen3.5:9b | discovery-v1 | 4 + 4 |
| A2 | Solution Architect architecture + Technical Lead plan | qwen3.5:9b | planning-v1 | 4 + 4 |
| B1 | Technical Lead coordination | qwen3.5:9b | coordination-v1 | 12 |
| B2 | Technical Lead root-cause + Lead Software Engineer root-cause | qwen3.5:9b | existing root-cause suite | 6 + 6 |
| C | Software Engineer generation + repair | qwen2.5-coder:14b | existing source suite | 6 + 6 |
| D | Lead Software Engineer file-review | qwen3.5:9b | file-review-v1 | 12 |
| E1 | QA Engineer file-review | qwen3.6:35b-a3b | file-review-v1 | 12 |
| E2 | QA Engineer recheck | qwen3.6:35b-a3b | diverse-v1 | 12 |

Lead recheck has extensive historical production-prompt repetition, including the diverse suite; do not repeat it merely to manufacture more samples. Reconcile its evidence and evaluate whether a distinct held-out case is justified. QA 35B recheck is a new role/model combination and must not be marked screened based on QA file review or direct schema probe.

Run A1 first; inspect its results before scheduling later batches. The sequence is frozen for the next screening increment, not authorization to claim a final pass after completing the table. Batch A2 may be paired with A1 only when the owner wants the extra local work. Explicitly reassess evidence after each batch, and avoid another full regression until an integration/release gate or a justified cross-cutting change.

## Report and assessment

New operation reports include Transport entries: send attempts, observed HTTP response status, model settings, completion reason, token counts and provider timing. Keep client-call counts separate. For each operation/model record planned and completed trials, first-pass/eventual contract acceptance, strict screening/oracle success, manual requirement/evidence correctness, recovery/failure categories, fallbacks, latency and loading. Preserve historical scores; manual assessment supplements rather than changes them. Review accepted-but-wrong cases (e.g. unsupported QA issues, wrong recheck decisions, premature PO transitions), not just rejected responses. Distinguish schema validity from semantic validity and from actual authority.

A trial report is not an execution receipt, proof of exactly-once provider execution, or evidence that generated source works. Report digest brackets as observations, not immutable inference attestation. For role recommendations, give the strongest supported candidate, known gaps and required host boundaries. Do not invent a pass threshold or claim statistical reliability from small samples.

## R3.2 evidence and remaining focused checks

At 31ab981b15b90a08af4fdfcccbd7195b87849e21, all three nullable-v1 reports verified: matching fixture hashes and digest brackets, 18 HTTP 200 / stop completions, no transport failures; ordinary JSON 6/9 schema and expected-answer pass, native schema 9/9. All three failed the JSON readiness case. No raw response retained, so precise cause unknown. Initial capability-v1 4/4 and production interview transport 2/2 already recorded. Other production contract schemas/branches remain untested; no automatic schema promotion. Observed loading durations 3.223 s (9B), 7.863 s (14B), 23.807 s (35B); average subsequent trial 0.834 / 1.185 / 1.172 s. These are small synthetic probes, not team scheduling benchmarks.

Before A1, confirm outstanding model-free capability (21 checks) and transport (10 checks) markers at the current clean revision. If already run, preserve existing output instead of rerunning. No further direct capability probes in this increment.

## A1 commands

```powershell
foreach ($operation in @('interview','specification')) {
    try {
        .\Test-AgentQualification.ps1 -Operation $operation -Model 'qwen3.5:9b' -RepeatsPerFixture 2
    }
    catch {
        Write-Warning $_.Exception.Message
        # Inspect result before proceeding if this is not a completed screening miss.
    }
}
```

The loop retains both reports even for completed screening misses. If the first operation reports an infrastructure failure, do not launch subsequent operations; run individually when uncertain. Inspect actual full JSON and record the exact revision, not just the console markers.

## Exit assessment

R3 remains open until the recorded operation-level evidence, model identity/settings, fixture/source hashes, failures and latency, and the limitations/recommendation report have been reconciled against the stabilization roadmap. Any reduction of the proposed screening sample is explicit and justified, not a silent rewrite. R4 source-only team and fault injection are separate and not begun by this protocol; all existing execution and owner approval gates stay closed.


## Owner-approved acceleration amendment — December 1

The owner explicitly approved shortening the remaining isolated qualification work and moving to integrated team testing. Cancel remaining A1–E2 isolated repetition as a prerequisite (retain all completed or partial results). R3 disposition is **bounded screening accepted for source-only R4 entry with documented limitations**, not full role qualification. The 20-trial proposal, full per-contract schema testing, 35B QA recheck and other unsampled cases remain open evidence gaps; 21/10 self-test markers unconfirmed and can be run when touching their code, not blocking R4 kickoff. No automatic model settings changes. Candidate matrix is provisional. No execution gate or owner approval relaxed. R4 starts with an isolated scripted continuous-source workflow and existing exact authority checks. See R4_FAST_FEEDBACK.md. R3 evidence gaps follow into R4 targeted integration/review and R7 reconciliation; do not silently mark them passed.
