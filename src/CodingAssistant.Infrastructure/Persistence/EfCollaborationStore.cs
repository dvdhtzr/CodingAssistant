using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Coordinates only durable, owner-approved checkpoints; does not schedule an agent or admit a repair.</summary>
internal sealed class EfCollaborationStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : ICollaborationStore
{
    private const int HistoryLimit = 200;

    public Task<CollaborationPreview> PreviewAsync(ProjectId project, string runId, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var binding = await CaptureAsync(context, project, runId, cancellation);
            return new CollaborationPreview(binding, binding.Digest());
        }, cancellation);

    public Task<CollaborationView> AdmitAsync(ProjectId project, StartCollaborationRequest request, CancellationToken cancellation) =>
        TransactionAsync(context => AdmitCoreAsync(context, project, request, cancellation), cancellation);

    public Task<CollaborationView> AdmitAfterRepairAsync(ProjectId project, JobId cycleId, StartCollaborationRequest request,
        CancellationToken cancellation) => TransactionAsync(async context =>
        {
            var job = await context.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == cycleId &&
                j.Kind == RepairCycleHandler.JobKind, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            var binding = JsonSerializer.Deserialize<RepairCycleJob>(job.PayloadJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))?.Binding
                ?? throw new DomainException(ErrorCode.SourceChanged);
            if (job.State != JobState.Succeeded || binding.ProjectId != project.Value ||
                binding.Digest() != job.BindingSha256 || binding.ChildRunId != request.RunId)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            // A consumed lineage has its own exact-child continuation and owner stop/recovery semantics.
            // This route must not create a competing root authorization or restart that lineage.
            if (binding.DelegatedOrigin?.Lineage is not null)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var child = await EfEngineeringVerificationReader.ReadAsync(context, project, binding.ChildRunId, cancellation);
            var inheritance = await context.EngineeringSourceInheritance.SingleOrDefaultAsync(i => i.RunId == binding.ChildRunId, cancellation);
            if (child.State.Run.JobId != cycleId || child.State.Run.Phase != EngineeringRunState.RepairSourceGeneratedPhase ||
                inheritance is not { Kind: SourceInheritanceKind.Repair } || inheritance.ParentRunId != binding.ParentRunId ||
                inheritance.SourceSha256 != binding.ParentSourceSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            // Ordinary session admission recaptures the current generated source and exact owner confirmation.
            return await AdmitCoreAsync(context, project, request, cancellation);
        }, cancellation);

    private async Task<CollaborationView> AdmitCoreAsync(AppDbContext context, ProjectId project, StartCollaborationRequest request,
        CancellationToken cancellation)
    {
        var id = HexId.Require(request.RequestId);
        var binding = await CaptureAsync(context, project, HexId.Require(request.RunId), cancellation);
        var session = CollaborationSession.Admit(id, binding, request.BindingSha256, request.Confirmation, clock.GetUtcNow());
        var existing = await context.CollaborationSessions.SingleOrDefaultAsync(r => r.Id == id, cancellation);
        if (existing is not null)
        {
            if (existing.ProjectId != project)
            {
                throw new DomainException(ErrorCode.NotFound);
            }

            if (existing.BindingSha256 != session.BindingSha256)
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            existing.RequireCurrent(binding);
            return View(existing, existing.State == CollaborationSessionState.AwaitingDecision);
        }

        await RequireNoActiveAsync(context, project, cancellation);
        if (await context.CollaborationSessions.CountAsync(r => r.ProjectId == project, cancellation) >= HistoryLimit)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        context.CollaborationSessions.Add(session);
        Record(context, session, "CollaborationStarted", ActivityActor.HumanOwner);
        await SaveAsync(context, cancellation);
        return View(session, true);
    }

    public Task<CollaborationView?> LatestAsync(ProjectId project, CancellationToken cancellation) =>
        TransactionAsync<CollaborationView?>(async context =>
        {
            _ = await EfProjectStore.FindAsync(context, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            var session = await context.CollaborationSessions.Where(r => r.ProjectId == project)
                .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
            return session is null ? null : await ReadViewAsync(context, session, cancellation);
        }, cancellation);

    public Task<CollaborationView> GetAsync(ProjectId project, string id, CancellationToken cancellation) =>
        TransactionAsync(async context =>
            await ReadViewAsync(context, await FindAsync(context, project, id, cancellation), cancellation), cancellation);

    public Task<CollaborationView> CancelAsync(ProjectId project, string id, ChangeCollaborationRequest request,
        CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var session = await FindAsync(context, project, id, cancellation);
            var revision = session.Revision;
            // Stale/revoked source or policy must never prevent the owner from stopping.
            session.Cancel(request.ExpectedRevision, request.BindingSha256, request.Confirmation, clock.GetUtcNow());
            if (session.Revision != revision)
            {
                Record(context, session, "CollaborationStopped", ActivityActor.HumanOwner);
                await LineageCoordinationEpochStore.InterruptChildAsync(context, project, null, session.Id, clock.GetUtcNow(), cancellation);
                await SaveAsync(context, cancellation);
            }

            return View(session, false);
        }, cancellation);

    public Task<CollaborationView> ResumeAsync(ProjectId project, string id, ChangeCollaborationRequest request,
        CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var session = await FindAsync(context, project, id, cancellation);
            var binding = await CaptureAsync(context, project, session.RunId, cancellation);
            await RequireNoActiveAsync(context, project, cancellation);
            session.Resume(request.ExpectedRevision, request.BindingSha256, request.Confirmation, binding, clock.GetUtcNow());
            Record(context, session, "CollaborationResumed", ActivityActor.HumanOwner);
            await SaveAsync(context, cancellation);
            return View(session, true);
        }, cancellation);

    public Task RecoverAsync(CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var active = await context.CollaborationSessions.Where(r => r.State == CollaborationSessionState.AwaitingDecision)
                .ToListAsync(cancellation);
            foreach (var session in active)
            {
                session.Interrupt(clock.GetUtcNow());
                Record(context, session, "CollaborationStopped", ActivityActor.Host);
            }

            await SaveAsync(context, cancellation);
            return true;
        }, cancellation);

    internal static async Task<CollaborationBinding> CaptureAsync(AppDbContext context, ProjectId project, string runId,
        CancellationToken cancellation)
    {
        var source = await EfEngineeringVerificationReader.ReadAsync(context, project, runId, cancellation);
        var delegation = await EfDelegationStore.LoadAsync(context, project, cancellation);
        return CollaborationBinding.Capture(source.State, source.LineageSha256, source.LatestSource, delegation);
    }

    internal static async Task<CollaborationSession> FindAsync(AppDbContext context, ProjectId project, string id,
        CancellationToken cancellation) =>
        await context.CollaborationSessions.SingleOrDefaultAsync(r => r.Id == id && r.ProjectId == project, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);

    private static async Task RequireNoActiveAsync(AppDbContext context, ProjectId project, CancellationToken cancellation)
    {
        if (await context.CollaborationSessions.AnyAsync(r => r.ProjectId == project &&
            r.State == CollaborationSessionState.AwaitingDecision, cancellation))
        {
            throw new DomainException(ErrorCode.BuildBusy);
        }
    }

    internal static async Task<CollaborationView> ReadViewAsync(AppDbContext context, CollaborationSession session,
        CancellationToken cancellation)
    {
        var current = false;
        if (session.State == CollaborationSessionState.AwaitingDecision)
        {
            try
            {
                session.RequireCurrent(await CaptureAsync(context, session.ProjectId, session.RunId, cancellation));
                current = true;
            }
            catch (DomainException)
            {
                // History remains visible but cannot be used as current authority.
            }
        }

        return View(session, current);
    }

    private static CollaborationView View(CollaborationSession session, bool current) =>
        new(session.Id, session.Revision, session.State.ToString(), session.Binding(), session.BindingSha256,
            current, session.CreatedUtc, session.UpdatedUtc);

    private void Record(AppDbContext context, CollaborationSession session, string kind, ActivityActor actor) =>
        ActivityLog.Append(context, ActivityEvent.Create(session.ProjectId, kind, clock.GetUtcNow(),
            new ActivityDetails(actor, ReferenceType: "CollaborationSession", ReferenceId: session.Id,
                ReferenceSequence: session.Revision, SourceSha256: session.SourceSha256,
                PayloadJson: JsonSerializer.Serialize(new { state = session.State.ToString(), dispatchEnabled = false }))));

    private static async Task SaveAsync(AppDbContext context, CancellationToken cancellation)
    {
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 1555 or 2067 })
        {
            throw new DomainException(ErrorCode.BuildBusy);
        }
    }

    private async Task<T> TransactionAsync<T>(Func<AppDbContext, Task<T>> action, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var result = await action(context);
        await transaction.CommitAsync(cancellation);
        return result;
    }
}
