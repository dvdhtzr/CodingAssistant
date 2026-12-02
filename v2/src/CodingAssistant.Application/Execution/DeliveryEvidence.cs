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
public sealed record DeliveryEvidence(string ProjectId, string? RunId, string? SourceSha256, string? LineageSha256,
    string? PlanSha256, string? SpecificationSha256, string? ArchitectureSha256, bool CurrentSource,
    bool ImplementationComplete, IReadOnlyList<string> Blockers, IReadOnlyList<DeliveryWork> Work,
    IReadOnlyList<DeliverySmoke> Smoke, IReadOnlyList<ArchitectureChoice> Decisions,
    IReadOnlyList<string> RequiredVerification, IReadOnlyList<string> PlannedRisks,
    DeliveryVerification Verification, IReadOnlyList<DeliveryArtifact> Artifacts)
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
