using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of the <c>agent_role_models</c> table.</summary>
internal sealed class EfRoleModelStore(IDbContextFactory<AppDbContext> contexts) : IRoleModelStore
{
    public async Task<IReadOnlyList<AgentRoleModel>> ListAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.AgentRoleModels.AsNoTracking().Where(m => m.ProjectId == projectId).ToListAsync(cancellation);
    }

    public async Task SetAsync(AgentRoleModel choice, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var existing = await context.AgentRoleModels
            .SingleOrDefaultAsync(m => m.ProjectId == choice.ProjectId && m.Role == choice.Role, cancellation);
        if (existing is not null)
        {
            context.AgentRoleModels.Remove(existing);
        }

        context.AgentRoleModels.Add(choice);
        await context.SaveChangesAsync(cancellation);
    }

    public async Task ClearAsync(ProjectId projectId, AgentRole role, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await context.AgentRoleModels.Where(m => m.ProjectId == projectId && m.Role == role).ExecuteDeleteAsync(cancellation);
    }
}

/// <summary>Owner of the <c>inference_leases</c> table.</summary>
internal sealed partial class EfInferenceLeaseStore(IDbContextFactory<AppDbContext> contexts, TimeProvider? clock = null) : IInferenceLeaseStore
{
    private IDbContextFactory<AppDbContext> Contexts => contexts;

    private TimeProvider Clock => clock ?? TimeProvider.System;
    /// <summary>
    /// The inference module's own query for a run's accepted, digest-observed Software Engineer responses, reused by
    /// the engineering store inside its transaction to prove a save's provenance.
    /// </summary>
    internal static async Task<List<AcceptedInference>> AcceptedEngineeringAsync(AppDbContext context, ProjectId projectId,
        string runId, CancellationToken cancellation)
    {
        var prefix = "engineering:" + runId + ":";
        return await context.InferenceLeases.AsNoTracking()
            .Where(l => l.ProjectId == projectId && l.Role == AgentRole.SoftwareEngineer &&
                l.State == InferenceLeaseState.ResponseAccepted && l.ReferenceId.StartsWith(prefix) &&
                l.ModelDigest != null && l.ResponseSha256 != null)
            .OrderBy(l => l.StartedUtc)
            .Select(l => new AcceptedInference(l.Id, l.ReferenceId, l.Model, l.SourceSha256, l.ModelDigest!, l.ResponseSha256!))
            .ToListAsync(cancellation);
    }

    internal static Task<AcceptedInference?> AcceptedEngineeringLeaseAsync(AppDbContext context, ProjectId projectId,
        string leaseId, CancellationToken cancellation) =>
        context.InferenceLeases.AsNoTracking()
            .Where(l => l.ProjectId == projectId && l.Id == leaseId && l.Role == AgentRole.SoftwareEngineer &&
                l.State == InferenceLeaseState.ResponseAccepted && l.ModelDigest != null && l.ResponseSha256 != null)
            .Select(l => new AcceptedInference(l.Id, l.ReferenceId, l.Model, l.SourceSha256, l.ModelDigest!, l.ResponseSha256!))
            .SingleOrDefaultAsync(cancellation);

    /// <summary>Only the distinct accepted native-tool completion can support native Atlas admission.
    /// A legacy or final-answer lease is never enough, even if all other bindings match.</summary>
    internal static Task<bool> AcceptedNativeToolAsync(AppDbContext context, NativeEngineerScope scope,
        NativeAtlasTurn turn, CancellationToken cancellation)
    {
        var payload = turn.CompletionPayload(scope);
        return context.InferenceLeases.AsNoTracking().AnyAsync(lease =>
            lease.Id == turn.LeaseId && lease.ProjectId == scope.ProjectId && lease.Role == AgentRole.SoftwareEngineer &&
            lease.ReferenceId == scope.ReferenceId && lease.Model == scope.Model && lease.SourceSha256 == scope.SourceSha256 &&
            lease.State == InferenceLeaseState.ResponseAccepted && lease.ModelDigest == scope.ModelDigest &&
            lease.ResponseSha256 == null &&
            context.ActivityEvents.Any(e => e.ProjectId == scope.ProjectId && e.ReferenceType == "OllamaRequest" &&
                e.ReferenceId == lease.Id && e.Kind == "OllamaNativeToolResponseAccepted" &&
                e.Actor == ActivityActor.SoftwareEngineer && e.Origin == ActivityOrigin.HostObservation &&
                e.SourceSha256 == scope.SourceSha256 && e.Model == scope.Model && e.PayloadJson == payload),
            cancellation);
    }

    internal static Task<bool> AcceptedQualifiedCandidateAsync(AppDbContext context, QualifiedEngineerCandidate candidate,
        CancellationToken cancellation)
    {
        var scope = candidate.Scope;
        var payload = candidate.CompletionPayload();
        return context.InferenceLeases.AsNoTracking().AnyAsync(lease =>
            lease.Id == candidate.LeaseId && lease.ProjectId == scope.ProjectId && lease.Role == AgentRole.SoftwareEngineer &&
            lease.ReferenceId == scope.ReferenceId && lease.Model == scope.Model && lease.SourceSha256 == scope.SourceSha256 &&
            lease.State == InferenceLeaseState.ResponseAccepted && lease.ModelDigest == scope.ModelDigest &&
            lease.ResponseSha256 == candidate.ResponseSha256 &&
            context.ActivityEvents.Any(e => e.ProjectId == scope.ProjectId && e.ReferenceType == "OllamaRequest" &&
                e.ReferenceId == lease.Id && e.Kind == "OllamaResponseAccepted" &&
                e.Actor == ActivityActor.SoftwareEngineer && e.Origin == ActivityOrigin.HostObservation &&
                e.SourceSha256 == scope.SourceSha256 && e.Model == scope.Model && e.PayloadJson == payload),
            cancellation);
    }

