using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Unregistered AO3 authority implementation, using existing engineering run receipts and
/// inference-owner query. Every admission/result is checked and saved atomically; no raw arguments or new tables.</summary>
internal sealed class EfNativeEngineerAuthority(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
    : INativeEngineerAuthority
{
    public Task RequireCurrentAsync(NativeEngineerScope scope, CancellationToken cancellation) =>
        RequireCoreAsync(scope, null, null, cancellation);

    public Task RequireCoordinatedAsync(NativeEngineerScope scope, CoordinationSourceRound round,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        RequireCoreAsync(scope, round, pins, cancellation);

    private async Task RequireCoreAsync(NativeEngineerScope scope, CoordinationSourceRound? round,
        IReadOnlyList<CoordinationModel>? pins, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        _ = await CurrentAsync(db, scope, round, pins, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public Task<IReadOnlyList<EngineeringSourceFile>> AdmitAtlasAsync(NativeEngineerScope scope, NativeAtlasTurn turn,
        CancellationToken cancellation) => AdmitCoreAsync(scope, turn, null, null, cancellation);

    public Task<IReadOnlyList<EngineeringSourceFile>> AdmitCoordinatedAtlasAsync(NativeEngineerScope scope,
        NativeAtlasTurn turn, CoordinationSourceRound round, IReadOnlyList<CoordinationModel> pins,
        CancellationToken cancellation) => AdmitCoreAsync(scope, turn, round, pins, cancellation);

    private async Task<IReadOnlyList<EngineeringSourceFile>> AdmitCoreAsync(NativeEngineerScope scope, NativeAtlasTurn turn,
        CoordinationSourceRound? round, IReadOnlyList<CoordinationModel>? pins, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var state = await CurrentAsync(db, scope, round, pins, cancellation);
        await RequireLeaseAsync(db, scope, turn, round, cancellation);
        state.AdmitNativeAtlas(scope, turn, clock.GetUtcNow());
        await SaveAsync(db, state, cancellation);
        await transaction.CommitAsync(cancellation);
        return state.Sources;
    }

    public Task CompleteAtlasAsync(NativeEngineerScope scope, NativeAtlasTurn turn, AtlasInspection inspection,
        CancellationToken cancellation) => CompleteCoreAsync(scope, turn, inspection, null, null, cancellation);

    public Task CompleteCoordinatedAtlasAsync(NativeEngineerScope scope, NativeAtlasTurn turn, AtlasInspection inspection,
        CoordinationSourceRound round, IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        CompleteCoreAsync(scope, turn, inspection, round, pins, cancellation);

    private async Task CompleteCoreAsync(NativeEngineerScope scope, NativeAtlasTurn turn, AtlasInspection inspection,
        CoordinationSourceRound? round, IReadOnlyList<CoordinationModel>? pins, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var state = await CurrentAsync(db, scope, round, pins, cancellation);
        await RequireLeaseAsync(db, scope, turn, round, cancellation);
        if (inspection.Name != turn.Operation)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        state.CompleteNativeAtlas(scope, turn, inspection.SourceRevision, inspection.ResultCount, clock.GetUtcNow());
        await SaveAsync(db, state, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private async Task<EngineeringRunState> CurrentAsync(AppDbContext db, NativeEngineerScope scope,
        CoordinationSourceRound? round, IReadOnlyList<CoordinationModel>? pins, CancellationToken cancellation)
    {
        scope.Validate();
        if (round is not null)
        {
            return await RequireCoordinatedNativeAsync(db, scope, round,
                pins ?? throw new DomainException(ErrorCode.DelegationNotAuthorized), clock.GetUtcNow(), cancellation);
        }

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

    internal static async Task<EngineeringRunState> RequireCoordinatedNativeAsync(AppDbContext db,
        NativeEngineerScope scope, CoordinationSourceRound round, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation)
    {
        var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(db, round.Job, false, pins, now, cancellation);
        var intent = work.Intent.Binding(work.Grant);
        var expected = new CoordinationSourceAuthority(work.Grant.Id, work.Grant.BindingSha256, work.Intent.Id,
            round.Job.Id.Value, work.State.Run.Id,
            intent.SourceAdmissionSha256 ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
            intent.Model ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
            intent.ModelDigest ?? throw new DomainException(ErrorCode.DelegationNotAuthorized));
        if (round.Authority != expected || round.Job.ProjectId != scope.ProjectId ||
            round.Job.Id != scope.JobId || expected.RunId != scope.RunId ||
            expected.Model != scope.Model || expected.ModelDigest != scope.ModelDigest ||
            round.WorkItemId != scope.WorkItemId || round.SourceSha256 != scope.SourceSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        work.State.RequireNativeEngineer(scope);
        return work.State;
    }

    private static async Task RequireLeaseAsync(AppDbContext db, NativeEngineerScope scope, NativeAtlasTurn turn,
        CoordinationSourceRound? round, CancellationToken cancellation)
    {
        turn.Validate();
        if (!await EfInferenceLeaseStore.AcceptedNativeToolAsync(db, scope, turn, cancellation))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (round is not null)
        {
            var payload = round.AdmissionPayload();
            if (!await db.ActivityEvents.AnyAsync(e => e.ProjectId == scope.ProjectId &&
                e.Kind == "OllamaRequestStarted" && e.ReferenceType == "OllamaRequest" &&
                e.ReferenceId == turn.LeaseId && e.Actor == ActivityActor.SoftwareEngineer &&
                e.Origin == ActivityOrigin.HostObservation && e.SourceSha256 == scope.SourceSha256 &&
                e.Model == scope.Model && e.PayloadJson == payload, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }
        }
    }

    private static async Task SaveAsync(AppDbContext db, EngineeringRunState state, CancellationToken cancellation)
    {
        db.AddRange(state.Added);
        db.ActivityEvents.AddRange(state.Activity);
        await db.SaveChangesAsync(cancellation);
    }
}
