using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Engineering;

/// <summary>Opt-in owner-local diagnostic evidence; not behavioral verification or execution authority.</summary>
public static class BoundedSourceDiagnostic
{
    public const string Marker = "Source prequalification: calculation-journal-source-diagnostic-v1";
    public const string SpecificationPrefix = "# Calculation Journal — static-web qualification\n\nBounded cohort: v8-source-diagnostic-v1\n\n";
    public const string Version = "calculation-journal-source-diagnostic-v1";
    public static readonly string ContractAwareDraftSha256 = Sha256Hex.Of(
        "v8-contract-aware-d6-v1:9ee711be1e5880367efde5ff3f258f69770bfadb1e4819e03e2547cbd009f031").Value;
    public static string CorrectiveDraftSha256 => Sha256Hex.Of("v8-corrective-qualification-d11-v1:" + ContractAwareDraftSha256).Value;

    public static bool CorrectiveProfile(EngineeringRunState state) =>
        state.Planning.Specification?.Content.StartsWith(PreparationSpecificationPrefix, StringComparison.Ordinal) == true &&
        state.Planning.LatestPlan?.Outline.TestStrategy.Contains(PreparationMarker, StringComparer.Ordinal) == true &&
        state.Planning.Architecture.StaticWeb &&
        state.Planning.LatestPlan?.Outline.TestStrategy.Contains(EngineeringSourceQuality.PlanMarker, StringComparer.Ordinal) == true;

    public const string PreparationMarker = "Qualification preparation: v8-contract-aware-d6-v1; no generation authority";
    public const string PreparationSpecificationPrefix = SpecificationPrefix + "Contract-aware D6 preparation only. No generation authority.\n\n";

    public static bool Required(VerificationSource source) =>
        source.State.Planning.Specification?.Content.StartsWith(SpecificationPrefix, StringComparison.Ordinal) == true ||
        source.State.Planning.LatestPlan?.Outline.TestStrategy.Contains(Marker, StringComparer.Ordinal) == true;

    public static void RequireCurrent(VerificationSource source)
    {
        if (Required(source) && !source.SourceDiagnosticCurrent)
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }
    }

    public static string CriteriaSha256(VerificationSource source) => CanonicalJson.Hash(
        source.State.Planning.LatestPlan!.Outline.Tasks.SelectMany(task =>
            task.AcceptanceCriteria.Select((criterion, index) => new { Id = task.Id + ":" + (index + 1), Text = criterion })).ToArray()).Value;
}

/// <summary>Internal owner-local grant; not an HTTP request field or execution grant.</summary>
public sealed record BoundedGenerationAdmission(string CommissionBindingSha256, string DraftSha256, string Scenario,
    string RequestId, string ProjectId, string PlanSha256, string Model)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
}

public sealed record BoundedSourceDiagnosticReceipt(string Version, string ProjectId, string RunId,
    string SourceSha256, string LineageSha256, string PlanSha256, string SpecificationSha256,
    string ArchitectureSha256, string CriteriaSha256, string CommissionBindingSha256, string DiagnosticSha256,
    string PackageSha256, string ResultSha256, string Disposition)
{
    public string Digest() => CanonicalJson.Hash(this).Value;

    public bool Matches(ProjectId project, VerificationSource source) =>
        Version == BoundedSourceDiagnostic.Version && BoundedSourceDiagnostic.Required(source) &&
        source.LatestSource && source.State.Run.Status == EngineeringRunStatus.Generated &&
        ProjectId == project.Value && RunId == source.State.Run.Id &&
        SourceSha256 == source.State.SourceFingerprint() && LineageSha256 == source.LineageSha256 &&
        PlanSha256 == source.State.Run.PlanSha256 && SpecificationSha256 == source.State.Run.SpecificationSha256 &&
        ArchitectureSha256 == source.State.Run.ArchitectureSha256 &&
        CriteriaSha256 == BoundedSourceDiagnostic.CriteriaSha256(source) &&
        Disposition == "NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS" &&
        new[] { SourceSha256, LineageSha256, PlanSha256, SpecificationSha256, ArchitectureSha256, CriteriaSha256,
            CommissionBindingSha256, DiagnosticSha256, PackageSha256, ResultSha256 }.All(Sha256Hex.IsValid);
}
