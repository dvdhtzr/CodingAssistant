using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of <c>web_test_lists</c> and <c>web_test_runs</c>. Every read is scoped to the project.</summary>
internal sealed class EfWebTestStore(IDbContextFactory<AppDbContext> contexts) : IWebTestStore, IWebTestResults
{
    private const int MaxFailuresShown = 5;

    public async Task<WebTestList?> LatestListAsync(ProjectId projectId, string planSha256, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        // A failed or stopped proposal does not hide the list that was there before it.
        return await context.WebTestLists.AsNoTracking().Where(l => l.ProjectId == projectId && l.PlanSha256 == planSha256)
            .OrderBy(l => l.Status == WebTestListStatus.Failed || l.Status == WebTestListStatus.Interrupted ? 1 : 0)
            .ThenByDescending(l => l.CreatedUtc).ThenByDescending(l => l.Id).FirstOrDefaultAsync(cancellation);
    }

    public async Task<WebTestList?> FindListAsync(ProjectId projectId, string listId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.WebTestLists.AsNoTracking().SingleOrDefaultAsync(l => l.Id == listId && l.ProjectId == projectId, cancellation);
    }

    public async Task<bool> TryAddAsync(WebTestList list, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.WebTestLists.Add(list);
        return await SavedAsync(context, cancellation);
    }

    public Task<WebTestList> UpdateListAsync(ProjectId projectId, string listId, Action<WebTestList> change, CancellationToken cancellation) =>
        UpdateAsync(context => context.WebTestLists.SingleOrDefaultAsync(l => l.Id == listId && l.ProjectId == projectId, cancellation),
            change, cancellation);

    public async Task<IReadOnlyList<WebTestRun>> RunsAsync(ProjectId projectId, int limit, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.WebTestRuns.AsNoTracking().Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.StartedUtc).ThenByDescending(r => r.Id).Take(limit).ToListAsync(cancellation);
    }

    public async Task<WebTestRun?> FindRunAsync(ProjectId projectId, string runId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.WebTestRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.ProjectId == projectId, cancellation);
    }

    public async Task<bool> TryAddAsync(WebTestRun run, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (await context.WebTestRuns.AnyAsync(r => r.State == WebTestRunState.Running, cancellation))
        {
            return false;
        }

        context.WebTestRuns.Add(run);
        var saved = await SavedAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
        return saved;
    }

    public Task<WebTestRun> UpdateRunAsync(ProjectId projectId, string runId, Action<WebTestRun> change, CancellationToken cancellation) =>
        UpdateAsync(context => context.WebTestRuns.SingleOrDefaultAsync(r => r.Id == runId && r.ProjectId == projectId, cancellation),
            change, cancellation);

    public async Task RecoverAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        (await context.WebTestLists.Where(l => l.Status == WebTestListStatus.Writing).ToListAsync(cancellation)).ForEach(l => l.Interrupt(now));
        (await context.WebTestRuns.Where(r => r.State == WebTestRunState.Running).ToListAsync(cancellation)).ForEach(r => r.Interrupt(now));
        await context.SaveChangesAsync(cancellation);
    }

    public async Task<string?> ForSourceAsync(ProjectId projectId, string sourceSha256, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var run = await context.WebTestRuns.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.SourceSha256 == sourceSha256 && r.State == WebTestRunState.Recorded &&
                r.Status != "VERIFICATION_BLOCKED")
            .OrderByDescending(r => r.StartedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
        if (run?.Report is not { } report)
        {
            return null;
        }

        var list = await context.WebTestLists.AsNoTracking().SingleOrDefaultAsync(l => l.Id == run.ListId && l.ProjectId == projectId, cancellation);
        if (list is null || list.TestsSha256 != run.ListSha256)
        {
            return null;
        }

        // Short on purpose: it shares the model's context with the files. A failed test is given with its steps up to the failure.
        var results = report.Results.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var failed = list.Tests.Where(t => results.TryGetValue(t.Id, out var r) && !r.Passed).ToArray();
        return JsonSerializer.Serialize(new
        {
            status = report.Status,
            fileProblems = report.Problems.Take(MaxFailuresShown),
            testsPassed = report.Results.Count(r => r.Passed),
            testsFailed = failed.Length,
            firstFailures = failed.Take(MaxFailuresShown).Select(t => new
            {
                t.Title,
                requirement = t.Source.Reference,
                steps = t.Steps.Take(results[t.Id].Step ?? t.Steps.Count).Select(s => string.Join(" | ", new[] { s.Action, s.Target, s.Value }.Where(x => x is not null))),
                reason = results[t.Id].Reason,
                textOnPage = results[t.Id].Seen,
            }),
        });
    }

    private async Task<T> UpdateAsync<T>(Func<AppDbContext, Task<T?>> find, Action<T> change, CancellationToken cancellation)
        where T : class
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var item = await find(context) ?? throw new DomainException(ErrorCode.NotFound);
        change(item);
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return item;
    }

    private static async Task<bool> SavedAsync(AppDbContext context, CancellationToken cancellation)
    {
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
}

