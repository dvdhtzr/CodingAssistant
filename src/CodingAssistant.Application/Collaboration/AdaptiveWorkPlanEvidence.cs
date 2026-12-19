using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Collaboration;

public sealed record AdaptivePlanReference(string ProposalId, AdaptiveRemediationView? Remediation, string? Refusal);

/// <summary>Readback of the revisioned operational graph and independently classified repair work.
/// Neither this projection nor its remediation plans modify the approved implementation outline.</summary>
public sealed record AdaptiveWorkPlanEvidence(string ProjectId, string? PlanSha256, string? RunId, string? SourceSha256,
    WorkPlanGraph? OperationalGraph, CollaborationView? Session, IReadOnlyList<AdaptivePlanReference> RemediationPlans)
{
    public bool ApprovedPlanChanged => false;
    public bool PlanChangeAuthorized => false;
    public bool SourceWriteAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool Verified => false;
}

public interface IAdaptiveWorkPlanEvidenceReader
{
    Task<AdaptiveWorkPlanEvidence> ReadAsync(ProjectId project, CancellationToken cancellation);
}
