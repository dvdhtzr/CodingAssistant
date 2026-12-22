using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

public sealed record StartLeadReviewRequest(string? RunId, string? SourceSha256);

public sealed record LeadReviewView(string Id, string ProjectId, string RunId, string Model, string ModelDigest,
    string SourceSha256, string PlanSha256, string LineageSha256, string BindingSha256, string State, string? ErrorCode,
    DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, bool Current, string Disposition,
    IReadOnlyList<LeadReviewFile> Reports)
{
    public bool Verified => false;
    public bool ExecutionEnabled => false;
}

public sealed record LeadReviewWork(LeadReviewRun Review, EngineeringRunState Source, string Objective);

public sealed record LeadReviewCandidate(string Path, string SourceSha256, LeadReviewResult Result)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public RoleKnowledgeEvidence? KnowledgeEvidence { get; init; }
}

public interface ILeadReviewStore
{
    // The durable review and job are created in one transaction.
    Task<LeadReviewRun> AdmitAsync(ProjectId projectId, StartLeadReviewRequest request, string model,
        string modelDigest, DateTimeOffset now, CancellationToken cancellation, AgentRole role = AgentRole.LeadSoftwareEngineer);

    Task<LeadReviewView?> LatestAsync(ProjectId projectId, CancellationToken cancellation);

    Task<LeadReviewView> GetAsync(ProjectId projectId, JobId id, CancellationToken cancellation);

    Task<QaReviewView?> LatestQaAsync(ProjectId projectId, CancellationToken cancellation);

    Task<QaReviewView> GetQaAsync(ProjectId projectId, JobId id, CancellationToken cancellation);

    Task<LeadReviewWork> RequireWorkAsync(ProjectId projectId, JobId id, string? binding, CancellationToken cancellation,
        AgentRole role = AgentRole.LeadSoftwareEngineer);

    Task CompleteAsync(ProjectId projectId, JobId id, string? binding, IReadOnlyList<LeadReviewCandidate> results,
        DateTimeOffset now, CancellationToken cancellation);

    Task CompleteQaAsync(ProjectId projectId, JobId id, string? binding, IReadOnlyList<QaReviewCandidate> results,
        DateTimeOffset now, CancellationToken cancellation);

    /// <summary>Saves why one answer was not accepted: file, attempt and host category, never the model's text.</summary>
    Task RecordRejectionAsync(ProjectId projectId, JobId id, string path, int attempt, string category,
        DateTimeOffset now, CancellationToken cancellation, AgentRole role = AgentRole.LeadSoftwareEngineer);

    /// <summary>Saves how many unproven optional quotes of one accepted QA answer were left out, never their text.</summary>
    Task RecordEvidenceLeftOutAsync(ProjectId projectId, JobId id, string path, int leftOut, DateTimeOffset now,
        CancellationToken cancellation);

    Task<bool> StopAsync(ProjectId projectId, JobId id, LeadReviewState state, ErrorCode? error,
        DateTimeOffset now, CancellationToken cancellation, AgentRole role = AgentRole.LeadSoftwareEngineer);

    Task RecoverAsync(DateTimeOffset now, CancellationToken cancellation);
}

public sealed class LeadReviewService(ILeadReviewStore store, JobRunner jobs, IModelCatalog catalog,
    ModelDefaults defaults, IActivityNotifier notifier, TimeProvider clock)
{
    public const string JobKind = "review.lead";

    public async Task<LeadReviewView> StartAsync(ProjectId projectId, StartLeadReviewRequest request,
        CancellationToken cancellation)
    {
        var id = await AdmitAndScheduleAsync(projectId, request, AgentRole.LeadSoftwareEngineer, cancellation);
        return await store.GetAsync(projectId, id, cancellation);
    }

    internal async Task<JobId> AdmitAndScheduleAsync(ProjectId projectId, StartLeadReviewRequest request,
        AgentRole role, CancellationToken cancellation)
    {
        _ = HexId.Require(request.RunId);
        _ = Sha256Hex.Parse(request.SourceSha256);
        // New independent reviews use the owner-local configured roster, never a request/model override.
        var model = Domain.Inference.ModelName.Require(role == AgentRole.QaEngineer ? defaults.Qa : defaults.Reviewer);
        if (!(await catalog.ListAsync(cancellation)).Contains(model, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.ModelNotInstalled);
        }

        var digest = await catalog.DigestAsync(model, cancellation);
        if (!Sha256Hex.IsValid(digest))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        var review = await store.AdmitAsync(projectId, request, model, digest!, clock.GetUtcNow(), cancellation, role);
        await jobs.SchedulePersistedAsync(review.Id, CancellationToken.None);
        return review.Id;
    }

    public Task<LeadReviewView?> LatestAsync(ProjectId projectId, CancellationToken cancellation) =>
        store.LatestAsync(projectId, cancellation);

    public Task<LeadReviewView> GetAsync(ProjectId projectId, string reviewId, CancellationToken cancellation) =>
        store.GetAsync(projectId, JobId.Parse(reviewId), cancellation);

    public async Task<LeadReviewView> CancelAsync(ProjectId projectId, string reviewId, CancellationToken cancellation)
    {
        var id = JobId.Parse(reviewId);
        await CancelCoreAsync(projectId, id, AgentRole.LeadSoftwareEngineer, cancellation);
        return await store.GetAsync(projectId, id, cancellation);
    }

    internal async Task CancelCoreAsync(ProjectId projectId, JobId id, AgentRole role, CancellationToken cancellation)
    {
        if (await store.StopAsync(projectId, id, LeadReviewState.Cancelled, null, clock.GetUtcNow(), cancellation, role))
        {
            await jobs.CancelAsync(id, CancellationToken.None);
            await notifier.NotifyAsync(projectId, CancellationToken.None);
        }
    }

    public Task RecoverAsync(CancellationToken cancellation) => store.RecoverAsync(clock.GetUtcNow(), cancellation);
}
