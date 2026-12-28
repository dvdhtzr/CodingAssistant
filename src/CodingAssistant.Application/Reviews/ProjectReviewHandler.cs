using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Changes;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Reviews;

namespace CodingAssistant.Application.Reviews;

/// <summary>Asks the model which files it needs and then for the review. Model calls happen outside any transaction.</summary>
public sealed class ProjectReviewHandler(AtlasImportService imports, IAtlasImportStore files, IProjectReviewStore reviews,
    IProjectReviewer reviewer, TimeProvider clock) : IJobHandler
{
    public string Kind => ProjectReviewService.JobKind;

    /// <summary>The owner asks again instead, so one request never costs a second answer unseen.</summary>
    public bool MayResume(JobContext job) => false;

    public async Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation)
    {
        var (projectId, reviewId) = Read(job);
        var review = await reviews.FindAsync(projectId, reviewId, cancellation);
        return review is { Status: ProjectReviewStatus.Running } && review.SourceRevision == job.BindingSha256
            ? null
            : ErrorCode.InvalidState;
    }

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var (projectId, reviewId) = Read(job);
        try
        {
            var review = await reviews.FindAsync(projectId, reviewId, cancellation)
                ?? throw new DomainException(ErrorCode.NotFound);
            var import = await imports.GetAsync(projectId, review.ImportId, cancellation);
            var source = await files.FilesAsync(projectId, import.Id, cancellation);
            var byPath = source.ToDictionary(file => file.Path, StringComparer.Ordinal);
            var call = new ProjectReviewCall(projectId, review.Model, review.ModelDigest, "review:" + reviewId,
                review.SourceRevision, review.Request, review.Claims, byPath);
            var chosen = await reviewer.ChooseAsync(call, ChangeExcerpts.Candidates(review.Request, source), cancellation);
            var reported = await reviewer.ReviewAsync(call, ChangeExcerpts.Of(review.Request, chosen), cancellation);
            cancellation.ThrowIfCancellationRequested();
            await reviews.UpdateAsync(projectId, reviewId,
                r => r.Report(reported.Summary, reported.Findings, reported.Verdicts, byPath, clock.GetUtcNow()),
                cancellation);
            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await reviews.UpdateAsync(projectId, reviewId, r => r.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }
        catch (DomainException error)
        {
            await reviews.UpdateAsync(projectId, reviewId, r => r.Fail(error.Error.Code, clock.GetUtcNow()),
                CancellationToken.None);
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            await reviews.UpdateAsync(projectId, reviewId, r => r.Fail(ErrorCode.InternalError.Code, clock.GetUtcNow()),
                CancellationToken.None);
            throw;
        }
    }

    private static (ProjectId Project, string Review) Read(JobContext job)
    {
        var payload = job.Payload<ProjectReviewJob>();
        return (ProjectId.Parse(payload.ProjectId), HexId.Require(payload.ReviewId));
    }
}
