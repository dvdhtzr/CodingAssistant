using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfInferenceLeaseStore
{
    public async Task StartCoordinatedLeadAsync(InferenceLease lease, ActivityEvent activity, CoordinationLeadRound round,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        await EfLeadReviewStore.RequireLeadRoundAsync(context, round, pins, Clock.GetUtcNow(), cancellation);
        RequireLeadLeaseIdentity(lease, round);
        RequireLeadActivity(lease, activity, "OllamaRequestStarted", round.AdmissionPayload());
        if (lease.State != InferenceLeaseState.Active || lease.ModelDigest is not null || lease.ResponseSha256 is not null ||
            await context.InferenceLeases.AnyAsync(l => l.ProjectId == lease.ProjectId &&
                l.State == InferenceLeaseState.Active, cancellation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await EfCoordinationConflictFence.RequireLeaseAsync(context, lease, cancellation);
        context.InferenceLeases.Add(lease);
        context.ActivityEvents.Add(activity);
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task<bool> FinishCoordinatedLeadAsync(InferenceLease lease, ActivityEvent activity, CoordinationLeadRound round,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        await EfLeadReviewStore.RequireLeadRoundAsync(context, round, pins, Clock.GetUtcNow(), cancellation);
        RequireLeadLeaseIdentity(lease, round);
        if (lease.State != InferenceLeaseState.ResponseAccepted || lease.FinishedUtc is null ||
            lease.ModelDigest != round.Binding.ModelDigest || !Sha256Hex.IsValid(lease.ResponseSha256))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        RequireLeadActivity(lease, activity, "OllamaResponseAccepted", round.CompletionPayload(lease.ResponseSha256!));
        await RequireLeadProviderActivityAsync(context, round, lease.Id, "OllamaRequestStarted",
            round.AdmissionPayload(), cancellation);
        var updated = await context.InferenceLeases.Where(l => l.Id == lease.Id &&
            l.ProjectId == lease.ProjectId && l.Role == lease.Role && l.ReferenceId == lease.ReferenceId &&
            l.SourceSha256 == lease.SourceSha256 && l.Model == lease.Model && l.StartedUtc == lease.StartedUtc &&
            l.State == InferenceLeaseState.Active).ExecuteUpdateAsync(set => set
                .SetProperty(l => l.State, lease.State)
                .SetProperty(l => l.FinishedUtc, lease.FinishedUtc)
                .SetProperty(l => l.ModelDigest, lease.ModelDigest)
                .SetProperty(l => l.ResponseSha256, lease.ResponseSha256), cancellation);
        if (updated != 1)
        {
            return false;
        }

        context.ActivityEvents.Add(activity);
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }

    public async Task AbandonCoordinatedLeadAsync(InferenceLease lease, CoordinationLeadRound round, DateTimeOffset now,
        bool cancelled, CancellationToken cancellation)
    {
        RequireLeadLeaseIdentity(lease, round);
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var active = await context.InferenceLeases.SingleOrDefaultAsync(l => l.Id == lease.Id &&
            l.ProjectId == lease.ProjectId && l.Role == lease.Role && l.ReferenceId == lease.ReferenceId &&
            l.SourceSha256 == lease.SourceSha256 && l.Model == lease.Model && l.StartedUtc == lease.StartedUtc &&
            l.State == InferenceLeaseState.Active, cancellation);
        if (active is null)
        {
            return;
        }

        await RequireLeadProviderActivityAsync(context, round, lease.Id, "OllamaRequestStarted",
            round.AdmissionPayload(), cancellation);
        active.Finish(cancelled ? InferenceLeaseState.Cancelled : InferenceLeaseState.Stopped, now);
        context.ActivityEvents.Add(ActivityEvent.Create(active.ProjectId,
            cancelled ? "OllamaRequestCancelled" : "OllamaRequestStopped", now,
            new ActivityDetails(ActivityActor.LeadSoftwareEngineer, ReferenceType: "OllamaRequest",
                ReferenceId: active.Id, SourceSha256: active.SourceSha256, Model: active.Model)));
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
    }

    internal static async Task RequireLeadAcceptedAsync(AppDbContext context, CoordinationLeadRound round, string leaseId,
        string responseSha256, CancellationToken cancellation)
    {
        if (!HexId.IsValid(leaseId) || !Sha256Hex.IsValid(responseSha256) ||
            !await context.InferenceLeases.AnyAsync(l => l.Id == leaseId && l.ProjectId == round.Job.ProjectId &&
                l.Role == AgentRole.LeadSoftwareEngineer && l.ReferenceId == round.ReferenceId &&
                l.SourceSha256 == round.Binding.SourceSha256 && l.Model == round.Binding.Model &&
                l.ModelDigest == round.Binding.ModelDigest && l.ResponseSha256 == responseSha256 &&
                l.State == InferenceLeaseState.ResponseAccepted, cancellation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await RequireLeadProviderActivityAsync(context, round, leaseId, "OllamaRequestStarted",
            round.AdmissionPayload(), cancellation);
        await RequireLeadProviderActivityAsync(context, round, leaseId, "OllamaResponseAccepted",
            round.CompletionPayload(responseSha256), cancellation);
    }

    private static void RequireLeadLeaseIdentity(InferenceLease lease, CoordinationLeadRound round)
    {
        if (lease.ProjectId != round.Job.ProjectId || lease.Role != AgentRole.LeadSoftwareEngineer ||
            lease.ReferenceId != round.ReferenceId || lease.SourceSha256 != round.Binding.SourceSha256 ||
            lease.Model != round.Binding.Model)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    private static void RequireLeadActivity(InferenceLease lease, ActivityEvent activity, string kind, string payload)
    {
        if (activity.ProjectId != lease.ProjectId || activity.Kind != kind || activity.ReferenceType != "OllamaRequest" ||
            activity.ReferenceId != lease.Id || activity.Actor != ActivityActor.LeadSoftwareEngineer ||
            activity.Origin != ActivityOrigin.HostObservation || activity.SourceSha256 != lease.SourceSha256 ||
            activity.Model != lease.Model || activity.PayloadJson != payload)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    private static async Task RequireLeadProviderActivityAsync(AppDbContext context, CoordinationLeadRound round,
        string leaseId, string kind, string payload, CancellationToken cancellation)
    {
        var project = round.Job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        if (await context.ActivityEvents.CountAsync(e => e.ProjectId == project && e.Kind == kind &&
            e.ReferenceType == "OllamaRequest" && e.ReferenceId == leaseId &&
            e.Actor == ActivityActor.LeadSoftwareEngineer && e.Origin == ActivityOrigin.HostObservation &&
            e.SourceSha256 == round.Binding.SourceSha256 && e.Model == round.Binding.Model &&
            e.PayloadJson == payload, cancellation) != 1)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }
}