    public const int MaxPage = 200;

    public Task StartAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation) =>
        StartCoreAsync(lease, activity, null, null, cancellation);

    public Task StartCoordinatedAsync(InferenceLease lease, ActivityEvent activity, CoordinationSourceRound round,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        StartCoreAsync(lease, activity, round, pins, cancellation);

    private async Task StartCoreAsync(InferenceLease lease, ActivityEvent activity, CoordinationSourceRound? round,
        IReadOnlyList<CoordinationModel>? pins, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (round is null)
        {
            await EfCoordinationSourceLeaseFence.RequireOrdinaryAsync(context, lease, cancellation);
        }
        else
        {
            await EfCoordinationSourceLeaseFence.RequireAsync(context, lease, activity, round,
                pins ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
                (clock ?? TimeProvider.System).GetUtcNow(), cancellation);
        }

        await EfCoordinationConflictFence.RequireLeaseAsync(context, lease, cancellation);
        context.InferenceLeases.Add(lease);
        ActivityLog.Append(context, activity);
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public Task<bool> FinishAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation) =>
        FinishCoreAsync(lease, activity, null, null, cancellation);

    public Task<bool> FinishCoordinatedAsync(InferenceLease lease, ActivityEvent activity, CoordinationSourceRound round,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        FinishCoreAsync(lease, activity, round, pins, cancellation);

    private async Task<bool> FinishCoreAsync(InferenceLease lease, ActivityEvent activity, CoordinationSourceRound? round,
        IReadOnlyList<CoordinationModel>? pins, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (lease.State == InferenceLeaseState.ResponseAccepted)
        {
            if (round is null)
            {
                await EfCoordinationSourceLeaseFence.RequireOrdinaryAsync(context, lease, cancellation, finishing: true);
            }
            else
            {
                await EfCoordinationSourceLeaseFence.RequireAsync(context, lease, activity, round,
                    pins ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
                (clock ?? TimeProvider.System).GetUtcNow(), cancellation);
            }
        }

        var updated = await context.InferenceLeases
            .Where(l => l.Id == lease.Id && l.State == InferenceLeaseState.Active)
            .ExecuteUpdateAsync(set => set
                .SetProperty(l => l.State, lease.State)
                .SetProperty(l => l.FinishedUtc, lease.FinishedUtc)
                .SetProperty(l => l.ModelDigest, lease.ModelDigest)
                .SetProperty(l => l.ResponseSha256, lease.ResponseSha256), cancellation);
        if (updated != 1)
        {
            return false; // Already finished or interrupted: record nothing.
        }

        ActivityLog.Append(context, activity);
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }

    public async Task<bool> AbandonActiveAsync(InferenceLease lease, DateTimeOffset now, bool cancelled,
        CancellationToken cancellation)
    {
        var state = cancelled ? InferenceLeaseState.Cancelled : InferenceLeaseState.Stopped;
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var updated = await context.InferenceLeases.Where(l => l.Id == lease.Id && l.ProjectId == lease.ProjectId &&
            l.Role == lease.Role && l.ReferenceId == lease.ReferenceId && l.SourceSha256 == lease.SourceSha256 &&
            l.Model == lease.Model && l.State == InferenceLeaseState.Active)
            .ExecuteUpdateAsync(set => set.SetProperty(l => l.State, state).SetProperty(l => l.FinishedUtc, now),
                cancellation);
        if (updated != 1)
        {
            return false;
        }

        ActivityLog.Append(context, ActivityEvent.Create(lease.ProjectId,
            cancelled ? "OllamaRequestCancelled" : "OllamaRequestStopped", now,
            new ActivityDetails(ActivityActors.From(lease.Role), ReferenceType: "OllamaRequest", ReferenceId: lease.Id,
                SourceSha256: lease.SourceSha256, Model: lease.Model)));
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }

    public async Task<IReadOnlyList<InferenceLease>> ListAsync(ProjectId projectId, int limit, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.InferenceLeases.AsNoTracking()
            .Where(l => l.ProjectId == projectId)
            .OrderByDescending(l => l.StartedUtc).ThenByDescending(l => l.Id)
            .Take(Math.Clamp(limit, 1, MaxPage))
            .ToListAsync(cancellation);
    }

    public async Task<IReadOnlyList<InferenceLease>> InterruptActiveAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var active = await context.InferenceLeases.Where(l => l.State == InferenceLeaseState.Active).ToListAsync(cancellation);
        foreach (var lease in active)
        {
            lease.Finish(InferenceLeaseState.Interrupted, now);
            ActivityLog.Append(context, ActivityEvent.Create(lease.ProjectId, "OllamaRequestInterrupted", now,
                new ActivityDetails(ActivityActors.From(lease.Role), ReferenceType: "OllamaRequest",
                    ReferenceId: lease.Id, SourceSha256: lease.SourceSha256, Model: lease.Model)));
        }

        await context.SaveChangesAsync(cancellation);
        return active;
    }
}
