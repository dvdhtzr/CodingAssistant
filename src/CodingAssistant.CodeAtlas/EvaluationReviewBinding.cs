using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

/// <summary>
/// Future V8 owner-host persistence read, not client input. No production review provider exists yet.
/// This DTO does not create or attest a reviewed contract.
/// </summary>
public sealed record BehavioralReviewEvidence(string Id, string ProjectId, string State, string EvaluatorSha256,
    string ContractSha256, JsonElement Contract);

/// <summary>Non-executable binding to current archive, exact criteria, independent contract review and legacy preview.</summary>
public sealed class EvaluationReviewBinding
{
    private static readonly string[] AdmissionFields =
    [
        "schemaVersion", "candidateSha256", "taskId", "runId", "planSha256", "specificationSha256",
        "architectureSha256", "sourceFingerprint", "scopeSha256", "archiveSha256", "model", "contractId",
        "evaluatorSha256", "qualification", "mappings",
    ];

    private EvaluationReviewBinding(NativeEvaluationIdentity identity)
    {
        Identity = identity;
    }

    public NativeEvaluationIdentity Identity { get; }
    public string BindingSha256 => Identity.ReviewSha256;
    public string AdmissionSha256 => Identity.AdmissionSha256;
    public bool ExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool Verified => false;

    public static string ContractIdentity(EvaluationPlanningInput input, string evaluatorSha256, JsonElement contract)
    {
        if (!Sha256Hex.IsValid(evaluatorSha256))
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        var coverageSha256 = EvaluationContractCoverage.ValidateContract(input, contract);
        return CanonicalJson.Hash(new
        {
            schemaVersion = 1,
            kind = "behavioral-contract-review-v2",
            input.Scope.TaskId,
            input.Scope.PlanSha256,
            input.Scope.SpecificationSha256,
            input.Scope.ArchitectureSha256,
            input.CriteriaSha256,
            evaluatorSha256,
            contractId = EvaluationContractCoverage.ContractId,
            coverageSha256,
        }).Value;
    }

    // Only future trusted host review persistence and pinned binder may supply these values.
    // Until V8 provides actual reviewed evidence, null fails closed. No synthetic provider is registered.
    public static EvaluationReviewBinding Prepare(EvaluationPlanningInput input, BehavioralReviewEvidence? reviewed,
        JsonElement hostPreview)
    {
        if (reviewed is null || reviewed.State != "Reviewed" || !HexId.IsValid(reviewed.Id) ||
            reviewed.ProjectId != input.Scope.TaskId)
        {
            throw new DomainException(ErrorCode.BehavioralContractReviewRequired);
        }

        if (reviewed.ContractSha256 != ContractIdentity(input, reviewed.EvaluatorSha256, reviewed.Contract))
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        var coverage = EvaluationContractCoverage.ValidateContract(input, reviewed.Contract);
        var admission = ValidatePreview(input, reviewed.EvaluatorSha256, coverage, hostPreview);
        var binding = CanonicalJson.Hash(new
        {
            schemaVersion = 1,
            kind = "evaluation-plan-review-only",
            input.BindingSha256,
            reviewId = reviewed.Id,
            reviewed.ContractSha256,
            reviewed.EvaluatorSha256,
            coverage,
            admission,
            descriptorSha256 = Sha256Hex.Of(hostPreview.GetRawText()).Value,
        }).Value;
        var scope = input.Scope;
        var identity = new NativeEvaluationIdentity(scope.TaskId, scope.EngineeringRunId, reviewed.Id,
            scope.PlanSha256, scope.SpecificationSha256, scope.ArchitectureSha256, scope.Model,
            input.Archive.SourceFingerprint, input.Archive.ScopeSha256, input.Archive.LineageSha256,
            input.Archive.ArchiveSha256, input.Archive.BindingSha256, input.CriteriaSha256, input.BindingSha256,
            binding, admission, hostPreview.GetProperty("candidateSha256").GetString()!,
            reviewed.ContractSha256, reviewed.EvaluatorSha256, NativeEvaluationIdentity.CurrentProfileSha256());
        identity.RequireValid();
        return new EvaluationReviewBinding(identity);
    }

    /// <summary>
    /// Pure acknowledgement check, not a durable review transition. Future persistence must recapture
    /// current inputs and the actual reviewed receipt within the write transaction.
    /// </summary>
    public void RequireAcknowledgement(EvaluationReviewBinding current, string? confirmation)
    {
        if (current.BindingSha256 != BindingSha256 || current.AdmissionSha256 != AdmissionSha256)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        if (confirmation != "REVIEW EVALUATION " + BindingSha256)
        {
            throw new DomainException(ErrorCode.EvaluationPlanConfirmationRequired);
        }
    }

