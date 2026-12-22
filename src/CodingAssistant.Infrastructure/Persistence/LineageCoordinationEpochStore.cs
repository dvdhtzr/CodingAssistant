using System.Text.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Exact-child coordination only. The transaction must be owned by the caller.</summary>
internal static class LineageCoordinationEpochStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task<bool> HandoffAfterRecheckAsync(AppDbContext db, ProjectId project, JobId recheckId,
        string? bindingSha256, DateTimeOffset now, CancellationToken cancellation)
    {
        var recheck = await db.RepairRechecks.SingleOrDefaultAsync(r => r.ProjectId == project && r.Id == recheckId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == recheckId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        if (job.Kind != RepairRecheckHandler.JobKind || job.State != JobState.Succeeded ||
            job.BindingSha256 != bindingSha256 || recheck.BindingSha256 != bindingSha256 ||
            Sha256Hex.Of(job.PayloadJson).Value != bindingSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var cycleJob = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == recheck.CycleId &&
            j.Kind == RepairCycleHandler.JobKind, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        var cycleBinding = JsonSerializer.Deserialize<RepairCycleJob>(cycleJob.PayloadJson, Json)?.Binding
            ?? throw new DomainException(ErrorCode.SourceChanged);
        if (cycleBinding.DelegatedOrigin is not { Lineage: not null } origin)
        {
            return false;
        }

        var authority = await EfLineageRepairStore.FindAsync(db, project, origin.GrantId, cancellation);
        authority.RequireConsumed(cycleJob.Id.Value, cycleBinding);
        var cycles = await LineageRepairEvidence.ReadCyclesAsync(db, authority, cancellation);
        var approval = authority.Approval();
        var convergence = LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns, cycles);
        var last = cycles.LastOrDefault() ?? throw new DomainException(ErrorCode.SourceChanged);
        if (last.JobId != cycleJob.Id.Value || last.RecheckJobId != recheckId.Value || last.RecheckBindingSha256 != bindingSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var priorEpochs = await db.LineageCoordinationEpochs.Where(e => e.AuthorizationId == authority.Id)
            .OrderBy(e => e.Admission).Take(9).ToListAsync(cancellation);
        await RequireChainAsync(db, authority, priorEpochs, cycles, cancellation);
        var existing = await db.LineageCoordinationEpochs.SingleOrDefaultAsync(e =>
            e.AuthorizationId == authority.Id && e.Admission == last.Admission, cancellation);
        if (existing is not null)
        {
            _ = await RequireCurrentAsync(db, authority, existing, last, convergence, cancellation);
            return false;
        }

        if (convergence.State != "Ready" || convergence.RemainingAdmissions < 1)
        {
            return false;
        }

        await LineageRepairEvidence.RequireRootAsync(db, authority, cancellation);
        var previous = await EfCollaborationStore.FindAsync(db, project, authority.Admissions()[^1].SessionId, cancellation);
        var childBinding = await EfCollaborationStore.CaptureAsync(db, project, convergence.Current.RunId, cancellation);
        if (await db.CollaborationSessions.CountAsync(s => s.ProjectId == project, cancellation) >= 200)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var receipt = LineageCoordinationHandoff.Capture(authority, previous, HexId.New(), childBinding, last, convergence);
        var child = previous.Continue(receipt, now <= previous.CreatedUtc ? previous.CreatedUtc.AddTicks(1) : now);
        // Release the project's unique active-session index before inserting its successor, but commit both
        // writes (and the receipt) in the same transaction. A failed insertion rolls back the retirement.
        Record(db, previous, "CollaborationStopped", receipt.Digest(), child.CreatedUtc);
        await db.SaveChangesAsync(cancellation);
        db.CollaborationSessions.Add(child);
        db.LineageCoordinationEpochs.Add(LineageCoordinationEpoch.Create(authority, receipt, child.CreatedUtc));
        Record(db, child, "CollaborationStarted", receipt.Digest(), child.CreatedUtc);
        await db.SaveChangesAsync(cancellation);
        return true;
    }

    internal static async Task<LineageCoordinationHandoff?> ReadCurrentAsync(AppDbContext db,
        LineageRepairAuthorization authority, LineageConvergenceDecision convergence, CancellationToken cancellation)
    {
        var rows = await db.LineageCoordinationEpochs.Where(e => e.AuthorizationId == authority.Id)
            .OrderBy(e => e.Admission).Take(9).ToListAsync(cancellation);
        if (rows.Count == 0)
        {
            return null;
        }

        var cycles = await LineageRepairEvidence.ReadCyclesAsync(db, authority, cancellation);
        await RequireChainAsync(db, authority, rows, cycles, cancellation);
        if (convergence.State != "Ready" || rows[^1].Admission != cycles.Count)
        {
            return null;
        }

        return await RequireCurrentAsync(db, authority, rows[^1], cycles[^1], convergence, cancellation);
    }

    private static async Task<LineageCoordinationHandoff> RequireCurrentAsync(AppDbContext db,
        LineageRepairAuthorization authority, LineageCoordinationEpoch row, LineageCycleEvidence last,
        LineageConvergenceDecision convergence, CancellationToken cancellation)
    {
        if (row.ProjectId != authority.ProjectId || row.AuthorizationId != authority.Id || row.Admission != last.Admission)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var receipt = row.Receipt();
        await LineageRepairEvidence.RequireRootAsync(db, authority, cancellation);
        var previous = await EfCollaborationStore.FindAsync(db, authority.ProjectId, receipt.PreviousSessionId, cancellation);
        var child = await EfCollaborationStore.FindAsync(db, authority.ProjectId, receipt.ChildSessionId, cancellation);
        child.RequireAwaitingDecision(1);
        var current = await EfCollaborationStore.CaptureAsync(db, authority.ProjectId, child.RunId, cancellation);
        child.RequireCurrent(current);
        var reconstructed = LineageCoordinationHandoff.Reconstruct(authority, previous, child.Id, current, last, convergence);
        if (reconstructed != receipt || child.CreatedUtc != row.CreatedUtc)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return receipt;
    }

    internal static async Task RequireChainAsync(AppDbContext db, LineageRepairAuthorization authority,
        IReadOnlyList<LineageCoordinationEpoch> rows, IReadOnlyList<LineageCycleEvidence> cycles, CancellationToken cancellation)
    {
        var approval = authority.Approval();
        if (rows.Count > cycles.Count || rows.Count > 8)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var previousId = authority.RootSessionId;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var receipt = row.Receipt();
            if (row.ProjectId != authority.ProjectId || row.AuthorizationId != authority.Id || row.Admission != i + 1 ||
                receipt.PreviousSessionId != previousId || authority.Admissions()[i].SessionId != previousId ||
                (i + 1 < cycles.Count && authority.Admissions()[i + 1].SessionId != receipt.ChildSessionId))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var previous = await EfCollaborationStore.FindAsync(db, authority.ProjectId, previousId, cancellation);
            var child = await EfCollaborationStore.FindAsync(db, authority.ProjectId, receipt.ChildSessionId, cancellation);
            child.RequireCurrent(receipt.Child);
            var prefix = LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns,
                cycles.Take(i + 1).ToArray());
            if (LineageCoordinationHandoff.Reconstruct(authority, previous, child.Id, child.Binding(), cycles[i], prefix) != receipt ||
                child.CreatedUtc != row.CreatedUtc || (i + 1 < rows.Count && child.State != CollaborationSessionState.Continued))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            previousId = child.Id;
        }

        if (cycles.Count > rows.Count + 1)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    internal static async Task InterruptChildAsync(AppDbContext db, ProjectId project, string? authorityId,
        string? previousSessionId, DateTimeOffset now, CancellationToken cancellation)
    {
        var epochs = db.LineageCoordinationEpochs.Where(e => e.ProjectId == project);
        if (authorityId is null)
        {
            authorityId = await epochs.Where(e => e.PreviousSessionId == previousSessionId || e.ChildSessionId == previousSessionId)
                .Select(e => e.AuthorizationId).FirstOrDefaultAsync(cancellation);
        }

        if (authorityId is null)
        {
            return;
        }

        epochs = epochs.Where(e => e.AuthorizationId == authorityId);
        var children = await epochs.Select(e => e.ChildSessionId).ToListAsync(cancellation);
        foreach (var childId in children)
        {
            var child = await EfCollaborationStore.FindAsync(db, project, childId, cancellation);
            if (child.State == CollaborationSessionState.AwaitingDecision)
            {
                child.Interrupt(now);
                Record(db, child, "CollaborationStopped", null, now);
            }
        }
    }

    private static void Record(AppDbContext db, CollaborationSession session, string kind, string? receiptSha256,
        DateTimeOffset now) => ActivityLog.Append(db, ActivityEvent.Create(session.ProjectId, kind, now,
        new ActivityDetails(ActivityActor.Host, ReferenceType: "CollaborationSession", ReferenceId: session.Id,
            ReferenceSequence: session.Revision, SourceSha256: session.SourceSha256,
            PayloadJson: JsonSerializer.Serialize(new { state = session.State.ToString(), dispatchEnabled = false, receiptSha256 }))));
}
