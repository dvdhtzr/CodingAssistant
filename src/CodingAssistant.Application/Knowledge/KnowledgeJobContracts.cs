using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Knowledge;

public sealed record KnowledgeEngineeringRequest(int PlanRevision, string PlanSha256, KnowledgeJobSelection Knowledge);

public sealed record KnowledgeReviewRequest(string RunId, string SourceSha256, KnowledgeJobSelection Knowledge);

/// <summary>Existing canonical plan plus the previous run identity observed at preview.</summary>
public sealed record KnowledgeEngineeringWork(int PlanRevision, string PlanSha256, int SpecificationVersion,
    string SpecificationSha256, string ArchitectureSha256, string? PreviousRunId)
{
    public static KnowledgeEngineeringWork From(ImplementationPlan plan, string? previousRunId) =>
        new(plan.Revision, plan.PlanSha256, plan.SpecificationVersion, plan.SpecificationSha256,
            plan.ArchitectureSha256, previousRunId);

    public string Digest(ProjectId projectId) => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-knowledge-engineering-admission-v1",
        projectId = projectId.Value,
        work = this,
    }).Value;
}

public interface IEngineeringKnowledgeStore
{
    Task<KnowledgeEngineeringWork> PreviewAsync(ProjectId projectId, int planRevision, string planSha256,
        CancellationToken cancellation);

    Task<EngineeringRunState> AdmitAsync(ProjectId projectId, KnowledgeEngineeringWork work,
        KnowledgeJobGrant grant, string? confirmation, DateTimeOffset now, CancellationToken cancellation);

    Task RequireJobAsync(JobContext job, bool queued, DateTimeOffset now, CancellationToken cancellation);

    Task RequireTaskAsync(JobContext job, string workItemId, string workSha256, DateTimeOffset now,
        CancellationToken cancellation);

    Task CommitAsync(JobContext job, string workItemId, EngineeringResult result, RoleKnowledgeEvidence evidence,
        IAtlasLedger ledger, DateTimeOffset now, CancellationToken cancellation);
}

public interface IReviewKnowledgeStore
{
    Task<LeadReviewBinding> PreviewAsync(ProjectId projectId, string runId, string sourceSha256,
        string model, string modelDigest, CancellationToken cancellation);

    Task<LeadReviewRun> AdmitAsync(ProjectId projectId, LeadReviewBinding expected, AgentRole role,
        KnowledgeJobGrant grant, string? confirmation, DateTimeOffset now, CancellationToken cancellation);
}
