using System.Text.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfRepairRecheckStore(IDbContextFactory<AppDbContext> contexts, IRepairCycleStore cycles) : IRepairRecheckStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<(JobId Id, bool Created)> AdmitAsync(ProjectId project, JobId cycle, DateTimeOffset now,
        CancellationToken cancellation)
    {
        // The cycle must be a succeeded, current repair; its exact binding is captured in the recheck's payload.
        var work = await cycles.RequireRecheckAsync(project, cycle, cancellation);
        var payload = JsonSerializer.Serialize(new RepairRecheckJob(cycle.Value, work.Binding.Digest()), Json);
        var binding = Sha256Hex.Of(payload);

        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var existing = await context.RepairRechecks.AsNoTracking()
            .SingleOrDefaultAsync(r => r.CycleId == cycle && r.ProjectId == project, cancellation);
        if (existing is not null)
        {
            return (existing.Id, false);
        }

        var job = Job.Create(RepairRecheckHandler.JobKind, project, payload, binding, 1, now);
        context.Jobs.Add(job);
        context.RepairRechecks.Add(RepairRecheck.Create(job.Id, project, cycle, binding.Value, now));
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return (job.Id, true);
    }

    public async Task<RepairRecheckJobView?> LatestAsync(ProjectId project, JobId cycle, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var row = await context.RepairRechecks.AsNoTracking()
            .SingleOrDefaultAsync(r => r.CycleId == cycle && r.ProjectId == project, cancellation);
        return row is null ? null : await ViewAsync(context, row, cancellation);
    }

    public async Task<RepairRecheckJobView> GetAsync(ProjectId project, JobId recheck, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var row = await context.RepairRechecks.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == recheck && r.ProjectId == project, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        return await ViewAsync(context, row, cancellation);
    }

    public async Task<RepairRecheckWork> RequireWorkAsync(ProjectId project, JobId recheck, string? binding,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var row = await context.RepairRechecks.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == recheck && r.ProjectId == project, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == recheck, cancellation);
        if (job.State != JobState.Running || binding is null || job.BindingSha256 != binding || row.VerdictsJson is not null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return await cycles.RequireRecheckAsync(project, row.CycleId, cancellation);
    }

    public async Task CompleteAsync(ProjectId project, JobId recheck, string? binding, IReadOnlyList<RepairRecheckFindingView> findings,
        DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await context.RepairRechecks.SingleOrDefaultAsync(r => r.Id == recheck && r.ProjectId == project, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == recheck, cancellation);
        if (job.State != JobState.Running || binding is null || job.BindingSha256 != binding)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var verdictsJson = JsonSerializer.Serialize(findings, Json);
        row.Complete(verdictsJson, Sha256Hex.Of(verdictsJson).Value, now);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        await transaction.CommitAsync(cancellation);
    }

    private static async Task<RepairRecheckJobView> ViewAsync(AppDbContext context, RepairRecheck row, CancellationToken cancellation)
    {
        var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == row.Id, cancellation);
        var findings = row.VerdictsJson is null
            ? null
            : JsonSerializer.Deserialize<List<RepairRecheckFindingView>>(row.VerdictsJson, Json);
        return new RepairRecheckJobView(row.Id.Value, row.CycleId.Value, job.State.ToString(), row.CreatedUtc, findings);
    }
}
