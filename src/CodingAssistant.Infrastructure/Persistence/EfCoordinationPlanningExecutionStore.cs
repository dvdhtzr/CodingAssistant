using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfCoordinationPlanningExecutionStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
    : ICoordinationPlanningExecutionStore
{
    public async Task<CoordinationPlanningInput> RequireAsync(JobContext job, bool running, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var work = await EfCoordinationPlanningFence.RequireAsync(context, job, running, clock.GetUtcNow(), cancellation);
        return work.Input;
    }

    public async Task RequireCommittedAsync(JobContext job, string resultSha256, CancellationToken cancellation)
    {
        _ = Sha256Hex.Parse(resultSha256);
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var envelope = job.Payload<CoordinationPlanningJob>();
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var durable = await context.Jobs.SingleOrDefaultAsync(j => j.Id == job.Id, cancellation);
        var grant = await context.CoordinationGrants.SingleOrDefaultAsync(g => g.ProjectId == project &&
            g.Id == envelope.GrantId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var intent = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.ProjectId == project &&
            i.GrantId == grant.Id && i.JobId == job.Id.Value, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var binding = intent.Binding(grant);
        _ = grant.RequireApproved(envelope.GrantRevision, envelope.GrantSha256, clock.GetUtcNow());
        if (durable is null || durable.ProjectId != project || durable.Kind != CoordinationPlanningJob.JobKind ||
            durable.PayloadJson != job.PayloadJson || durable.BindingSha256 != job.BindingSha256 ||
            durable.BindingSha256 != envelope.Digest() || durable.Attempt != 1 || job.Attempt != 1 ||
            durable.State != JobState.Running || intent.State != CoordinationIntentState.Succeeded ||
            intent.ResultSha256 != resultSha256 || binding.InputSha256 != envelope.Input.Digest() ||
            binding.Operation != envelope.Input.Operation || binding.PredecessorSha256 != envelope.Input.PredecessorSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await EfCoordinationPlanningFence.RequireReceiptAsync(context, grant, intent, cancellation);
    }
}
