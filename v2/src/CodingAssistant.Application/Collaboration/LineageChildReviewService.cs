using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Collaboration;

public sealed record LineageChildReviewView(string ReviewId, string Role, string JobState, string ReviewState,
    string BindingSha256, string? ReportsSha256, string? ErrorCode);

public interface ILineageChildReviewStore
{
    Task<DelegatedReviewAdmission?> AdmitNextAsync(ProjectId project, JobId predecessor, AgentRole role,
        string model, string modelDigest, DateTimeOffset now, CancellationToken cancellation);
}

/// <summary>Dispatches one fresh independent review at a time, only after the predecessor is durably successful.
/// The job queue is a notification; persisted origin and source checks remain the authority.</summary>
public sealed class LineageChildReviewService(ILineageChildReviewStore store, RoleModelService models,
    IModelCatalog catalog, JobRunner jobs, TimeProvider clock)
{
    internal async Task AdvanceAsync(ProjectId project, JobId predecessor, AgentRole role, CancellationToken cancellation)
    {
        var model = await models.InstalledAsync(project, role, cancellation);
        var digest = await catalog.DigestAsync(model, cancellation);
        if (!Sha256Hex.IsValid(digest))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        var admission = await store.AdmitNextAsync(project, predecessor, role, model, digest!, clock.GetUtcNow(), cancellation);
        if (admission is { Created: true })
        {
            await jobs.SchedulePersistedAsync(admission.Id, CancellationToken.None);
        }
    }
}
