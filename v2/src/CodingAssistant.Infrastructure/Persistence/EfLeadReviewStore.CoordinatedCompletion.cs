using System.Text.Json;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed record CoordinatedLeadTerminalReceipt(int SchemaVersion, string GrantSha256, string IntentSha256,
    string SourceResultSha256, string JobId, string ReviewBindingSha256, string RunId, string SourceSha256,
    string LineageSha256, string ModelDigest, string ReportsSha256, int FileCount, string FileReceiptsSha256);

internal sealed partial class EfLeadReviewStore
{
    public Task<LeadReviewWork> RequireWorkAsync(JobContext job, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation) => TransactionAsync(async context =>
    {
        var work = await RequireLeadCurrentAsync(context, job, false, pins, now, cancellation);
        var project = await EfProjectStore.FindAsync(context, work.Grant.ProjectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        return new LeadReviewWork(work.Review, work.Source.State, project.Objective);
    }, cancellation);

    public Task<string> CompleteAsync(JobContext job, IReadOnlyList<CoordinatedLeadCandidate> candidates,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var work = await RequireLeadCurrentAsync(context, job, false, pins, now, cancellation);
            if (candidates.Count != work.Source.State.Sources.Count ||
                await context.InferenceLeases.AnyAsync(l => l.ProjectId == work.Grant.ProjectId &&
                    l.State == InferenceLeaseState.Active, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var reports = new List<LeadReviewFile>();
            foreach (var candidate in candidates.OrderBy(c => c.Evidence.Round.Path, StringComparer.Ordinal))
            {
                var evidence = candidate.Evidence;
                var round = evidence.Round;
                if (round.Job != job || round.Binding != work.Binding ||
                    evidence.ResponseSha256 != candidate.Result.ResponseSha256 ||
                    evidence.AssessmentSha256 != CanonicalJson.Hash(candidate.Result.Assessment).Value)
                {
                    throw new DomainException(ErrorCode.DelegationNotAuthorized);
                }

                await EfInferenceLeaseStore.RequireLeadAcceptedAsync(context, round, evidence.LeaseId,
                    evidence.ResponseSha256, cancellation);
                reports.Add(new LeadReviewFile(round.Path, round.FileSha256, evidence.LeaseId,
                    evidence.ResponseSha256, candidate.Result.Assessment));
            }

            work.Review.Complete(reports, work.Source.State.Sources, now);
            var receipt = await BuildLeadReceiptAsync(context, job, work.Grant, work.Intent, work.Binding,
                work.Review, work.Source, cancellation);
            var result = CanonicalJson.Hash(receipt).Value;
            work.Intent.Succeed(work.Grant, job.Id.Value, job.Attempt, result, now);
            foreach (var report in reports)
            {
                context.ActivityEvents.Add(ActivityEvent.Create(work.Grant.ProjectId, "LeadFileReviewed", now,
                    new ActivityDetails(ActivityActor.LeadSoftwareEngineer, ReferenceType: "LeadReview",
                        ReferenceId: job.Id.Value, SourceSha256: work.Binding.SourceSha256, Model: work.Binding.Model,
                        PayloadJson: JsonSerializer.Serialize(new
                        {
                            leaseId = report.LeaseId,
                            work.Review.ModelDigest,
                            report.ResponseSha256,
                            fileSha256 = report.SourceSha256,
                            work.Review.ReportsSha256,
                        }))));
            }

            Activity(context, work.Review, AgentRole.LeadSoftwareEngineer, "ReviewCompleted", now);
            context.ActivityEvents.Add(ActivityEvent.Create(work.Grant.ProjectId, "CoordinationLeadReviewCompleted", now,
                new ActivityDetails(ReferenceType: "CoordinationIntent", ReferenceId: work.Intent.Id,
                    SourceSha256: work.Binding.SourceSha256, Model: work.Binding.Model,
                    PayloadJson: JsonSerializer.Serialize(receipt))));
            await context.SaveChangesAsync(cancellation);
            return result;
        }, cancellation);

    public async Task RequireCommittedAsync(JobContext job, string resultSha256, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation)
    {
        await TransactionAsync(async context =>
        {
            await RequireLeadTerminalReceiptAsync(context, job, pins, resultSha256, now, cancellation);
            return true;
        }, cancellation);
    }

    internal static async Task RequireLeadTerminalReceiptAsync(AppDbContext context, JobContext job,
        IReadOnlyList<CoordinationModel> pins, string resultSha256, DateTimeOffset now, CancellationToken cancellation)
    {
        var work = await RequireLeadCurrentAsync(context, job, false, pins, now, cancellation, completed: true);
        await RequireLeadReceiptAsync(context, job, work.Grant, work.Intent, work.Binding, work.Review,
            work.Source, resultSha256, cancellation);
    }

    // Read-only retained evidence, not permission for another operation. Unlike the
    // active successor boundary, expiry does not erase a historically valid review.
    private static async Task RequireRetainedLeadReceiptAsync(AppDbContext context, Job job, LeadReviewRun review,
        LeadReviewBinding binding, VerificationSource source, CancellationToken cancellation)
    {
        var origin = binding.CoordinationOrigin ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var grant = await context.CoordinationGrants.SingleOrDefaultAsync(g => g.ProjectId == review.ProjectId &&
            g.Id == origin.GrantId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var approved = grant.Binding();
        var intent = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.ProjectId == review.ProjectId &&
            i.GrantId == grant.Id && i.Operation == CoordinationOperation.LeadReview, cancellation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var predecessor = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.ProjectId == review.ProjectId &&
            i.GrantId == grant.Id && i.Operation == CoordinationOperation.AdmitInitialSource, cancellation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var sourceJob = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(predecessor.JobId) &&
            j.ProjectId == review.ProjectId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var sourceBinding = predecessor.Binding(grant);
        if (approved.Phase != CoordinationPhase.SourceAndReview || grant.Revision != origin.GrantRevision ||
            grant.BindingSha256 != origin.GrantSha256 || predecessor.Id != origin.SourceIntentId ||
            predecessor.JobId != origin.SourceJobId || predecessor.ResultSha256 != origin.SourceResultSha256 ||
            predecessor.State != CoordinationIntentState.Succeeded || sourceJob.State != JobState.Succeeded ||
            sourceJob.Attempt != 1 || sourceJob.Kind != EngineeringService.JobKind ||
            sourceJob.BindingSha256 != sourceBinding.SourceAdmissionSha256 || source.State.Run.JobId != sourceJob.Id ||
            source.State.Run.Status != Domain.Engineering.EngineeringRunStatus.Generated ||
            job.State != JobState.Succeeded || job.Attempt != 1 || intent.State != CoordinationIntentState.Succeeded)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var pin = approved.Models.Single(m => m.Role == AgentRole.LeadSoftwareEngineer);
        var expected = Binding(source, pin.Name, pin.Digest) with { CoordinationOrigin = origin };
        var retained = await RequireLeadReservationAsync(context, grant, predecessor, expected, intent, cancellation);
        if (expected != binding || retained.Id != job.Id || retained.PayloadJson != job.PayloadJson ||
            retained.BindingSha256 != job.BindingSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var sourceRequest = new JobContext(sourceJob.Id, sourceJob.Kind, sourceJob.ProjectId, sourceJob.Attempt,
            sourceJob.PayloadJson, sourceJob.BindingSha256);
        var sourcePayload = sourceRequest.Payload<EngineeringRunJob>();
        if (sourcePayload.RunId != source.State.Run.Id || sourcePayload.ProjectId != grant.ProjectId.Value ||
            sourcePayload.CoordinationAdmissionSha256 != sourceBinding.SourceAdmissionSha256 ||
            sourcePayload.BoundedAdmissionSha256 is not null || sourcePayload.KnowledgeGrant is not null ||
            sourcePayload.KnowledgePreviousRunId is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await EfEngineeringStore.RequireSourceConfirmationAsync(context, grant, predecessor, source.State.Run.Id,
            sourceJob.Id, sourceBinding.SourceAdmissionSha256!, cancellation);
        await EfCoordinationSourceExecutionStore.RequireRetainedSourceReceiptAsync(context, sourceRequest,
            source.State, grant, predecessor, origin.SourceResultSha256, cancellation);

        var request = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);
        await RequireLeadReceiptAsync(context, request, grant, intent, binding, review, source,
            intent.ResultSha256 ?? throw new DomainException(ErrorCode.DelegationNotAuthorized), cancellation);
    }

    private static async Task RequireLeadReceiptAsync(AppDbContext context, JobContext job, CoordinationGrant grant,
        CoordinationIntent intent, LeadReviewBinding binding, LeadReviewRun review, VerificationSource source,
        string resultSha256, CancellationToken cancellation)
    {
        var receipt = await BuildLeadReceiptAsync(context, job, grant, intent, binding, review, source, cancellation);
        var digest = CanonicalJson.Hash(receipt).Value;
        var rows = await context.ActivityEvents.Where(e => e.ProjectId == grant.ProjectId &&
            e.Kind == "CoordinationLeadReviewCompleted" && e.ReferenceType == "CoordinationIntent" &&
            e.ReferenceId == intent.Id).Take(2).ToListAsync(cancellation);
        if (intent.State != CoordinationIntentState.Succeeded || intent.ResultSha256 != digest ||
            resultSha256 != digest || review.UpdatedUtc != intent.FinishedUtc || rows.Count != 1 ||
            rows[0].Actor != ActivityActor.Host || rows[0].Origin != ActivityOrigin.HostObservation ||
            rows[0].CreatedUtc != intent.FinishedUtc || rows[0].SourceSha256 != binding.SourceSha256 ||
            rows[0].Model != binding.Model || rows[0].PayloadJson != JsonSerializer.Serialize(receipt))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    private static async Task<CoordinatedLeadTerminalReceipt> BuildLeadReceiptAsync(AppDbContext context,
        JobContext job, CoordinationGrant grant, CoordinationIntent intent, LeadReviewBinding binding,
        LeadReviewRun review, VerificationSource source, CancellationToken cancellation)
    {
        var origin = binding.CoordinationOrigin ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        if (review.State != LeadReviewState.Reviewed || !review.Matches(binding) ||
            !Sha256Hex.IsValid(review.ReportsSha256) || source.State.SourceFingerprint() != binding.SourceSha256 ||
            source.LineageSha256 != binding.LineageSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var reports = review.Reports().OrderBy(r => r.Path, StringComparer.Ordinal).ToArray();
        if (reports.Length != source.State.Sources.Count || reports.Length == 0 ||
            reports.Select(r => r.Path).Distinct(StringComparer.Ordinal).Count() != reports.Length ||
            reports.Select(r => r.LeaseId).Distinct(StringComparer.Ordinal).Count() != reports.Length)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var evidence = new List<string>();
        foreach (var report in reports)
        {
            var file = source.State.Sources.SingleOrDefault(f => f.Path == report.Path &&
                f.Sha256 == report.SourceSha256 && Sha256Hex.Of(f.Content).Value == f.Sha256)
                ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            var round = new CoordinationLeadRound(job, binding, file.Path, file.Sha256);
            await EfInferenceLeaseStore.RequireLeadAcceptedAsync(context, round, report.LeaseId,
                report.ResponseSha256, cancellation);
            evidence.Add(CanonicalJson.Hash(new
            {
                admissionSha256 = Sha256Hex.Of(round.AdmissionPayload()).Value,
                report.LeaseId,
                report.ResponseSha256,
                assessmentSha256 = CanonicalJson.Hash(report.Assessment).Value,
            }).Value);
        }

        return new(1, grant.BindingSha256, intent.BindingSha256, origin.SourceResultSha256, job.Id.Value,
            binding.Digest(), binding.RunId, binding.SourceSha256, binding.LineageSha256, binding.ModelDigest,
            review.ReportsSha256!, reports.Length, CanonicalJson.Hash(evidence).Value);
    }
}
