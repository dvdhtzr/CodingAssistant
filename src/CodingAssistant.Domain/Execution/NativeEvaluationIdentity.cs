using System.Text.Json.Serialization;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>
/// Immutable snapshot of host-validated planning, source, behavioral review and runtime profile identity.
/// This value is not evidence on its own. Persistence must reconstruct it from authoritative inputs
/// in the same transaction before every transition; never accept it from a client or model.
/// </summary>
public sealed record NativeEvaluationIdentity(
    string ProjectId, string RunId, string BehavioralReviewId, string PlanSha256, string SpecificationSha256,
    string ArchitectureSha256, string Model, string SourceFingerprint, string ScopeSha256, string LineageSha256,
    string ArchiveSha256, string ArchiveBindingSha256, string CriteriaSha256, string InputSha256,
    string ReviewSha256, string AdmissionSha256, string CandidateSha256, string ContractSha256,
    string EvaluatorSha256, string ProfileSha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CoverageAuthoritySha256 = null)
{
    public static string CurrentProfileSha256() =>
        CanonicalJson.Hash(RuntimeProfiles.Find("static-web") ??
            throw new DomainException(ErrorCode.EvaluationRuntimeUnqualified)).Value;

    public void RequireValid()
    {
        if (!HexId.IsValid(ProjectId) || !HexId.IsValid(RunId) || !HexId.IsValid(BehavioralReviewId) ||
            string.IsNullOrWhiteSpace(Model) || Model.Any(char.IsControl) ||
            !new[] { PlanSha256, SpecificationSha256, ArchitectureSha256, SourceFingerprint, ScopeSha256,
                LineageSha256, ArchiveSha256, ArchiveBindingSha256, CriteriaSha256, InputSha256, ReviewSha256,
                AdmissionSha256, CandidateSha256, ContractSha256, EvaluatorSha256, ProfileSha256 }.All(Sha256Hex.IsValid) ||
            ProfileSha256 != CurrentProfileSha256() || (CoverageAuthoritySha256 is not null && !Sha256Hex.IsValid(CoverageAuthoritySha256)))
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }
    }
}
