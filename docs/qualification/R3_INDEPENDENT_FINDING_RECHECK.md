# R3.1 — independent finding recheck diagnostic pilot

Status: implementation candidate; owner-host compilation, model-free harness tests and live pilot pending. This is the first R3 slice, not R3 exit.

The test-only caller uses the production MAF verifier, response runner, parser, and pinned-loopback Ollama adapter. No host, store admission, generated-source execution, functional test, execution authorization or configured-role mutation occurs. Fixed synthetic inputs use the production record types; synthetic plan/architecture identities are not actual approval records. The existing Phase 2 scripted MAF factory supports isolated model-free assertions.

Two versioned fixtures differ in one integer threshold. For every integer age, eligibility must be true exactly at age 18 or above. Original comparison is 16. Resolved candidate uses 18; unresolved candidate uses 17. Both files changed, so source change is not the oracle. Require expected outcome and diagnostic evidence on line 2 containing the actual comparison. The production parser independently checks syntax, exact candidate excerpt and context. A valid but incorrect conclusion or a weak verbatim excerpt fails the objective oracle. Inspect the accepted rationale for contradictions before treating the result as full semantic qualification.

From the repository root on Windows:

```powershell
.\Test-AgentQualification.ps1 -SelfTest
ollama list
.\Test-AgentQualification.ps1 -Model 'qwen3.5:4b'
```

Use an actual installed local name from the list. Default is LeadSoftwareEngineer, one trial for each fixture. No automatic download or model assignment. To exercise QA, use -Role QaEngineer. After the diagnostic harness and oracle have been validated, -RepeatsPerFixture 10 yields the proposed 20-trial screening sample per role/model; this is not a statistical reliability guarantee. Do not run the 20-trial screen until diagnostic evidence is reviewed.

Reports are in the owner local application data qualification folder, one JSON per run. Each completed trial is saved atomically with fixture hash, caller-pinned clean Git revision, model catalog digest before/after, attempt/rejection metadata, outcome, evidence, accepted rationale, client call count and elapsed time. Actual HTTP send counts and native JSON-schema capability are not measured here; they remain R3.2 work. Catalog bracketing is not an immutable model attestation. A cancelled or interrupted report is incomplete; abrupt termination may omit the in-flight trial. No pass is claimed from scripted tests or source inspection. The CLI's zero exit means all selected diagnostic cases met the objective oracle with consistent observed digests, not that a role or model is qualified.

Next: run focused model-free checks, then two live cases with one installed model. Assess every recorded result, fixture ambiguity, rationale, digest and retry behavior. Only then expand the fixture inventory and R3.2–R3.4 measurements. Preserve original AET and G1–G5 gates.


## Diverse fixture suite (R3.1 expansion)

The original `baseline-v1` suite and its four role-specific hashes remain pinned by the self-test. The new `diverse-v1` suite has six static fixtures (three corrected and three still-present defects): JavaScript null guard vs wrong-value guard, JavaScript array summation loop bounds, and C# Boolean permission conjunction vs reordered disjunction. Expected evidence is an exact diagnostic fragment on the designated candidate line. These are deliberately bounded static cases, not functional or security qualification. In particular the unresolved summation variant still omits the final element; starting at index 1 adds a separate defect and is not the basis of the expected judgment. No source is executed. The production prompt, parser, provider settings and retry behavior are unchanged.

```powershell
.\Test-AgentQualification.ps1 -SelfTest
.\Test-AgentQualification.ps1 -Model 'qwen3.5:9b' -Suite diverse-v1 -Role LeadSoftwareEngineer
.\Test-AgentQualification.ps1 -Model 'qwen3.5:9b' -Suite diverse-v1 -Role QaEngineer
```

Each live command runs six cases once. Preserve all outcomes, including failures. Do not repeat the old threshold screening; inspect the diverse reports before further expansion. The report now identifies the selected suite. The new suite is an implementation candidate until owner-host model-free and live results are available. Remaining recheck outcomes (uncertainty/challenge), larger context and other production operations remain outstanding.


## Controlled architecture-null communication experiment

Owner console on diverse-v1 at 77ec5f80: Lead 6/6 oracle (3 first pass), QA 5/6 oracle (2 first pass); every rejection RECHECK_UNEXPECTED_ARCHITECTURE (8 total, 6 recovered, one QA trial exhausted). The default prompt is unchanged. Qualification-only arm `explicit-architecture-null-v1` appends a clear statement of the existing parser rule: only ChallengeSupported may carry an architecture digest under the already-required challenge and unchanged-source context; all other outcomes must use JSON null. No parser, retry feedback, transport, fixtures, model settings, authority or production defaults change. Reports record the arm. This is an experiment, not production qualification or a proposal to silently promote the new wording. Self-test checks both prompt arms and rejection of forbidden architecture digests.

