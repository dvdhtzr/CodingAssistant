using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Reviews;

namespace CodingAssistant.Application.Reviews;

/// <summary>
/// Reviews of a saved snapshot that the owner asks for. The result is places to read: what the review
/// says is wrong, and where each claim it was asked about is settled. Nothing here runs code, changes
/// the snapshot or reaches GitHub.
/// </summary>
public sealed class ProjectReviewService(AtlasImportService imports, IProjectReviewStore reviews, RoleModelService models,
    IModelCatalog catalog, IJobQueue jobs, TimeProvider clock)
{
    public const string JobKind = "project-review.report";

    private const int Shown = 10;

    public async Task<IReadOnlyList<ProjectReview>> ListAsync(ProjectId projectId, string importId,
        CancellationToken cancellation)
    {
        _ = await imports.GetAsync(projectId, importId, cancellation);
        return await reviews.ListAsync(projectId, importId, Shown, cancellation);
    }

    public async Task<IReadOnlyList<ProjectReview>> StartAsync(ProjectId projectId, string importId,
        StartProjectReviewRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        var import = await imports.GetAsync(projectId, importId, cancellation);
        if (request.SourceRevision != import.SourceRevision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        var claims = Claims(request.Claims);
        var model = await models.InstalledAsync(projectId, AgentRole.QaEngineer, cancellation);
        var review = ProjectReview.Start(import, request.Request ?? "", claims, model,
            await catalog.DigestAsync(model, cancellation), clock.GetUtcNow());
        if (!await reviews.TryAddAsync(review, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

        try
        {
            var job = await jobs.EnqueueAsync(JobKind, projectId, new ProjectReviewJob(projectId.Value, review.Id),
                Sha256Hex.Parse(import.SourceRevision), cancellation);
            await reviews.UpdateAsync(projectId, review.Id, r => r.AttachJob(job), CancellationToken.None);
        }
        catch
        {
            await reviews.UpdateAsync(projectId, review.Id, r => r.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }

        return await ListAsync(projectId, importId, cancellation);
    }

    /// <summary>Records the stop before signalling the job, so a late model reply saves nothing.</summary>
    public async Task<IReadOnlyList<ProjectReview>> CancelAsync(ProjectId projectId, string importId, string reviewId,
        CancellationToken cancellation)
    {
        var review = await GetAsync(projectId, importId, reviewId, cancellation);
        if (review.Status == ProjectReviewStatus.Running)
        {
            review = await reviews.UpdateAsync(projectId, review.Id, r => r.Interrupt(clock.GetUtcNow()), cancellation);
            if (review.JobId is { } job)
            {
                await jobs.CancelAsync(job, cancellation);
            }
        }

        return await ListAsync(projectId, importId, cancellation);
    }

    public Task RecoverAsync(CancellationToken cancellation) => reviews.InterruptRunningAsync(clock.GetUtcNow(), cancellation);

    private static IReadOnlyList<ReviewClaim> Claims(IReadOnlyList<StartProjectReviewClaim>? claims) =>
        [.. (claims ?? []).Select(claim => new ReviewClaim((claim.Id ?? "").Trim(), (claim.Text ?? "").Trim()))];

    private async Task<ProjectReview> GetAsync(ProjectId projectId, string importId, string reviewId,
        CancellationToken cancellation)
    {
        _ = await imports.GetAsync(projectId, importId, cancellation);
        var review = await reviews.FindAsync(projectId, HexId.Require(reviewId), cancellation);
        return review is not null && review.ImportId == importId ? review : throw new DomainException(ErrorCode.NotFound);
    }
}
