using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Append-only communication publication. All binding and authority checks occur in the same transaction.</summary>
internal sealed class EfAgentCommunicationStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : IAgentCommunicationStore
{
    public Task<CommunicationReceipt> PublishAsync(CommunicationSubmission submission, CancellationToken cancellation) =>
        PublishCoreAsync(null, submission, null, cancellation);

    public Task<CommunicationReceipt> PublishDecisionAsync(JobContext job, CommunicationSubmission submission,
        CancellationToken cancellation) => PublishCoreAsync(job, submission, null, cancellation);

    public Task<CommunicationReceipt> PublishHostStepAsync(JobContext job, HostStep step, string reason,
        CancellationToken cancellation) => PublishCoreAsync(job, null, (step, reason), cancellation);

    /// <summary>Publishes either an accepted model reply or a host choice; exactly one of the two is supplied.</summary>
    private async Task<CommunicationReceipt> PublishCoreAsync(JobContext? job, CommunicationSubmission? submission,
        (HostStep Step, string Reason)? host, CancellationToken cancellation)
    {
        CommunicationProposal proposal;
        string sessionId;
        int sessionRevision;
        if (submission is { } accepted)
        {
            proposal = accepted.Parse();
            sessionId = accepted.SessionId;
            sessionRevision = accepted.SessionRevision;
        }
        else if (host is { } chosenHost && job is { } hostJob)
        {
            var binding = hostJob.Payload<CollaborationDecisionBinding>();
            proposal = chosenHost.Step.Propose(binding.Context, chosenHost.Reason);
            sessionId = binding.SessionId;
            sessionRevision = binding.SessionRevision;
        }
        else
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
        var scope = proposal.Context;
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (job is null && scope.From == AgentRole.TechnicalLead)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        TechnicalLeadCommunicationRequest? decision = null;
        if (job is not null)
        {
            decision = await EfCollaborationDecisionStore.RequireCurrentAsync(context, job, running: true, cancellation);
            if (decision.SessionId != sessionId || decision.SessionRevision != sessionRevision ||
                decision.Context != scope || proposal.Draft.ReplyTo is not null || proposal.Draft.EvidenceSequence is not null ||
                (host is { } chosen && (!decision.HostSteps.Contains(chosen.Step) ||
                    (chosen.Reason == HostStepReasons.OnlyStep && decision.OnlyStep != chosen.Step))))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            if (FinishedReviews.RequestedAgain(proposal.Draft, decision.FinishedReviews))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }

        var session = await EfCollaborationStore.FindAsync(context, scope.ProjectId, sessionId, cancellation);
        session.RequireAwaitingDecision(sessionRevision);
        var source = await EfEngineeringVerificationReader.ReadAsync(context, scope.ProjectId, scope.RunId, cancellation);
        var delegation = await EfDelegationStore.LoadAsync(context, scope.ProjectId, cancellation);
        session.RequireCurrent(CollaborationBinding.Capture(source.State, source.LineageSha256, source.LatestSource, delegation));
        AgentCommunication.RequireCurrent(proposal, delegation, source.State, session.RunId);
        var assignmentRun = job?.Payload<CollaborationDecisionBinding>().Continuation?.AssignmentRunId ?? scope.RunId;
        if (!await context.EngineeringMessages.AnyAsync(m => m.ProjectId == scope.ProjectId &&
            m.RunId == assignmentRun && m.WorkItemId == scope.WorkItemId && m.Sequence == scope.AssignmentSequence &&
            m.Kind == EngineeringMessageKind.TaskAssignment && m.From == AgentRole.TechnicalLead &&
            m.To == AgentRole.SoftwareEngineer && m.PlanSha256 == scope.PlanSha256 &&
            m.PlanRevision == source.State.Run.PlanRevision && m.SpecificationVersion == source.State.Run.SpecificationVersion &&
            m.SpecificationSha256 == source.State.Run.SpecificationSha256 &&
            m.ArchitectureSha256 == source.State.Run.ArchitectureSha256, cancellation))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var lease = submission is null ? null
            : await RequireLeaseAsync(context, job, submission, scope, session, decision, cancellation);

        if (proposal.Draft.EvidenceSequence is long evidence &&
            !await context.EngineeringMessages.AnyAsync(m => m.ProjectId == scope.ProjectId && m.RunId == scope.RunId &&
                m.Sequence == evidence && m.PlanSha256 == scope.PlanSha256 && m.SourceSha256 == scope.SourceSha256, cancellation))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (proposal.Draft.Kind == "FindingChallenged")
        {
            await RequireChallengeAsync(context, proposal, source, cancellation);
        }

        var prior = await context.AgentCommunications.SingleOrDefaultAsync(r => r.ProjectId == scope.ProjectId &&
            r.MessageId == scope.MessageId, cancellation);
        if (prior is not null)
        {
            var receipt = prior.Receipt();
            if (!AgentCommunication.IsExactReplay(proposal, receipt) || receipt.SessionId != sessionId ||
                receipt.SessionRevision != sessionRevision || receipt.LeaseId != submission?.LeaseId)
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            await transaction.CommitAsync(cancellation);
            return receipt;
        }

        if (submission is not null && await context.AgentCommunications.AnyAsync(r => r.LeaseId == submission.LeaseId, cancellation))
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        var parent = proposal.Draft.ReplyTo is long sequence
            ? await context.AgentCommunications.SingleOrDefaultAsync(r => r.ProjectId == scope.ProjectId &&
                r.SessionId == sessionId && r.Sequence == sequence, cancellation)
            : null;
        var count = await context.AgentCommunications.CountAsync(r => r.ProjectId == scope.ProjectId &&
            r.AssignmentSequence == scope.AssignmentSequence && r.SourceSha256 == scope.SourceSha256, cancellation);
        var depth = AgentCommunication.NewDepth(proposal, count, parent?.Receipt());
        var row = CommunicationRow.Create(sessionId, sessionRevision, submission?.LeaseId, proposal, depth, clock.GetUtcNow());
        context.AgentCommunications.Add(row);
        try
        {
            await context.SaveChangesAsync(cancellation);
            ActivityLog.Append(context, lease is null
                ? ActivityEvent.Create(scope.ProjectId, "TechnicalLeadStepChosenByHost", clock.GetUtcNow(),
                    new ActivityDetails(ActivityActor.Host, ActivityActors.From(proposal.To),
                        ReferenceType: "AgentCommunication", ReferenceId: scope.MessageId, ReferenceSequence: row.Sequence,
                        SourceSha256: scope.SourceSha256,
                        PayloadJson: JsonSerializer.Serialize(new
                        {
                            step = proposal.Draft.Kind,
                            proposal.Draft.RequestedRole,
                            reason = proposal.HostReason,
                        })))
                : ActivityEvent.Create(scope.ProjectId, proposal.Draft.Kind, clock.GetUtcNow(),
                new ActivityDetails(ActivityActors.From(scope.From), ActivityActors.From(proposal.To),
                    ReferenceType: "AgentCommunication", ReferenceId: scope.MessageId, ReferenceSequence: row.Sequence,
                    SourceSha256: scope.SourceSha256, Model: lease.Model, Origin: ActivityOrigin.AgentProposal,
                     PayloadJson: JsonSerializer.Serialize(new
                     {
                         leaseId = lease.Id,
                         lease.ModelDigest,
                         lease.ResponseSha256,
                     }))));
            if (job is not null && proposal.Draft.Kind == "BlockerRaised")
            {
                await EfRepairProposalStore.SaveEscalationPlanAsync(context, scope, source, clock.GetUtcNow(), cancellation);
            }

            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 1555 or 2067 })
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        await transaction.CommitAsync(cancellation);
        return row.Receipt();
    }

    /// <summary>The accepted model lease behind a submission, bound to this exact session, source, reply and model.</summary>
    private static async Task<InferenceLease> RequireLeaseAsync(AppDbContext context, JobContext? job,
        CommunicationSubmission submission, CommunicationContext scope, CollaborationSession session,
        TechnicalLeadCommunicationRequest? decision, CancellationToken cancellation)
    {
        var decisionCreatedUtc = job is null ? session.UpdatedUtc : await context.Jobs.Where(j => j.Id == job.Id &&
            j.ProjectId == scope.ProjectId).Select(j => j.CreatedUtc).SingleAsync(cancellation);
        var reference = CommunicationSubmission.ReferenceFor(submission.SessionId, submission.SessionRevision, scope);
        var lease = await context.InferenceLeases.SingleOrDefaultAsync(l => l.ProjectId == scope.ProjectId &&
            l.Id == submission.LeaseId, cancellation);
        if (lease is null || lease.State != InferenceLeaseState.ResponseAccepted || lease.Role != scope.From ||
            lease.ReferenceId != reference || lease.SourceSha256 != scope.SourceSha256 ||
            !Sha256Hex.IsValid(lease.ModelDigest) || lease.ResponseSha256 != Sha256Hex.Of(submission.RawReply).Value ||
            lease.StartedUtc < session.UpdatedUtc || lease.StartedUtc < decisionCreatedUtc ||
            (decision is not null && (lease.Model != decision.Model || lease.ModelDigest != decision.ModelDigest)))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }

        return lease;
    }

    public async Task<IReadOnlyList<CommunicationReceipt>> ListAsync(ProjectId project, long after, AgentRole? role,
        string direction, CancellationToken cancellation)
    {
        if (after < 0 || direction is not ("all" or "inbox" or "outbox") ||
            (role is null && direction != "all") || (role is { } actor && !Enum.IsDefined(actor)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        await using var context = await contexts.CreateDbContextAsync(cancellation);
        _ = await EfProjectStore.FindAsync(context, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        var query = context.AgentCommunications.AsNoTracking().Where(r => r.ProjectId == project && r.Sequence > after);
        if (role is { } selected)
        {
            query = direction switch
            {
                "inbox" => query.Where(r => r.To == selected),
                "outbox" => query.Where(r => r.From == selected),
                _ => query.Where(r => r.From == selected || r.To == selected),
            };
        }

        var rows = await query.OrderBy(r => r.Sequence).Take(200).ToListAsync(cancellation);
        return rows.Select(r => r.Receipt()).ToArray();
    }

    private static async Task RequireChallengeAsync(AppDbContext context, CommunicationProposal proposal,
        CodingAssistant.Application.Engineering.VerificationSource source, CancellationToken cancellation)
    {
        var scope = proposal.Context;
        if (!source.State.Planning.Architecture.ApprovedChoices.Any(c => c.ProposalSha256 == proposal.Draft.ArchitectureChoiceSha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        foreach (var role in new[] { AgentRole.LeadSoftwareEngineer, AgentRole.QaEngineer })
        {
            if (proposal.To != AgentRole.TechnicalLead && proposal.To != role)
            {
                continue;
            }

            var review = await EfLeadReviewStore.ForRole(context, scope.ProjectId, role)
                .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
            if (review is not { State: LeadReviewState.Reviewed } || review.RunId != scope.RunId)
            {
                continue;
            }

            IReadOnlyList<FindingOccurrence> occurrences;
            if (role == AgentRole.LeadSoftwareEngineer)
            {
                var reports = review.Reports();
                if (!await EfLeadReviewStore.CurrentAsync(context, review, role, reports, cancellation, source))
                {
                    continue;
                }

                occurrences = EngineeringIssueProjection.Lead(review.Id.Value, reports, current: true, latest: true);
            }
            else
            {
                var reports = review.QaReports();
                if (!await EfLeadReviewStore.CurrentAsync(context, review, role, reports, cancellation, source))
                {
                    continue;
                }

                occurrences = EngineeringIssueProjection.Qa(review.Id.Value, reports, current: true, latest: true);
            }

            if (occurrences.Any(o => o.Finding.Id(scope.ProjectId.Value, scope.RunId, scope.SourceSha256, scope.PlanSha256) ==
                proposal.Draft.IssueId && source.State.Files.Any(f => f.Path == o.Finding.Path && f.WorkItemId == scope.WorkItemId)))
            {
                return;
            }
        }

        throw new DomainException(ErrorCode.InvalidInput);
    }
}
