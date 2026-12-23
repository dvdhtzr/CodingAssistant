using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of <c>repository_runs</c>. Every read for the owner is scoped to the project.</summary>
internal sealed class EfRepositoryRunStore(IDbContextFactory<AppDbContext> contexts) : IRepositoryRunStore
{
    public async Task<IReadOnlyList<RepositoryRun>> ListAsync(ProjectId projectId, string importId, int limit, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.RepositoryRuns.AsNoTracking().Where(r => r.ProjectId == projectId && r.ImportId == importId)
            .OrderByDescending(r => r.StartedUtc).ThenByDescending(r => r.Id).Take(limit).ToListAsync(cancellation);
    }

    public async Task<RepositoryRun?> FindAsync(ProjectId projectId, string runId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.RepositoryRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.ProjectId == projectId, cancellation);
    }

    public async Task<bool> TryAddAsync(RepositoryRun run, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.RepositoryRuns.Add(run);
        try
        {
            await context.SaveChangesAsync(cancellation);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            return false;
        }
    }

    public async Task<RepositoryRun> UpdateAsync(ProjectId projectId, string runId, Action<RepositoryRun> change, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var run = await context.RepositoryRuns.SingleOrDefaultAsync(r => r.Id == runId && r.ProjectId == projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        change(run);
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return run;
    }

    public async Task<IReadOnlyList<RepositoryRun>> LeftBehindAsync(CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.RepositoryRuns.AsNoTracking().Where(r => !r.ContainersRemoved && r.State != RepositoryRunState.Running)
            .OrderBy(r => r.StartedUtc).ToListAsync(cancellation);
    }

    public async Task InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        (await context.RepositoryRuns.Where(r => r.State == RepositoryRunState.Running).ToListAsync(cancellation)).ForEach(r => r.Interrupt(now));
        await context.SaveChangesAsync(cancellation);
    }
}

internal sealed class RepositoryRunConfiguration : IEntityTypeConfiguration<RepositoryRun>
{
    public void Configure(EntityTypeBuilder<RepositoryRun> entity)
    {
        entity.ToTable("repository_runs", table => table.HasCheckConstraint("ck_repository_runs_lifecycle",
            "(state = 'Running' AND report_json IS NULL AND outcome IS NULL AND finished_utc IS NULL) OR " +
            "(state = 'Recorded' AND report_json IS NOT NULL AND outcome IS NOT NULL AND finished_utc IS NOT NULL) OR " +
            "(state = 'Interrupted' AND report_json IS NULL AND outcome IS NULL AND finished_utc IS NOT NULL)"));
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.ImportId).HasMaxLength(HexId.Length).HasColumnName("import_id");
        entity.Property(r => r.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(r => r.Permission).HasMaxLength(300).HasColumnName("permission");
        entity.Property(r => r.TargetsJson).HasMaxLength(20000).HasColumnName("targets_json");
        entity.Property(r => r.State).AsCheckedText(entity, "repository_runs", "state").IsConcurrencyToken();
        entity.Property(r => r.Step).HasConversion<string>().HasMaxLength(20).HasColumnName("step");
        entity.Property(r => r.StepPart).HasMaxLength(300).HasColumnName("step_part");
        entity.Property(r => r.Outcome).HasConversion<string>().HasMaxLength(20).HasColumnName("outcome");
        entity.Property(r => r.ReportJson).HasMaxLength(RepositoryRun.MaxReport).HasColumnName("report_json");
        entity.Property(r => r.ContainersRemoved).HasColumnName("containers_removed");
        entity.Property(r => r.JobId).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("job_id");
        entity.Property(r => r.StartedUtc).HasColumnName("started_utc");
        entity.Property(r => r.FinishedUtc).HasColumnName("finished_utc");
        entity.Ignore(r => r.Targets);
        entity.Ignore(r => r.Report);
        // One run at a time on this computer, whichever project it belongs to.
        entity.HasIndex(r => r.State).IsUnique().HasFilter("state = 'Running'").HasDatabaseName("ix_repository_runs_running");
        entity.HasIndex(r => new { r.ProjectId, r.ImportId, r.StartedUtc }).HasDatabaseName("ix_repository_runs_recent");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<AtlasImport>().WithMany().HasForeignKey(r => r.ImportId).OnDelete(DeleteBehavior.Cascade);
    }
}
