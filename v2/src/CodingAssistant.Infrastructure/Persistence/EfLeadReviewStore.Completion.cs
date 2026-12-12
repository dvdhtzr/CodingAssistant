using System.Text.Json;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfLeadReviewStore
{
    public Task CompleteAsync(ProjectId projectId, JobId id, string? binding, IReadOnlyList<LeadReviewCandidate> results,
        DateTimeOffset now, CancellationToken cancellation) =>
        CompleteCoreAsync<LeadFileAssessment, LeadReviewFile>(projectId, id, binding, AgentRole.LeadSoftwareEngineer,
            results.Select(c => new Candidate<LeadFileAssessment>(c.Path, c.SourceSha256, c.Result.ResponseSha256, c.Result.Assessment, c.KnowledgeEvidence)).ToArray(),
            (c, lease) => new LeadReviewFile(c.Path, c.SourceSha256, lease, c.ResponseSha256, c.Assessment),
            (review, reports, source) => review.Complete(reports, source.Sources, now), now, cancellation);

    public Task CompleteQaAsync(ProjectId projectId, JobId id, string? binding, IReadOnlyList<QaReviewCandidate> results,
        DateTimeOffset now, CancellationToken cancellation) =>
        CompleteCoreAsync<QaFileAssessment, QaReviewFile>(projectId, id, binding, AgentRole.QaEngineer,
            results.Select(c => new Candidate<QaFileAssessment>(c.Path, c.SourceSha256, c.Result.ResponseSha256, c.Result.Assessment, c.KnowledgeEvidence)).ToArray(),
            (c, lease) => new QaReviewFile(c.Path, c.SourceSha256, lease, c.ResponseSha256, c.Assessment),
            (review, reports, source) => review.CompleteQa(reports, source, now), now, cancellation);

    private sealed record Candidate<T>(string Path, string SourceSha256, string ResponseSha256, T Assessment, RoleKnowledgeEvidence? KnowledgeEvidence);

    private async Task CompleteCoreAsync<T, TReport>(ProjectId projectId, JobId id, string? binding, AgentRole role,
        IReadOnlyList<Candidate<T>> results, Func<Candidate<T>, string, TReport> makeReport,
        Action<LeadReviewRun, IReadOnlyList<TReport>, EngineeringRunState> complete,
        DateTimeOffset now, CancellationToken cancellation) where TReport : ISourceReviewFile
    {
        await TransactionAsync(async context =>
        {
            var review = await FindAsync(context, projectId, id, role, cancellation);
            var source = await RequireCurrentAsync(context, review, binding, role, cancellation);
            if (results.Count != source.State.Sources.Count || results.Count is < 1 or > EngineeringLimits.MaxDistinctFiles)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            var job = await context.Jobs.SingleAsync(j => j.Id == id && j.ProjectId == projectId, cancellation);
            var grant = DelegatedReviewEvidence.ReadReviewBinding(job, role).KnowledgeGrant;
            var reports = new List<TReport>();
            foreach (var candidate in results)
            {
                var reference = LeadReviewHandler.ReferenceFor(id, candidate.Path, role);
                var evidence = candidate.KnowledgeEvidence;
                if ((grant is null) != (evidence is null))
                {
                    throw new DomainException(ErrorCode.ApprovalMismatch);
                }

                if (grant is not null && evidence is not null)
                {
                    var file = source.State.Sources.SingleOrDefault(f => f.Path == candidate.Path && f.Sha256 == candidate.SourceSha256)
                        ?? throw new DomainException(ErrorCode.SourceChanged);
                    var work = KnowledgeJobWorkIdentity.ReviewFile(grant, review, source.State, file);
                    KnowledgeJobWorkIdentity.RequireContext(grant, evidence.Context, work, reference, review.SourceSha256);
                    if (evidence.ResponseSha256 != candidate.ResponseSha256)
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    await EfRoleKnowledgeEvidence.RequireAsync(context, evidence, now, cancellation);
                }

                var exactLease = evidence?.LeaseId;
                var lease = await context.InferenceLeases.AsNoTracking().Where(l => l.ProjectId == projectId &&
                    l.Role == role && l.ReferenceId == reference &&
                    l.SourceSha256 == review.SourceSha256 && l.Model == review.Model &&
                    l.ModelDigest == review.ModelDigest && l.ResponseSha256 == candidate.ResponseSha256 &&
                    l.State == InferenceLeaseState.ResponseAccepted && l.StartedUtc >= review.CreatedUtc &&
                    (exactLease == null || l.Id == exactLease))
                    .Take(2).ToListAsync(cancellation);
                if (lease.Count != 1)
                {
                    throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
                }

                reports.Add(makeReport(candidate, lease[0].Id));
            }

            complete(review, reports, source.State);
            if (grant is not null)
            {
                foreach (var candidate in results)
                {
                    context.ActivityEvents.AddRange(candidate.KnowledgeEvidence!.Activities(
                        SourceReviewRoles.Prefix(role) + "Review", review.ReportsSha256!, now));
                }
            }

            foreach (var report in reports)
            {
                var prefix = SourceReviewRoles.Prefix(role);
                context.ActivityEvents.Add(ActivityEvent.Create(projectId, prefix + "FileReviewed", now,
                    new ActivityDetails(ActivityActors.From(role), ReferenceType: prefix + "Review", ReferenceId: review.Id.Value,
                        SourceSha256: review.SourceSha256, Model: review.Model, PayloadJson: JsonSerializer.Serialize(new
                        {
                            leaseId = report.LeaseId,
                            review.ModelDigest,
                            report.ResponseSha256,
                            fileSha256 = report.SourceSha256,
                            review.ReportsSha256,
                        }))));
            }

            Activity(context, review, role, "ReviewCompleted", now);
            await context.SaveChangesAsync(cancellation);
            return true;
        }, cancellation);
    }
}
