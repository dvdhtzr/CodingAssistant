using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

public sealed record BehavioralDriverBinding(string Version, string EvaluatorSha256, string EvidenceSha256,
    IReadOnlyList<string> Capabilities);

public sealed record BehavioralMappingCriterionReceipt(string CriterionId, string CriterionTextSha256,
    IReadOnlyList<string> Cases, string MatchSha256);

public sealed record BehavioralMappingBinding(string Version, string ProjectId, string RunId, string SourceSha256,
    string LineageSha256, string PlanSha256, string SpecificationSha256, string ArchitectureSha256,
    string PreviewSha256, string ProjectionSha256, string ContractSha256, BehavioralDriverBinding Driver,
    string CriteriaSha256, int CriterionCount);

public sealed record BehavioralMappingProposal(BehavioralMappingBinding Binding, BehavioralCoveragePreview Preview,
    IReadOnlyList<BehavioralMappingCriterionReceipt> Criteria)
{
    public string ApprovalSha256 => CanonicalJson.Hash(Binding).Value;
    public string Confirmation => "APPROVE COVERAGE MAPPING " + ApprovalSha256;
    public bool CoverageAuthorized => false;
}

public sealed record BehavioralMappingApprovalRequest(BehavioralCoveragePreviewRequest? Proposal, string? Confirmation);

public sealed record BehavioralMappingApprovalView(string Id, BehavioralMappingBinding Binding,
    IReadOnlyList<BehavioralMappingCriterionReceipt> Criteria, DateTimeOffset ApprovedUtc, string State, bool Current,
    BehavioralCoveragePreview? Preview)
{
    public bool MappingApproved => State == "Approved" && Current;
    // Advisory QA and discrepancy authority are separate, later integration gates.
    public bool CoverageAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool ProductAccepted => false;
}

public interface IBehavioralMappingStore
{
    Task<BehavioralMappingProposal> PrepareAsync(ProjectId project, BehavioralCoveragePreviewRequest proposal, CancellationToken cancellation);
    Task<BehavioralMappingApprovalView> ApproveAsync(ProjectId project, BehavioralMappingApprovalRequest request, CancellationToken cancellation);
    Task<BehavioralMappingApprovalView> GetAsync(ProjectId project, string id, CancellationToken cancellation);
    Task<BehavioralMappingApprovalView> RevokeAsync(ProjectId project, string id, string? confirmation, CancellationToken cancellation);
}