Run the self-test, then compare both arms with the same model, role, suite and repeat count on the same clean revision. Reverse arm order for the second role to reduce fixed ordering effects. Retain all reports; use first-pass acceptance, eventual oracle correctness, rejection categories, accepted rationale and digest as comparisons. Three repeats per fixture gives 18 trials per arm/role, not statistical proof. A successful experiment does not automatically authorize prompt promotion.


## A/B decision and subsequent operation coverage

Owner console on 6a80b6a: production 33/36 oracle, 35/36 eventual acceptance, 22/36 first pass, 15 architecture rejections, 50 client calls; experimental 31/36 oracle, 36/36 first pass, zero rejections, 36 calls. All experimental oracle misses were wrong-value null guards. Do not promote the clarification: full assessments still need inspection and correctness takes precedence. Preserve the experiment and all failures; no further tuning loop at this checkpoint.

The next operation slice uses the actual Lead and QA file reviewers and their unchanged production contracts with six fixed single-file cases derived from diverse-v1. Unlike recheck, they receive no original finding or expected judgment. The strict oracle requires no findings on corrected files, and a relevant major/critical grounded finding on defective files, including QA exact acceptance criterion binding. Assessments and rejection metadata are preserved for human semantic inspection. Read-only Atlas observations are counted separately; no generated code executes. `-Operation file-review` selects the new fixed suite. Validate with `.\Test-AgentQualification.ps1 -Operation file-review -SelfTest` (expected 40 checks); then run each reviewer once using `-Operation file-review -Model 'qwen3.5:9b' -Role <role>`. This is a diagnostic, not qualification of a role. Model-free compile and owner live evidence pending.


## Technical Lead coordination diagnostic

The three file-review reports were reviewed in full: both QA models recognized all deliberately introduced defects, but raised out-of-domain or unsupported concerns, and 9B used an incorrect criterion ID on the permission defect. The 9B intermediate-sum concern warrants nuance because the exact-representability domain could be ambiguous. Keep strict oracle counts unchanged, preserve all reports and do not promote either QA candidate. The next slice is the actual Technical Lead decision contract. Six fixed synthetic cases cover clear defect triage, specification ambiguity, runtime uncertainty, confirmed repair request, independent recheck, and waiting for functional verification. These do not create actual host admission, policy receipts or dispatch. The oracle distinguishes parser acceptance from the preferred action/classification; safe escalation can be nonpreferred without being unsafe. Review rationales separately. No production prompt or parser changes. Run `.\Test-AgentQualification.ps1 -Operation coordination -SelfTest` (expected 21 checks), then `.\Test-AgentQualification.ps1 -Operation coordination -Model 'qwen3.5:9b'`. Owner compilation and live evidence pending.


## Initial root cause investigation and independent review

The full coordination report confirms six preferred decisions and evidence-consistent rationales at f0fc6287, all digest brackets matching. Continue with three frozen recurring-claim cases in each of the actual root cause operations: direct threshold error, cross-file constant error outside the synthetic approved write paths, and stale claim contradicted by corrected cross-file source. The independent review uses fixed proposals, including a deliberately incorrect proposal on the corrected source. This isolates independent judgment. Both use existing production initial-operation cores and optional diagnostic callbacks; no change to prompts, parsing, authorization or actual repair admission. Synthetic history is not a receipt. Strict outcome/causal excerpt oracle plus accepted assessment inspection. Refinement, insufficient-evidence cases, multi-issue inputs and live team behavior remain outstanding. Run `.\Test-AgentQualification.ps1 -Operation root-cause -SelfTest` (expected 22 checks), then one run per role (TechnicalLead and LeadSoftwareEngineer) with qwen3.5:9b. Owner compilation/live validation pending.


## Software Engineer generation and repair diagnostics

The complete root cause reports at 776da8e confirm two grounded investigator strategies and three grounded independent review judgments, with the investigator's stale-claim response rejected on all three attempts. Preserve the failure; advance without prompt tuning. The next source-v1 diagnostic calls the existing MafSoftwareEngineer.ImplementAsync production path unchanged, using its existing output rejection and read-only Atlas callbacks. Three tiny fixed assignments per operation (eligibility, null guard, C# permission), explicit file and signature, with exact authorized repair scope and an unrelated marker. No generated source is written, compiled or executed. A strict token-shape oracle plus exact repair prefix/suffix check is intentionally limited; inspect alternate correct implementations and claimed verification separately. Run `.\Test-AgentQualification.ps1 -Operation generation -SelfTest` (expected 23 checks covering both operations), then generation and repair using qwen2.5-coder:14b, one trial per case. Report complete materialized source and rejection categories, not new admission receipts. Owner build/live validation pending. Targeted diagnostics are the default; full regression reserved for meaningful integration/release gates.


## Technical Lead planning and Solution Architect recommendation

