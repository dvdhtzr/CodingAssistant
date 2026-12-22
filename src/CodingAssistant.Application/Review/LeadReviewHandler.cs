using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Review;

public sealed class LeadReviewHandler(SourceReviewJobRunner runner, ILeadSourceReviewer reviewer, ILeadReviewStore store,
    RepairRecoveryService recovery, ILogger<LeadReviewHandler> logger, Lazy<ILineageContinuation> continuation,
    CoordinationLeadAdmissionService? coordination = null, ICoordinationSourceWake? sourceWake = null) : IJobHandler
{
    public string Kind => LeadReviewService.JobKind;

    public async Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation)
    {
        if (job.Payload<LeadReviewBinding>().CoordinationOrigin is null)
        {
            return null;
        }

        if (coordination is null)
        {
            return ErrorCode.DelegationNotAuthorized;
        }

        try
        {
            _ = await coordination.RequireAsync(job, true, cancellation);
            return null;
        }
        catch (DomainException error)
        {
            return error.Error;
        }
    }

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        if (job.Payload<LeadReviewBinding>().CoordinationOrigin is not null)
        {
            // The ordinary repair-recovery hook is not authority under this grant.
            return coordination is null ? JobOutcome.Failure(ErrorCode.DelegationNotAuthorized)
                : await runner.RunCoordinatedLeadAsync(job, reviewer, coordination, cancellation);
        }

        var outcome = await runner.RunAsync<LeadReviewCandidate>(job, AgentRole.LeadSoftwareEngineer,
            async (request, _, token) =>
            {
                var result = await reviewer.ReviewAsync(request, token);
                return new LeadReviewCandidate(request.File.Path, request.File.Sha256, result)
                {
                    KnowledgeEvidence = request.Knowledge?.RequireEvidence(result.ResponseSha256),
                };
            }, store.CompleteAsync, cancellation);
        if (outcome.Error is null && job.Payload<LeadReviewBinding>() is { DelegatedOrigin: null, LineageOrigin: null })
        {
            var project = job.ProjectId ?? throw new DomainException(ErrorCode.InvalidInput);
            var review = await store.GetAsync(project, job.Id, cancellation);
            try
            {
                await recovery.ReviewCompletedAsync(project, review.RunId, cancellation);
            }
            catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
            {
                logger.LogError(ex, "Repair recovery failed after lead review {JobId} completed; review result retained.", job.Id);
            }
        }

        return outcome;
    }

    public bool MayResume(JobContext job) => SourceReviewContinuation.MayResume(job);

    public bool HasNextStep(JobContext job) => SourceReviewContinuation.HasNextStep(job);

    public async Task AfterSucceededAsync(JobContext job, CancellationToken cancellation)
    {
        if (job.Payload<LeadReviewBinding>().CoordinationOrigin is not null)
        {
            if (sourceWake is not null)
            {
                await sourceWake.AfterSucceededAsync(job);
            }

            return;
        }

        if (job.Payload<LeadReviewBinding>().LineageOrigin is not null && job.ProjectId is { } project)
        {
            await continuation.Value.AfterLeadReviewAsync(project, job.Id, cancellation);
        }
    }
}

public sealed class QaReviewHandler(SourceReviewJobRunner runner, IQaSourceReviewer reviewer, ILeadReviewStore store,
    Lazy<ILineageContinuation> continuation, CoordinationLeadAdmissionService? coordination = null, ICoordinationSourceWake? sourceWake = null) : IJobHandler
{
    public string Kind => QaReviewService.JobKind;

    public async Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation)
    {
        if (job.Payload<LeadReviewBinding>().CoordinationOrigin is null)
        {
            return null;
        }

        if (coordination is null)
        {
            return ErrorCode.DelegationNotAuthorized;
        }

        try
        {
            _ = await coordination.RequireAsync(job, true, cancellation);
            return null;
        }
        catch (DomainException error)
        {
            return error.Error;
        }
    }

    public Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation) =>
        job.Payload<LeadReviewBinding>().CoordinationOrigin is not null
            ? coordination is null ? Task.FromResult(JobOutcome.Failure(ErrorCode.DelegationNotAuthorized))
                : runner.RunCoordinatedQaAsync(job, reviewer, coordination, cancellation)
            : runner.RunAsync<QaReviewCandidate>(job, AgentRole.QaEngineer,
            async (request, status, token) =>
            {
                var result = await reviewer.ReviewAsync(new QaReviewRequest(request, status), token);
                return new QaReviewCandidate(request.File.Path, request.File.Sha256, result)
                {
                    KnowledgeEvidence = request.Knowledge?.RequireEvidence(result.ResponseSha256),
                };
            }, store.CompleteQaAsync, cancellation);

    public bool MayResume(JobContext job) => SourceReviewContinuation.MayResume(job);

    public bool HasNextStep(JobContext job) => SourceReviewContinuation.HasNextStep(job);

    public async Task AfterSucceededAsync(JobContext job, CancellationToken cancellation)
    {
        if (job.Payload<LeadReviewBinding>().CoordinationOrigin is not null)
        {
            if (sourceWake is not null)
            {
                await sourceWake.AfterSucceededAsync(job);
            }

            return;
        }

        if (job.Payload<LeadReviewBinding>().LineageOrigin is not null && job.ProjectId is { } project)
        {
            await continuation.Value.AfterQaReviewAsync(project, job.Id, cancellation);
        }
    }
}

internal static class SourceReviewContinuation
{
    /// <summary>Only reviews started by a coordination grant or a repair lineage continue by themselves.</summary>
    internal static bool HasNextStep(JobContext job) =>
        job.Payload<LeadReviewBinding>() is { CoordinationOrigin: not null } or { LineageOrigin: not null };

    /// <summary>A review admitted by a knowledge or coordination grant has one attempt.</summary>
    internal static bool MayResume(JobContext job) =>
        job.Payload<LeadReviewBinding>() is { KnowledgeGrant: null, CoordinationOrigin: null };
}
