using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

public sealed record BehavioralAdvisoryAdmission(string Id, string MappingApprovalId, bool Created);
public sealed record BehavioralDiscrepancy(string MappingApprovalId, string ReviewId, string ReviewBindingSha256,
    string CriterionId, string MatchSha256, string OriginalReceiptSha256, string OriginalVerdict)
{
    public string DiscrepancySha256 => CanonicalJson.Hash(new
    {
        Version = "behavioral-discrepancy-v1",
        MappingApprovalId,
        ReviewId,
        ReviewBindingSha256,
        CriterionId,
        MatchSha256,
        OriginalReceiptSha256,
        OriginalVerdict,
    }).Value;

    public string Confirmation => "ACCEPT MATCHED EVIDENCE " + DiscrepancySha256;
}

public sealed record BehavioralDiscrepancyDecision(string DiscrepancySha256, string Decision, DateTimeOffset DecidedUtc);
public sealed record BehavioralAdvisoryCriterion(BehavioralCriterionReceipt OriginalReceipt, string MatchSha256,
    BehavioralDiscrepancy? Discrepancy, BehavioralDiscrepancyDecision? OwnerDecision);

public sealed record BehavioralAdvisoryView(string Id, string MappingApprovalId, string BindingSha256,
    string JobState, string State, bool Current, string Model, string ModelDigest,
    IReadOnlyList<BehavioralAdvisoryCriterion> Criteria, string? ErrorCode)
{
    public bool ReadyForCoverageIntegration => Current && State == "AdvisoryResolved";
    public bool CoverageAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool ProductAccepted => false;
}

public sealed record ResolveBehavioralDiscrepancyRequest(string? Confirmation);

public sealed record BehavioralCoverageAuthority(string Version, string ProjectId, string RunId, string MappingApprovalId,
    string AdvisoryReviewId, string AdvisoryBindingSha256, string SourceSha256, string LineageSha256,
    string ContractSha256, string EvaluatorSha256, string DriverEvidenceSha256, string CriteriaEvidenceSha256,
    int CriterionCount)
{
    public string AuthoritySha256 => CanonicalJson.Hash(new
    {
        Version,
        ProjectId,
        RunId,
        MappingApprovalId,
        AdvisoryReviewId,
        AdvisoryBindingSha256,
        SourceSha256,
        LineageSha256,
        ContractSha256,
        EvaluatorSha256,
        DriverEvidenceSha256,
        CriteriaEvidenceSha256,
        CriterionCount,
    }).Value;
    public bool ExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool ProductAccepted => false;
}

public sealed record BehavioralCoverageReadback(BehavioralCoverageAuthority Authority, bool MatchesCurrentSavedEvidence,
    bool DriverRevalidated)
{
    public bool ExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool ProductAccepted => false;
}

public interface IBehavioralAdvisoryStore
{
    Task<BehavioralCoverageAuthority> SealAsync(ProjectId project, JobId id, CancellationToken cancellation);
    Task<(JobId Id, bool Created)> AdmitAdvisoryAsync(ProjectId project, string mappingId, string model, string digest,
        CancellationToken cancellation);
    Task<BehavioralAdvisoryView> GetAdvisoryAsync(ProjectId project, JobId id, CancellationToken cancellation);
    Task<BehavioralAdvisoryView> ResolveAsync(ProjectId project, JobId id, string discrepancySha256, string? confirmation,
        CancellationToken cancellation);
}

public sealed class BehavioralAdvisoryService(IBehavioralAdvisoryStore store, ModelDefaults defaults, IModelCatalog catalog,
    JobRunner jobs)
{
    public async Task<BehavioralAdvisoryAdmission> StartAsync(ProjectId project, string mappingId, CancellationToken cancellation)
    {
        _ = Sha256Hex.Parse(mappingId);
        var model = ModelName.Require(defaults.ForRole(AgentRole.QaEngineer));
        if (!(await catalog.ListAsync(cancellation)).Contains(model, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.ModelNotInstalled);
        }

        var digest = await catalog.DigestAsync(model, cancellation);
        if (!Sha256Hex.IsValid(digest))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        var admission = await store.AdmitAdvisoryAsync(project, mappingId, model, digest!, cancellation);
        if (admission.Created)
        {
            await jobs.SchedulePersistedAsync(admission.Id, CancellationToken.None);
        }

        return new(admission.Id.Value, mappingId, admission.Created);
    }

    public Task<BehavioralCoverageAuthority> SealAsync(ProjectId project, string id, CancellationToken cancellation) =>
        store.SealAsync(project, JobId.Parse(id), cancellation);

    public Task<BehavioralAdvisoryView> GetAsync(ProjectId project, string id, CancellationToken cancellation) =>
        store.GetAdvisoryAsync(project, JobId.Parse(id), cancellation);

    public Task<BehavioralAdvisoryView> ResolveAsync(ProjectId project, string id, string discrepancy, string? confirmation,
        CancellationToken cancellation) => store.ResolveAsync(project, JobId.Parse(id), discrepancy, confirmation, cancellation);
}

// Deliberately distinct job kind and binding. Reuse the receipt-bound QA protocol, never the legacy authority.
public sealed class BehavioralAdvisoryHandler(BehavioralReviewHandler review) : IJobHandler
{
    public const string JobKind = "review.behavioral-advisory";
    public string Kind => JobKind;

    public Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation) => review.RunAsync(job, cancellation);
}