internal sealed class WebTestListConfiguration : IEntityTypeConfiguration<WebTestList>
{
    public void Configure(EntityTypeBuilder<WebTestList> entity)
    {
        entity.ToTable("web_test_lists", table => table.HasCheckConstraint("ck_web_test_lists_tests",
            "(status IN ('Proposed','Approved')) = (tests_json IS NOT NULL AND tests_sha256 IS NOT NULL)"));
        entity.HasKey(l => l.Id);
        entity.Property(l => l.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(l => l.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(l => l.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(l => l.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");
        entity.Property(l => l.SpecificationSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("specification_sha256");
        entity.Property(l => l.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(l => l.ModelDigest).HasMaxLength(Sha256Hex.Length).HasColumnName("model_digest");
        entity.Property(l => l.Status).AsCheckedText(entity, "web_test_lists", "status").IsConcurrencyToken();
        entity.Property(l => l.TestsJson).HasMaxLength(WebTestListRules.MaxBytes).HasColumnName("tests_json");
        entity.Property(l => l.TestsSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("tests_sha256");
        entity.Property(l => l.ProposedSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("proposed_sha256");
        entity.Property(l => l.ErrorCode).HasMaxLength(80).HasColumnName("error_code");
        entity.Property(l => l.JobId).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("job_id");
        entity.Property(l => l.CreatedUtc).HasColumnName("created_utc");
        entity.Property(l => l.UpdatedUtc).HasColumnName("updated_utc");
        entity.Ignore(l => l.Tests);
        entity.HasIndex(l => l.ProjectId).IsUnique().HasFilter("status = 'Writing'").HasDatabaseName("ix_web_test_lists_writing");
        entity.HasIndex(l => new { l.ProjectId, l.PlanSha256, l.CreatedUtc }).HasDatabaseName("ix_web_test_lists_recent");
        entity.HasOne<Project>().WithMany().HasForeignKey(l => l.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class WebTestRunConfiguration : IEntityTypeConfiguration<WebTestRun>
{
    public void Configure(EntityTypeBuilder<WebTestRun> entity)
    {
        entity.ToTable("web_test_runs", table => table.HasCheckConstraint("ck_web_test_runs_lifecycle",
            "(state = 'Running' AND report_json IS NULL AND finished_utc IS NULL) OR " +
            "(state = 'Recorded' AND report_json IS NOT NULL AND finished_utc IS NOT NULL) OR " +
            "(state = 'Interrupted' AND report_json IS NULL AND finished_utc IS NOT NULL)"));
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(r => r.ListId).HasMaxLength(HexId.Length).HasColumnName("list_id");
        entity.Property(r => r.ListSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("list_sha256");
        entity.Property(r => r.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(r => r.ReviewBindingSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("review_binding_sha256");
        entity.Property(r => r.Permission).HasMaxLength(120).HasColumnName("permission");
        entity.Property(r => r.PinsJson).HasMaxLength(1000).HasColumnName("pins_json");
        entity.Property(r => r.State).AsCheckedText(entity, "web_test_runs", "state").IsConcurrencyToken();
        entity.Property(r => r.Stage).HasMaxLength(20).HasColumnName("stage");
        entity.Property(r => r.Status).HasMaxLength(40).HasColumnName("status");
        entity.Property(r => r.ReportJson).HasMaxLength(100000).HasColumnName("report_json");
        entity.Property(r => r.ContainerRemoved).HasColumnName("container_removed");
        entity.Property(r => r.JobId).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("job_id");
        entity.Property(r => r.StartedUtc).HasColumnName("started_utc");
        entity.Property(r => r.FinishedUtc).HasColumnName("finished_utc");
        entity.Ignore(r => r.Pins);
        entity.Ignore(r => r.Report);
        entity.HasIndex(r => r.ProjectId).IsUnique().HasFilter("state = 'Running'").HasDatabaseName("ix_web_test_runs_running");
        entity.HasIndex(r => new { r.ProjectId, r.StartedUtc }).HasDatabaseName("ix_web_test_runs_recent");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<WebTestList>().WithMany().HasForeignKey(r => r.ListId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(r => r.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}
