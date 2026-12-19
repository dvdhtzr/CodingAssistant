using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static readonly string[] EvaluationCases =
    [
        "mouse_2_plus_3_equals_5", "keyboard_12_5_divided_by_2", "decimal_0_1_plus_0_2",
        "backspace_and_divide_by_zero", "back_and_history_recall", "history_survives_page_reload",
        "history_survives_browser_restart",
    ];

    private async Task<EvaluationPlanningInput> EvaluationInputAsync()
    {
        var (project, run, _) = await SeedAsync();
        var source = await ReadSourceAsync(project, run);
        return EvaluationPlanningInput.Capture(source, StaticWebVerificationScope.Preview(source).ReviewBindingSha256!);
    }

    // Synthetic structural fixtures only: notes criteria are deliberately NOT a semantically reviewed
    // calculator contract. No fixture receipt or provider is registered in production.
    private static JsonObject Contract(EvaluationPlanningInput input) =>
        JsonSerializer.SerializeToNode(new
        {
            contractId = "calculation-journal-v1",
            planSha256 = input.Scope.PlanSha256,
            specificationSha256 = input.Scope.SpecificationSha256,
            architectureSha256 = input.Scope.ArchitectureSha256,
            mappings = input.Criteria.Select(c => new
            {
                criterionId = c.Id,
                criterionText = c.Text,
                cases = EvaluationCases.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
            }),
        })!.AsObject();

    private static string EvaluationHash(string text) => Sha256Hex.Of(text).Value;
    private static string EvaluatorHash => EvaluationHash("synthetic evaluator");

    private static BehavioralReviewEvidence Reviewed(EvaluationPlanningInput input, JsonObject contract) =>
        new(new string('a', 32), input.Scope.TaskId, "Reviewed", EvaluatorHash,
            EvaluationReviewBinding.ContractIdentity(input, EvaluatorHash, JsonSerializer.SerializeToElement(contract)),
            JsonSerializer.SerializeToElement(contract));

    private static JsonObject Preview(EvaluationPlanningInput input, JsonObject contract, string? evaluator = null)
    {
        evaluator ??= EvaluatorHash;
        var scope = input.Scope;
        var candidate = new
        {
            schemaVersion = 1,
            taskId = scope.TaskId,
            engineeringRunId = scope.EngineeringRunId,
            planRevision = scope.PlanRevision,
            planSha256 = scope.PlanSha256,
            specificationVersion = scope.SpecificationVersion,
            specificationSha256 = scope.SpecificationSha256,
            architectureSha256 = scope.ArchitectureSha256,
            model = scope.Model,
            sourceFingerprint = scope.SourceFingerprint,
            scopeSha256 = scope.ScopeSha256,
            archiveSha256 = input.Archive.ArchiveSha256,
            evaluatorVersion = "calculation-journal-v1",
            evaluatorSha256 = evaluator,
            checks = EvaluationCases,
            files = scope.Files.Select(f => new { path = f.Path, sha256 = f.Sha256, utf8Bytes = f.Utf8Bytes }),
        };
        var descriptor = JsonSerializer.SerializeToNode(new
        {
            schemaVersion = 1,
            candidateSha256 = EvaluationHash(JsonSerializer.Serialize(candidate)),
            taskId = scope.TaskId,
            runId = scope.EngineeringRunId,
            planSha256 = scope.PlanSha256,
            specificationSha256 = scope.SpecificationSha256,
            architectureSha256 = scope.ArchitectureSha256,
            sourceFingerprint = scope.SourceFingerprint,
            scopeSha256 = scope.ScopeSha256,
            archiveSha256 = input.Archive.ArchiveSha256,
            model = scope.Model,
            contractId = "calculation-journal-v1",
            evaluatorSha256 = evaluator,
            qualification = new
            {
                receiptSha256 = EvaluationHash("synthetic receipt"),
                recordedAtUtc = "2026-12-02T12:00:00Z",
                imageId = "sha256:" + EvaluationHash("image"),
                registryDigest = "mcr.microsoft.com/playwright@sha256:" + EvaluationHash("registry"),
                seccompSha256 = EvaluationHash("seccomp"),
                fixturePidLimit = 256,
                evaluatorSha256 = evaluator,
                driverSha256 = EvaluationHash("driver"),
                guestSha256 = EvaluationHash("guest"),
                hostProvenanceEstablished = false,
                runtimeQualified = false,
                executionEnabled = false,
            },
            mappings = contract["mappings"]!.DeepClone(),
        })!.AsObject();
        descriptor["admissionSha256"] = EvaluationHash(descriptor.ToJsonString());
        descriptor["status"] = "ADMISSION_PREVIEW_ONLY";
        descriptor["executionEnabled"] = false;
        descriptor["runtimeQualified"] = false;
        descriptor["generatedArtifactVerified"] = false;
        descriptor["blockers"] = JsonSerializer.SerializeToNode(new[]
        {
            "HOST_PROVENANCE_NOT_ESTABLISHED", "EXECUTION_ADAPTER_NOT_QUALIFIED",
            "DURABLE_OWNER_EXECUTION_AUTHORIZATION_REQUIRED",
        });
        return descriptor;
    }

    private static EvaluationReviewBinding Bind(EvaluationPlanningInput input, BehavioralReviewEvidence? review,
        JsonObject preview) => EvaluationReviewBinding.Prepare(input, review, JsonSerializer.SerializeToElement(preview));

    [Fact]
    public async Task Evaluation_review_binds_exact_synthetic_receipt_and_acknowledgement_without_execution()
    {
        var input = await EvaluationInputAsync();
        var contract = Contract(input);
        var receipt = Reviewed(input, contract);
        var preview = Preview(input, contract);
        var first = Bind(input, receipt, preview);
        var second = Bind(input, receipt, preview);
        Assert.Equal(first.BindingSha256, second.BindingSha256);
        Assert.False(first.ExecutionEnabled);
        Assert.False(first.RuntimeQualified);
        Assert.False(first.Verified);
        first.RequireAcknowledgement(second, "REVIEW EVALUATION " + first.BindingSha256);
        Assert.Throws<DomainException>(() => first.RequireAcknowledgement(second, "REVIEW EVALUATION " + first.AdmissionSha256));
        var changed = Bind(input, receipt with { Id = new string('b', 32) }, preview);
        Assert.Throws<DomainException>(() => first.RequireAcknowledgement(changed, "REVIEW EVALUATION " + first.BindingSha256));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("Proposed")]
    [InlineData("Revoked")]
    [InlineData("Interrupted")]
    [InlineData("wrong-project")]
    [InlineData("wrong-hash")]
    [InlineData("wrong-evaluator")]
    public async Task Evaluation_review_requires_exact_current_independent_review_receipt(string variation)
    {
        var input = await EvaluationInputAsync();
        var contract = Contract(input);
        var receipt = Reviewed(input, contract);
        BehavioralReviewEvidence? changed = variation switch
        {
            "missing" => null,
            "wrong-project" => receipt with { ProjectId = new string('c', 32) },
            "wrong-hash" => receipt with { ContractSha256 = EvaluationHash("different contract") },
            "wrong-evaluator" => receipt with { EvaluatorSha256 = EvaluationHash("different evaluator") },
            _ => receipt with { State = variation },
        };
        Assert.Throws<DomainException>(() => Bind(input, changed, Preview(input, contract)));
    }

    [Theory]
    [InlineData("missing-criterion")]
    [InlineData("changed-text")]
    [InlineData("duplicate-criterion")]
    [InlineData("unknown-case")]
    [InlineData("missing-mandatory-case")]
    [InlineData("duplicate-case")]
    [InlineData("unknown-contract")]
    [InlineData("wrong-plan")]
    public async Task Evaluation_coverage_requires_every_exact_criterion_and_all_fixed_cases(string variation)
    {
        var input = await EvaluationInputAsync();
        var contract = Contract(input);
        var mappings = contract["mappings"]!.AsArray();
        switch (variation)
        {
            case "missing-criterion":
                mappings.RemoveAt(0);
                break;
            case "changed-text":
                mappings[0]!["criterionText"] = "Changed acceptance criterion";
                break;
            case "duplicate-criterion":
                mappings[1] = mappings[0]!.DeepClone();
                break;
            case "unknown-case":
                mappings[0]!["cases"]!.AsArray()[0] = "invented_case";
                break;
            case "missing-mandatory-case":
                foreach (var mapping in mappings)
                {
                    mapping!["cases"]!.AsArray().RemoveAt(0);
                }

                break;
            case "duplicate-case":
                var cases = mappings[0]!["cases"]!.AsArray();
                cases[1] = cases[0]!.DeepClone();
                break;
            case "unknown-contract":
                contract["contractId"] = "generic-automatic";
                break;
            default:
                contract["planSha256"] = EvaluationHash("wrong plan");
                break;
        }

        Assert.Throws<DomainException>(() => EvaluationReviewBinding.ContractIdentity(input, EvaluatorHash,
            JsonSerializer.SerializeToElement(contract)));
    }

    [Theory]
    [InlineData("archiveSha256")]
    [InlineData("candidateSha256")]
    [InlineData("admissionSha256")]
    [InlineData("executionEnabled")]
    [InlineData("runtimeQualified")]
    [InlineData("generatedArtifactVerified")]
    [InlineData("qualification")]
    [InlineData("mappings")]
    [InlineData("blockers")]
    [InlineData("unknown")]
    public async Task Evaluation_descriptor_rejects_stale_forged_or_incomplete_metadata(string field)
    {
        var input = await EvaluationInputAsync();
        var contract = Contract(input);
        var receipt = Reviewed(input, contract);
        var descriptor = Preview(input, contract);
        switch (field)
        {
            case "executionEnabled":
            case "runtimeQualified":
            case "generatedArtifactVerified":
                descriptor[field] = true;
                break;
            case "qualification":
                descriptor[field]!["hostProvenanceEstablished"] = true;
                break;
            case "mappings":
                descriptor[field]!.AsArray()[0]!["cases"]!.AsArray().RemoveAt(0);
                break;
            case "blockers":
                descriptor[field]!.AsArray().RemoveAt(0);
                break;
            default:
                descriptor[field] = EvaluationHash("changed");
                break;
        }

        // Recompute the legacy outer digest after mutation so a matching digest alone is insufficient.
        if (field != "admissionSha256")
        {
            RehashPreview(descriptor);
        }

        Assert.Throws<DomainException>(() => Bind(input, receipt, descriptor));
    }

    [Fact]
    public async Task Different_complete_mapping_cannot_reuse_independent_review()
    {
        var input = await EvaluationInputAsync();
        var contract = Contract(input);
        var receipt = Reviewed(input, contract);
        var changed = contract.DeepClone().AsObject();
        changed["mappings"]!.AsArray()[0]!["cases"]!.AsArray().RemoveAt(0);
        Assert.NotEqual(receipt.ContractSha256, EvaluationReviewBinding.ContractIdentity(input, EvaluatorHash,
            JsonSerializer.SerializeToElement(changed)));
        Assert.Throws<DomainException>(() => Bind(input, receipt, Preview(input, changed)));
    }

    private static void RehashPreview(JsonObject descriptor)
    {
        var body = descriptor.DeepClone().AsObject();
        foreach (var key in new[] { "admissionSha256", "status", "executionEnabled", "runtimeQualified",
                     "generatedArtifactVerified", "blockers" })
        {
            body.Remove(key);
        }

        descriptor["admissionSha256"] = EvaluationHash(body.ToJsonString());
    }
}
