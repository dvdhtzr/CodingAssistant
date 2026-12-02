using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owns smoke receipts. All writes use one transaction with the authoritative scope read.
/// No process launch, runtime qualification or result submission endpoint is implemented.</summary>
internal sealed class EfSourceSmokeEvidenceStore(IDbContextFactory<AppDbContext> contexts,
    ISourceSmokeScopeInspector inspector, TimeProvider clock) : ISourceSmokeEvidenceStore
{
    public async Task<SourceSmokeReservation> ReserveAsync(ProjectId projectId, string runId, SourceSmokeAdmission admission,
        CancellationToken cancellation)
    {
        _ = HexId.Require(runId);
        SourceSmokeReceipt.RequireConsent(admission);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var current = await ReadScopeAsync(context, projectId, runId, cancellation);
        var existing = await context.SourceSmokeReceipts.SingleOrDefaultAsync(r => r.RequestId == admission.RequestId, cancellation);
        if (existing is not null)
        {
            if (!existing.Matches(projectId, runId, admission))
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            await transaction.CommitAsync(cancellation);
            return new SourceSmokeReservation(SourceSmokeReceiptView.From(existing, current), false);
        }

        if (current is null || current.ProjectId != projectId || current.RunId != runId)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        var item = SourceSmokeReceipt.Reserve(current, admission, clock.GetUtcNow());
        // An unfinished or unconfirmed cleanup cannot be bypassed by a new request. There is no
        // reconciliation method until the qualified native lifecycle is ported.
        if (await context.SourceSmokeReceipts.AnyAsync(r => r.ProjectId == projectId && !r.CleanupConfirmed, cancellation))
        {
            throw new DomainException(ErrorCode.SmokeBusy);
        }

        context.SourceSmokeReceipts.Add(item);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(ErrorCode.SmokeBusy);
        }

        await transaction.CommitAsync(cancellation);
        return new SourceSmokeReservation(SourceSmokeReceiptView.From(item, current), true);
    }

    public async Task<SourceSmokeReceiptView> RecordAsync(ProjectId projectId, string receiptId, SourceSmokeObservation observation,
        CancellationToken cancellation)
    {
        _ = HexId.Require(receiptId);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var item = await context.SourceSmokeReceipts.SingleOrDefaultAsync(r => r.Id == receiptId && r.ProjectId == projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var current = await ReadScopeAsync(context, projectId, item.RunId, cancellation);
        item.Record(observation, clock.GetUtcNow());
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await transaction.CommitAsync(cancellation);
        return SourceSmokeReceiptView.From(item, current);
    }

    public async Task<IReadOnlyList<SourceSmokeReceiptView>> ListAsync(ProjectId projectId, string runId, CancellationToken cancellation)
    {
        _ = HexId.Require(runId);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var current = await ReadScopeAsync(context, projectId, runId, cancellation);
        var rows = await context.SourceSmokeReceipts.AsNoTracking().Where(r => r.ProjectId == projectId && r.RunId == runId)
            .OrderByDescending(r => r.StartedUtc).ThenByDescending(r => r.Id).Take(200).ToListAsync(cancellation);
        var views = rows.Select(r => SourceSmokeReceiptView.From(r, current)).ToArray();
        await transaction.CommitAsync(cancellation);
        return views;
    }

    public async Task RecoverAsync(CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var running = await context.SourceSmokeReceipts.Where(r => r.State == SourceSmokeReceiptState.Running).ToListAsync(cancellation);
        var now = clock.GetUtcNow();
        foreach (var item in running)
        {
            item.Interrupt(now);
        }

        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private async Task<SourceSmokeScopeBinding?> ReadScopeAsync(AppDbContext context, ProjectId projectId, string runId,
        CancellationToken cancellation) =>
        inspector.Inspect(await EfEngineeringVerificationReader.ReadAsync(context, projectId, runId, cancellation));
}
