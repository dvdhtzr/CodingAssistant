using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

/// <summary>Runs one independent review over the exact saved revision; never writes source or executes it.</summary>
public sealed class LeadReviewHandler(ILeadReviewStore store, ILeadSourceReviewer reviewer, IModelCatalog catalog,
    IActivityNotifier notifier, TimeProvider clock) : IJobHandler
{
    public string Kind => LeadReviewService.JobKind;

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.InvalidInput);
        try
        {
            var work = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, cancellation);
            var results = new List<LeadReviewCandidate>();
            foreach (var file in work.Source.Sources.OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                work = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, cancellation);
                if (await catalog.DigestAsync(work.Review.Model, cancellation) != work.Review.ModelDigest)
                {
                    throw new DomainException(ErrorCode.LocalModelUnavailable);
                }

                var request = new LeadReviewRequest(project, work.Review.Model, ReferenceFor(job.Id, file.Path),
                    work.Objective, work.Source.Planning.Specification!.Content, work.Source.Planning.LatestPlan!,
                    work.Source.Planning.Architecture, work.Review.SourceSha256, file, work.Source.Sources,
                    async (_, _) =>
                    {
                        // Recheck the durable cancellation/source fence before a corrective attempt.
                        _ = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, cancellation);
                    });
                var result = await reviewer.ReviewAsync(request, cancellation);
                results.Add(new LeadReviewCandidate(file.Path, file.Sha256, result));
            }

            cancellation.ThrowIfCancellationRequested();
            if (await catalog.DigestAsync(work.Review.Model, cancellation) != work.Review.ModelDigest)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            await store.CompleteAsync(project, job.Id, job.BindingSha256, results, clock.GetUtcNow(), cancellation);
            await notifier.NotifyAsync(project, CancellationToken.None);
            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await StopAsync(project, job.Id, LeadReviewState.Interrupted, null);
            throw;
        }
        catch (DomainException error)
        {
            await StopAsync(project, job.Id, LeadReviewState.Failed, error.Error);
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            await StopAsync(project, job.Id, LeadReviewState.Failed, ErrorCode.InternalError);
            throw;
        }
    }

    public static string ReferenceFor(JobId id, string path) =>
        "lead-review:" + id.Value + ":" + Sha256Hex.Of(path).Value;

    private async Task StopAsync(ProjectId project, JobId id, LeadReviewState state, ErrorCode? error)
    {
        try
        {
            if (await store.StopAsync(project, id, state, error, clock.GetUtcNow(), CancellationToken.None))
            {
                await notifier.NotifyAsync(project, CancellationToken.None);
            }
        }
        catch (DomainException)
        {
            // A deleted project or already-closed review cannot be resumed.
        }
    }
}