    private static string ValidatePreview(EvaluationPlanningInput input, string evaluatorSha256, string coverage,
        JsonElement preview)
    {
        var scope = input.Scope;
        if (!EvaluationContractCoverage.Exact(preview, [.. AdmissionFields, "admissionSha256", "status",
                "executionEnabled", "runtimeQualified", "generatedArtifactVerified", "blockers"]) ||
            preview.GetRawText().Length > 90000 ||
            preview.GetProperty("schemaVersion").ValueKind != JsonValueKind.Number ||
            !preview.GetProperty("schemaVersion").TryGetInt32(out var version) || version != 1 ||
            !Matches("status", "ADMISSION_PREVIEW_ONLY") || !Matches("taskId", scope.TaskId) ||
            !Matches("runId", scope.EngineeringRunId) || !Matches("planSha256", scope.PlanSha256) ||
            !Matches("specificationSha256", scope.SpecificationSha256) ||
            !Matches("architectureSha256", scope.ArchitectureSha256) ||
            !Matches("sourceFingerprint", scope.SourceFingerprint) || !Matches("scopeSha256", scope.ScopeSha256) ||
            !Matches("archiveSha256", input.Archive.ArchiveSha256) || !Matches("model", scope.Model) ||
            !Matches("contractId", EvaluationContractCoverage.ContractId) || !Matches("evaluatorSha256", evaluatorSha256) ||
            !Matches("candidateSha256", CandidateHash(input, evaluatorSha256)) ||
            !Off(preview, "executionEnabled", "runtimeQualified", "generatedArtifactVerified") ||
            !ValidBlockers(preview.GetProperty("blockers")) ||
            !ValidQualification(preview.GetProperty("qualification"), evaluatorSha256) ||
            EvaluationContractCoverage.ValidateMappings(input, preview.GetProperty("mappings")) != coverage)
        {
            throw new DomainException(ErrorCode.EvaluationDescriptorNotCurrent);
        }

        // Legacy Node emits this exact ordered JSON.stringify object. Preserve raw values (including
        // Unicode in criterion text) instead of substituting the v2 canonical encoding for this wire hash.
        var raw = "{" + string.Join(",", AdmissionFields.Select(key =>
            JsonSerializer.Serialize(key) + ":" + preview.GetProperty(key).GetRawText())) + "}";
        var admission = Sha256Hex.Of(raw).Value;
        if (!Matches("admissionSha256", admission))
        {
            throw new DomainException(ErrorCode.EvaluationDescriptorNotCurrent);
        }

        return admission;

        bool Matches(string key, string? value) => EvaluationContractCoverage.IsString(preview, key, value);
    }

    // Candidate metadata is restricted to ASCII paths, identifiers, local model names and digests.
    // Property order follows the reviewed legacy candidate module, not canonical v2 sorting.
    private static string CandidateHash(EvaluationPlanningInput input, string evaluatorSha256)
    {
        var scope = input.Scope;
        return Sha256Hex.Of(JsonSerializer.Serialize(new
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
            evaluatorVersion = EvaluationContractCoverage.ContractId,
            evaluatorSha256,
            checks = EvaluationContractCoverage.Cases,
            files = scope.Files.Select(f => new { path = f.Path, sha256 = f.Sha256, utf8Bytes = f.Utf8Bytes }),
        })).Value;
    }

    // This is metadata/shape validation only; the actual pinned binder must verify the raw fixture
    // receipt and local image. A plausible synthetic qualification object proves neither.
    private static bool ValidQualification(JsonElement item, string evaluatorSha256) =>
        EvaluationContractCoverage.Exact(item, "receiptSha256", "recordedAtUtc", "imageId", "registryDigest",
            "seccompSha256", "fixturePidLimit", "evaluatorSha256", "driverSha256", "guestSha256",
            "hostProvenanceEstablished", "runtimeQualified", "executionEnabled") &&
        new[] { "receiptSha256", "seccompSha256", "evaluatorSha256", "driverSha256", "guestSha256" }.All(key =>
            item.GetProperty(key).ValueKind == JsonValueKind.String && Sha256Hex.IsValid(item.GetProperty(key).GetString())) &&
        EvaluationContractCoverage.IsString(item, "evaluatorSha256", evaluatorSha256) &&
        PrefixedDigest(item.GetProperty("imageId"), "sha256:") &&
        PrefixedDigest(item.GetProperty("registryDigest"), "mcr.microsoft.com/playwright@sha256:") &&
        item.GetProperty("recordedAtUtc").ValueKind == JsonValueKind.String &&
        item.GetProperty("recordedAtUtc").TryGetDateTimeOffset(out _) &&
        item.GetProperty("fixturePidLimit").ValueKind == JsonValueKind.Number &&
        item.GetProperty("fixturePidLimit").TryGetInt32(out var pidLimit) && pidLimit == 256 &&
        Off(item, "hostProvenanceEstablished", "runtimeQualified", "executionEnabled");

    private static bool PrefixedDigest(JsonElement item, string prefix) =>
        item.ValueKind == JsonValueKind.String && item.GetString() is { } text &&
        text.StartsWith(prefix, StringComparison.Ordinal) && Sha256Hex.IsValid(text[prefix.Length..]);

    private static bool Off(JsonElement item, params string[] fields) =>
        fields.All(key => item.GetProperty(key).ValueKind == JsonValueKind.False);

    private static bool ValidBlockers(JsonElement item) =>
        item.ValueKind == JsonValueKind.Array && item.GetArrayLength() == 3 &&
        item.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String) &&
        item.EnumerateArray().Select(e => e.GetString()).SequenceEqual(new[]
        {
            "HOST_PROVENANCE_NOT_ESTABLISHED", "EXECUTION_ADAPTER_NOT_QUALIFIED",
            "DURABLE_OWNER_EXECUTION_AUTHORIZATION_REQUIRED",
        });
}
