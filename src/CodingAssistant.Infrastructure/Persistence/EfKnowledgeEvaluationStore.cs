using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfKnowledgeEvaluationStore(IDbContextFactory<AppDbContext> contexts) : IKnowledgeEvaluationStore
{
    public async Task<KnowledgeEvaluationReport> SaveAsync(KnowledgeEvaluationReport report, CancellationToken cancellation)
    {
        report.Require();
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var existing = await context.KnowledgeEvaluationReports.SingleOrDefaultAsync(row => row.ReportId == report.ReportId, cancellation);
        if (existing is not null)
        {
            if (existing.ReportSha256 != report.Digest())
                throw new DomainException(ErrorCode.IdempotencyConflict);
            return existing.ToDomain();
        }

        context.KnowledgeEvaluationReports.Add(KnowledgeEvaluationReportRow.From(report));
        await context.SaveChangesAsync(cancellation);
        return report;
    }

    public async Task<KnowledgeEvaluationReport?> FindAsync(string reportId, CancellationToken cancellation)
    {
        if (!HexId.IsValid(reportId))
            throw new DomainException(ErrorCode.InvalidId);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return (await context.KnowledgeEvaluationReports.AsNoTracking()
            .SingleOrDefaultAsync(row => row.ReportId == reportId, cancellation))?.ToDomain();
    }
}
