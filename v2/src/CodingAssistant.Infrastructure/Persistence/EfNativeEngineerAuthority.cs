using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Unregistered AO3 authority implementation, using existing engineering run receipts and
/// inference-owner query. Every admission/result is checked and saved atomically; no raw arguments or new tables.</summary>
internal sealed class EfNativeEngineerAuthority(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
    : INativeEngineerAuthority
{
    public async Task RequireCurrentAsync(NativeEngineerScope scope, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        _ = await CurrentAsync(db, scope, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task<IReadOnlyList<EngineeringSourceFile>> AdmitAtlasAsync(NativeEngineerScope scope, NativeAtlasTurn turn,
        CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var state = await CurrentAsync(db, scope, cancellation);
        await RequireLeaseAsync(db, scope, turn, cancellation);
        state.AdmitNativeAtlas(scope, turn, clock.GetUtcNow());
        await SaveAsync(db, state, cancellation);
        await transaction.CommitAsync(cancellation);
        return state.Sources;
    }

    public async Task CompleteAtlasAsync(NativeEngineerScope scope, NativeAtlasTurn turn, AtlasInspection inspection,
        CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var state = await CurrentAsync(db, scope, cancellation);
        await RequireLeaseAsync(db, scope, turn, cancellation);
        if (inspection.Name != turn.Operation)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        state.CompleteNativeAtlas(scope, turn, inspection.SourceRevision, inspection.ResultCount, clock.GetUtcNow());
        await SaveAsync(db, state, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private static async Task<EngineeringRunState> CurrentAsync(AppDbContext db, NativeEngineerScope scope,
        CancellationToken cancellation)
    {
        scope.Validate();
        var state = await EfEngineeringStore.LoadAsync(db, scope.ProjectId, scope.RunId, cancellation);
        await RequireCurrentJobAsync(db, state, scope, cancellation);
        return state;
    }

    internal static async Task RequireCurrentJobAsync(AppDbContext db, EngineeringRunState state, NativeEngineerScope scope,
        CancellationToken cancellation)
    {
        state.RequireNativeEngineer(scope);
        var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == scope.JobId &&
            j.ProjectId == scope.ProjectId && j.Kind == EngineeringService.JobKind &&
            j.State == JobState.Running && j.BindingSha256 == scope.PlanSha256, cancellation)
            ?? throw new DomainException(ErrorCode.InvalidState);
        var payload = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256)
            .Payload<EngineeringRunJob>();
        if (payload.ProjectId != scope.ProjectId.Value || payload.RunId != scope.RunId || payload.KnowledgeGrant is not null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
    }

    private static async Task RequireLeaseAsync(AppDbContext db, NativeEngineerScope scope, NativeAtlasTurn turn,
        CancellationToken cancellation)
    {
        turn.Validate();
        if (!await EfInferenceLeaseStore.AcceptedNativeToolAsync(db, scope, turn, cancellation))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
    }

    private static async Task SaveAsync(AppDbContext db, EngineeringRunState state, CancellationToken cancellation)
    {
        db.AddRange(state.Added);
        db.ActivityEvents.AddRange(state.Activity);
        await db.SaveChangesAsync(cancellation);
    }
}
