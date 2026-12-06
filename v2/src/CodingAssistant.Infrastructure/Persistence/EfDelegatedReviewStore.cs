using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Review origin is part of the canonical job and review binding, so no new schema is required.</summary>
internal sealed class EfDelegatedReviewStore(IDbContextFactory<AppDbContext> contexts) : IDelegatedReviewStore
{
    public async Task<DelegatedReviewOrigin> CaptureAsync(ProjectId project, string sessionId, JobId decisionId,
        CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var origin = await DelegatedReviewEvidence.CaptureAsync(db, project, sessionId, decisionId, cancellation);
        await transaction.CommitAsync(cancellation);
        return origin;
    }

    public async Task<DelegatedReviewAdmission> AdmitAsync(DelegatedReviewOrigin origin, string model, string digest,
        DateTimeOffset now, CancellationToken cancellation)
    {
        var project = origin.Source.ProjectId;
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        if (await DelegatedReviewEvidence.CaptureAsync(db, project, origin.SessionId, JobId.Parse(origin.DecisionJobId),
            cancellation) != origin)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var previous = (await HistoryAsync(db, project, origin.SessionId, cancellation))
            .SingleOrDefault(e => e.Origin.MessageSequence == origin.MessageSequence);
        if (previous is not null)
        {
            if (previous.Origin != origin)
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            await transaction.CommitAsync(cancellation);
            return new(previous.Job.Id, false);
        }

        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, origin.Source.RunId, cancellation);
        var binding = EfLeadReviewStore.Binding(source, model, digest) with { DelegatedOrigin = origin };
        var review = await EfLeadReviewStore.AddReviewAsync(db, project, binding, origin.Reviewer, now, cancellation);
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return new(review.Id, true);
    }

    public async Task<IReadOnlyList<DelegatedReviewView>> ListAsync(ProjectId project, string sessionId, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        _ = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
        var result = new List<DelegatedReviewView>();
        foreach (var entry in await HistoryAsync(db, project, sessionId, cancellation))
        {
            var review = await EfLeadReviewStore.FindAsync(db, project, entry.Job.Id, entry.Origin.Reviewer, cancellation);
            if (review.BindingSha256 != entry.Job.BindingSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            result.Add(new(review.Id.Value, entry.Origin.DecisionJobId, entry.Origin.MessageSequence,
                entry.Origin.Reviewer.ToString(), review.State.ToString(), entry.Job.State.ToString(), review.ErrorCode ?? entry.Job.ErrorCode));
        }

        await transaction.CommitAsync(cancellation);
        return result;
    }

    internal sealed record Entry(Job Job, DelegatedReviewOrigin Origin);

    internal static async Task<IReadOnlyList<Entry>> HistoryAsync(AppDbContext db, ProjectId project, string sessionId,
        CancellationToken cancellation)
    {
        // Restrict the SQL query to payloads that contain this exact hex session ID. Parse and verify every match;
        // the LIKE candidate filter is not authority. Manual review jobs have no delegatedOrigin property.
        var jobs = await db.Jobs.AsNoTracking().Where(j => j.ProjectId == project &&
            (j.Kind == "review.lead" || j.Kind == "review.qa") && j.PayloadJson.Contains(sessionId))
            .OrderBy(j => j.CreatedUtc).ThenBy(j => j.Id).ToListAsync(cancellation);
        var entries = new List<Entry>();
        foreach (var job in jobs)
        {
            var binding = DelegatedReviewEvidence.ReadReviewBinding(job, SourceReviewRoles.FromJobKind(job.Kind));
            if (binding.DelegatedOrigin is { } origin && origin.SessionId == sessionId)
            {
                entries.Add(new(job, origin));
            }
        }

        if (entries.Count > CollaborationDecisionService.MaxDecisionsPerSession)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return entries;
    }
}
