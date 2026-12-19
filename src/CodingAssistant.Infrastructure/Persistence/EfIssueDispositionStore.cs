using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Append-only owner disposition history. A duplicate revision is the only write conflict this store maps.</summary>
internal sealed class EfIssueDispositionStore(IDbContextFactory<AppDbContext> contexts, IRepairProposalStore issues,
    TimeProvider clock) : IIssueDispositionStore
{
    private const int SqliteConstraintPrimaryKey = 1555;
    private const int SqliteConstraintUnique = 2067;

    public async Task<EngineeringIssue?> FindIssueAsync(ProjectId project, string issueId, CancellationToken cancellation)
    {
        // A finding stays dispositionable from the run it came from, even after a repair has made a newer run current.
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var runIds = await context.EngineeringRuns.AsNoTracking().Where(r => r.ProjectId == project)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).ToListAsync(cancellation);
        foreach (var runId in runIds)
        {
            var page = await issues.IssuesAsync(project, runId, cancellation);
            var found = page.Issues.Select(entry => entry.Issue).SingleOrDefault(issue => issue.Id == issueId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<IssueDispositionRecord>> HistoryAsync(ProjectId project, string issueId,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var rows = await context.IssueDispositions.AsNoTracking()
            .Where(d => d.ProjectId == project && d.IssueId == issueId)
            .OrderBy(d => d.Revision)
            .ToListAsync(cancellation);
        return rows.Select(row => row.ToRecord()).ToArray();
    }

    public async Task AppendAsync(ProjectId project, IssueDispositionRecord record, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.IssueDispositions.Add(IssueDisposition.Create(project, record, clock.GetUtcNow()));
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateException error) when (IsDuplicateRevision(error))
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }

    private static bool IsDuplicateRevision(DbUpdateException error) =>
        error.InnerException is SqliteException sqlite &&
        sqlite.SqliteExtendedErrorCode is SqliteConstraintPrimaryKey or SqliteConstraintUnique;
}
