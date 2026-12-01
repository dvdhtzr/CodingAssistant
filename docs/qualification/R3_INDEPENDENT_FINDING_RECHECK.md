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