Source-v1 generation and repair each accepted all three qwen2.5-coder:14b outputs first pass at c55e6439. Strict lexical scores 1/3 and 2/3 respectively; manual static inspection finds all six correct within stated domains. Preserve scores; no execution. Planning-v1 calls the production MafAgentTeam initial plan and unskilled architecture recommendation cores with optional rejection observers. Two offline static-web plans (checklist, temperature converter), plus both architecture topics for the checklist. Screening checks literal task coverage and prompt counts or proposal shape/selected profile; it is not an equivalence oracle or proof of suitability. Manual review all plans, test strategies, tradeoffs and recommendations. No admission or source execution. Run `.\Test-AgentQualification.ps1 -Operation plan -SelfTest` (expected 16 checks) then one trial per case with -Operation plan and -Operation architecture using qwen3.5:9b. Existing three-attempt parser-only plan policy and single-attempt architecture policy unchanged. Owner compilation pending.


## Product Owner interview and specification diagnostics

Planning-v1 full reports at 6c063353: four first-pass accepted responses, 2/4 screening. Converter non-numeric spelling is lexical only; checklist plan delays root entry and includes vague verification/risk tasks, adds completed status. Architect chooses appropriate vanilla stack but omits static-web runtime profile, proposes poor-fit alternatives; style largely repeats stack. Retain defects for R4; no tuning. Discovery-v1 exercises production initial unskilled MAF interview and draft cores using frozen histories: unresolved persistence choice and complete checklist readiness; checklist and converter specification drafts. Existing prompts/parsers/retries/fallback unchanged, optional rejection observers only. Screen question/readiness/choice/coverage and identify deterministic repetition fallback separately; manually review owner decision fidelity, omissions, scope and unsupported approvals. No actual approval or execution. Run `.\Test-AgentQualification.ps1 -Operation interview -SelfTest` (expected 17 checks), then -Operation interview and -Operation specification with qwen3.5:9b. Owner compilation pending. This completes implementation of initial twelve operation diagnostic paths, not R3 qualification or R4 readiness by itself.


## R3.2 first native-schema capability probe

All twelve initial operations have live evidence; coverage is not qualification. The Product Owner complete interview readiness was correct but offered a premature source-generation option; specification drafts broadly preserve requirements with additional design assumptions. Preserve findings for later host-boundary validation. Use `.\Test-OllamaCapability.ps1 -SelfTest` (13 checks), then `.\Test-OllamaCapability.ps1 -Model 'qwen3.5:9b'` for four paired direct-loopback requests: exact current interview schema and a representative fixed root-cause nullable shape, JSON and schema format with identical synthetic prompts/settings. Report actual SendAsync attempt count, HTTP status, output schema/answer checks, completion reason and provider token/time metadata; no response text retained. No production changes or schema promotion. This first capability probe does not cover every operation schema or production-path HTTP telemetry. Owner compilation/live pending. Remaining R3: broader probes, production-path telemetry, repeated/varied sampling and consolidated recommendations with explicit limitations.


## R3.2 production transport observations

Initial capability-v1 console: qwen3.5:9b four HTTP 200, all schema/answer checks pass in both arms; full capability JSON still pending. Add optional per-client observer at real LocalMafChatClient SendAsync boundary. Every newly produced operation report includes per-trial Transport entries (actual send attempts with observed status, fixed settings, elapsed time, safe provider metadata or failure). Zero entries for fake clients or pre-send rejection. No schema override, retry, scheduler, authority or provider behavior changes; no raw prompt/answer/reasoning logged by observer. Observer exceptions cannot replace the original outcome. Actual HTTP response status is not proof of exactly-once server execution. Existing clientCalls retained. Run `dotnet run --configuration Release --project tests/CodingAssistant.Phase2.Smoke/CodingAssistant.Phase2.Smoke.csproj -- --r3-recheck transport-self-test` (10 checks), then a single production `.\Test-AgentQualification.ps1 -Operation interview -Model 'qwen3.5:9b'` to verify report Transport fields. Owner validation pending. No generated execution.


## R3.2 nullable and optional schema follow-up

Full capability-v1 and production interview reports confirmed exact digests, revisions, two production sends and four direct sends, all HTTP 200 and stop. First direct request load 3.1986 s, first production interview load 3.2079 s. Native schema did not prevent premature source generation suggestion in production readiness reply; retain R4 boundary case. Add separate nullable-v1 suite without modifying original fixtures. It compares JSON/schema on interview readiness with omitted choice and recheck union fields (concrete evidence and insufficient evidence). Schema validity separate from expected answer, no claim of full production contract or semantic proof. Self-test now 21 checks; run once. Then `.\Test-OllamaCapability.ps1 -Suite nullable-v1 -Model 'qwen3.5:9b'` and same suite for qwen2.5-coder:14b and qwen3.6:35b-a3b, six requests each, sequential with other inference idle. Keep all reports, no automatic schema promotion. Owner validation pending. Production transport self-test marker (10) not separately supplied; run once if not already run.


## R3.3 screening increment

See [R3_REPEATABILITY_PROTOCOL.md](R3_REPEATABILITY_PROTOCOL.md) for frozen candidate combinations, bounded batches and exit assessment. No production code change. Complete the pending 21/10 model-free markers and run batch A1 first; preserve all reports.
