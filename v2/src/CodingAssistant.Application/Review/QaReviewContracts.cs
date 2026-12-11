using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

public sealed record QaReviewRequest(LeadReviewRequest Snapshot, EngineeringRunStatus SourceStatus);

public sealed record QaReviewResult(QaFileAssessment Assessment, string ResponseSha256);

public interface IQaSourceReviewer
{
    Task<QaReviewResult> ReviewAsync(QaReviewRequest request, CancellationToken cancellation);
}

public sealed record QaReviewCandidate(string Path, string SourceSha256, QaReviewResult Result)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public RoleKnowledgeEvidence? KnowledgeEvidence { get; init; }
}

public sealed record QaReviewView(string Id, string ProjectId, string RunId, string Model, string ModelDigest,
    string SourceSha256, string PlanSha256, string LineageSha256, string BindingSha256, string State, string? ErrorCode,
    DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, bool Current, string Disposition, IReadOnlyList<QaReviewFile> Reports,
    IReadOnlyList<QaCriterionCoverage> Criteria)
{
    public bool Verified => false;
    public bool ExecutionEnabled => false;
    public string VerificationStatus => "RequiresTesting";
}
