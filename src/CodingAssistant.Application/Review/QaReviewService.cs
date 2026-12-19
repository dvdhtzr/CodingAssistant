using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Review;

public sealed class QaReviewService(ILeadReviewStore store, LeadReviewService lifecycle)
{
    public const string JobKind = "review.qa";

    public async Task<QaReviewView> StartAsync(ProjectId projectId, StartLeadReviewRequest request, CancellationToken cancellation)
    {
        var id = await lifecycle.AdmitAndScheduleAsync(projectId, request, AgentRole.QaEngineer, cancellation);
        return await store.GetQaAsync(projectId, id, cancellation);
    }

    public Task<QaReviewView?> LatestAsync(ProjectId projectId, CancellationToken cancellation) =>
        store.LatestQaAsync(projectId, cancellation);

    public Task<QaReviewView> GetAsync(ProjectId projectId, string reviewId, CancellationToken cancellation) =>
        store.GetQaAsync(projectId, JobId.Parse(reviewId), cancellation);

    public async Task<QaReviewView> CancelAsync(ProjectId projectId, string reviewId, CancellationToken cancellation)
    {
        var id = JobId.Parse(reviewId);
        await lifecycle.CancelCoreAsync(projectId, id, AgentRole.QaEngineer, cancellation);
        return await store.GetQaAsync(projectId, id, cancellation);
    }
}
