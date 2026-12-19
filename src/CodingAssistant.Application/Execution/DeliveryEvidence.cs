using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

public sealed record DeliveryWork(string Id, string Title, string State, IReadOnlyList<string> AcceptanceCriteria);
public sealed record DeliveryArtifact(string Path, string Sha256);
public sealed record DeliverySmoke(string Id, string RunId, string SourceSha256, string State, string? Status,
    bool Current, bool CleanupConfirmed);
public sealed record DeliveryVerification(string StaticReviewStatus, string BuildStatus, string FunctionalStatus,
    string? RuntimeProfileId, string RuntimeQualificationStatus, IReadOnlyList<string> MandatoryRuntimeChecks,
    string Stage);
public sealed record DeliveryIndependentReview(string Role, string ReviewId, string RunId, string SourceSha256,
    string LineageSha256, string BindingSha256, string? ReportsSha256, string Model, string ModelDigest,
    string State, bool Current, int Findings, int BlockingFindings, int AcceptedReports);

public sealed record DeliveryLineage(string AuthorizationId, string ApprovalSha256, string State,
    int ConsumedAdmissions, int RemainingAdmissions, int OpenConcerns, bool Current, string? Reason,
    IReadOnlyList<DeliveryRepair> Repairs);

public sealed record DeliveryRepair(string JobId, string ParentRunId, string ChildRunId, string BindingSha256,
    string Strategy, string JobState, string? RecheckJobId, string? RecheckState, string? RecheckVerdictsSha256);

public sealed record DeliveryNativePlan(string ReviewId, string ReviewState, string ReviewSha256,
    string? ProposalId, string? ProposalState, bool MatchesCurrentSavedSource);

/// <summary>Planning history only; fresh host evidence and qualified runtime results are separate requirements.</summary>
public sealed record DeliveryAcceptancePreparation(DeliveryNativePlan? NativePlan, bool NativeCleanupPending,
    IReadOnlyList<string> RequiredEvidence)
{
    public bool NativePlanRevalidated => false;
    public bool RuntimeResultsAccepted => false;
    public bool ProductAcceptanceAvailable => false;
}

public sealed record DeliveryEvidence(string ProjectId, string? RunId, string? SourceSha256, string? LineageSha256,
    string? PlanSha256, string? SpecificationSha256, string? ArchitectureSha256, bool CurrentSource,
    bool ImplementationComplete, IReadOnlyList<string> Blockers, IReadOnlyList<DeliveryWork> Work,
    IReadOnlyList<DeliverySmoke> Smoke, IReadOnlyList<ArchitectureChoice> Decisions,
    IReadOnlyList<string> RequiredVerification, IReadOnlyList<string> PlannedRisks,
    DeliveryVerification Verification, IReadOnlyList<DeliveryArtifact> Artifacts,
    IReadOnlyList<DeliveryIndependentReview>? IndependentReviews = null, DeliveryLineage? RepairLineage = null,
    BehavioralReviewView? BehavioralReview = null, DeliveryAcceptancePreparation? AcceptancePreparation = null,
    BehavioralCoverageReadback? BehavioralCoverage = null)
{
    // V8 must supply exact independent review and acceptance evidence. A qualified
    // fixture or a source-smoke receipt alone cannot move this frontier.
    public bool EngineeringComplete => false;
    public bool ProductAccepted => false;
    public bool DeliveryAllowed => false;
    public bool ExecutionEnabled => false;
    public bool Verified => false;
}

public interface IDeliveryEvidenceReader
{
    Task<DeliveryEvidence> ReadAsync(ProjectId projectId, CancellationToken cancellation);
}
