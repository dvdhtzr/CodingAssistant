using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Drafts;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Owner of <c>project_drafts</c>, <c>project_draft_events</c> and <c>project_draft_files</c>. The planning state
/// comes from the Planning module's own query on the same transaction.
/// </summary>
internal sealed class EfDraftStore(IDbContextFactory<AppDbContext> contexts) : IDraftStore
{
    public async Task<ProjectDraftState> LoadAsync(ProjectId projectId, string draftId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return await LoadAsync(context, projectId, draftId, cancellation);
    }

    public async Task<ProjectDraftState?> LatestAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return await LatestAsync(context, projectId, cancellation);
    }

    internal static async Task<ProjectDraftState?> LatestAsync(AppDbContext context, ProjectId projectId, CancellationToken cancellation)
    {
        var id = await context.ProjectDrafts.Where(d => d.ProjectId == projectId)
            .OrderByDescending(d => d.CreatedUtc).ThenByDescending(d => d.Id).Select(d => d.Id).FirstOrDefaultAsync(cancellation);
        return id is null ? null : await LoadAsync(context, projectId, id, cancellation);
    }

    public async Task<ProjectDraftState> AdmitAsync(ProjectId projectId, Func<PlanningState, ProjectDraftState> admit,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var state = admit(await EfPlanningStore.LoadAsync(context, projectId, cancellation));
        await SaveAsync(context, state, ErrorCode.BuildBusy, cancellation); // A second running draft is BUILD_BUSY.
        await transaction.CommitAsync(cancellation);
        return state;
    }

    public Task<T> UpdateAsync<T>(ProjectId projectId, string draftId, Func<ProjectDraftState, T> change,
        CancellationToken cancellation) =>
        UpdateCoreAsync(projectId, draftId, change, null, cancellation);

    public Task<ProjectDraftState> UpdateObservedAsync(ProjectId projectId, string draftId,
        Func<ProjectDraftState, ProjectDraftState> change, Func<ProjectDraftState, ActivityEvent?> observation,
        CancellationToken cancellation) => UpdateCoreAsync(projectId, draftId, change, observation, cancellation);

    private async Task<T> UpdateCoreAsync<T>(ProjectId projectId, string draftId, Func<ProjectDraftState, T> change,
        Func<ProjectDraftState, ActivityEvent?>? observation, CancellationToken cancellation)
    {
        using var timing = Ao4PerformanceDiagnostics.Start("store.draft");
        using var contextTiming = Ao4PerformanceDiagnostics.Start("store.draft.context-acquire");
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        contextTiming?.Stop();
        using var transactionTiming = Ao4PerformanceDiagnostics.Start("store.draft.transaction-begin");
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        transactionTiming?.Stop();
        var state = await LoadAsync(context, projectId, draftId, cancellation);
        var result = change(state);
        await SaveAsync(context, state, ErrorCode.InvalidState, cancellation);
        if (observation?.Invoke(state) is { } receipt)
        {
            await EfOptionalArtifactReceipt.TryAppendAsync(context, projectId, receipt, cancellation);
        }

        await transaction.CommitAsync(cancellation);
        return result;
    }

    public async Task<int> InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        List<(ProjectId Project, string Draft)> running;
        await using (var context = await contexts.CreateDbContextAsync(cancellation))
        {
            running = [.. (await context.ProjectDrafts.AsNoTracking().Where(d => d.Status == ProjectDraftStatus.Running)
                .Select(d => new { d.ProjectId, d.Id }).ToListAsync(cancellation)).Select(d => (d.ProjectId, d.Id))];
        }

        foreach (var (project, draft) in running)
        {
            await UpdateAsync(project, draft, s =>
            {
                s.Interrupt(now);
                return true;
            }, cancellation);
        }

        return running.Count;
    }

    private static async Task SaveAsync(AppDbContext context, ProjectDraftState state, ErrorCode conflict, CancellationToken cancellation)
    {
        context.AddRange(state.Added);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(conflict);
        }
    }

    private static async Task<ProjectDraftState> LoadAsync(AppDbContext context, ProjectId projectId, string draftId,
        CancellationToken cancellation)
    {
        var draft = await context.ProjectDrafts.SingleOrDefaultAsync(d => d.Id == draftId && d.ProjectId == projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var planning = await EfPlanningStore.LoadAsync(context, projectId, cancellation);
        var events = await context.ProjectDraftEvents.Where(e => e.DraftId == draftId).ToListAsync(cancellation);
        var files = await context.ProjectDraftFiles.Where(f => f.DraftId == draftId).ToListAsync(cancellation);
        return new ProjectDraftState(planning, draft, events, files);
    }
}

/// <summary>Owner of <c>html_artifacts</c>.</summary>
internal sealed class EfHtmlArtifactStore(IDbContextFactory<AppDbContext> contexts) : IHtmlArtifactStore
{
    public async Task<HtmlArtifact?> LatestAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.HtmlArtifacts.AsNoTracking().Where(a => a.ProjectId == projectId)
            .OrderByDescending(a => a.CreatedUtc).ThenByDescending(a => a.Id).FirstOrDefaultAsync(cancellation);
    }

    public async Task AddAsync(HtmlArtifact artifact, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.HtmlArtifacts.Add(artifact);
        await context.SaveChangesAsync(cancellation);
    }

    public async Task AddObservedAsync(HtmlArtifact artifact, ActivityEvent? observation, CancellationToken cancellation)
    {
        using var timing = Ao4PerformanceDiagnostics.Start("store.html");
        if (observation is null)
        {
            await AddAsync(artifact, cancellation);
            return;
        }

        using var contextTiming = Ao4PerformanceDiagnostics.Start("store.html.context-acquire");
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        contextTiming?.Stop();
        using var transactionTiming = Ao4PerformanceDiagnostics.Start("store.html.transaction-begin");
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        transactionTiming?.Stop();
        context.HtmlArtifacts.Add(artifact);
        await context.SaveChangesAsync(cancellation);
        await EfOptionalArtifactReceipt.TryAppendAsync(context, artifact.ProjectId, observation, cancellation);
        await transaction.CommitAsync(cancellation);
    }
}

internal sealed class ProjectDraftConfiguration : IEntityTypeConfiguration<ProjectDraft>
{
    public void Configure(EntityTypeBuilder<ProjectDraft> entity)
    {
        entity.ToTable("project_drafts");
        entity.HasKey(d => d.Id);
        entity.Property(d => d.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(d => d.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(d => d.SpecificationVersion).HasColumnName("specification_version");
        entity.Property(d => d.SpecificationSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("specification_sha256");
        entity.Property(d => d.Model).HasMaxLength(160).HasColumnName("model");

        // Concurrency token: an owner stop and a late save cannot both apply.
        entity.Property(d => d.Status).AsCheckedText(entity, "project_drafts", "status").IsConcurrencyToken();
        entity.Property(d => d.Phase).HasMaxLength(60).HasColumnName("phase");
        entity.Property(d => d.ErrorCode).HasMaxLength(80).HasColumnName("error_code");
        entity.Property(d => d.ArchitectureSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("architecture_sha256");
        entity.Property(d => d.JobId).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("job_id");
        entity.Property(d => d.CreatedUtc).HasColumnName("created_utc");
        entity.Property(d => d.UpdatedUtc).HasColumnName("updated_utc");

        // One running draft per project (v1 project_draft_active).
        entity.HasIndex(d => d.ProjectId).IsUnique().HasFilter("status = 'Running'").HasDatabaseName("ix_project_drafts_active");
        entity.HasIndex(d => new { d.ProjectId, d.CreatedUtc }).HasDatabaseName("ix_project_drafts_recent");
        entity.HasOne<Project>().WithMany().HasForeignKey(d => d.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ProjectDraftEventConfiguration : IEntityTypeConfiguration<ProjectDraftEvent>
{
    public void Configure(EntityTypeBuilder<ProjectDraftEvent> entity)
    {
        entity.ToTable("project_draft_events", t => t.HasCheckConstraint("ck_project_draft_events_sequence", "sequence > 0"));
        entity.HasKey(e => new { e.DraftId, e.Sequence });
        entity.Property(e => e.DraftId).HasMaxLength(HexId.Length).HasColumnName("draft_id");
        entity.Property(e => e.Sequence).ValueGeneratedNever().HasColumnName("sequence");
        entity.Property(e => e.Kind).HasMaxLength(60).HasColumnName("kind");
        entity.Property(e => e.Detail).HasMaxLength(160).HasColumnName("detail");
        entity.Property(e => e.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<ProjectDraft>().WithMany().HasForeignKey(e => e.DraftId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ProjectDraftFileConfiguration : IEntityTypeConfiguration<ProjectDraftFile>
{
    public void Configure(EntityTypeBuilder<ProjectDraftFile> entity)
    {
        entity.ToTable("project_draft_files");
        entity.HasKey(f => new { f.DraftId, f.Path });
        entity.Property(f => f.DraftId).HasMaxLength(HexId.Length).HasColumnName("draft_id");
        entity.Property(f => f.Path).HasMaxLength(140).UseCollation("NOCASE").HasColumnName("path");
        entity.Property(f => f.Purpose).HasMaxLength(240).HasColumnName("purpose");
        entity.Property(f => f.Content).HasMaxLength(Domain.Engineering.EngineeringLimits.MaxFileCharacters + 1).HasColumnName("content");
        entity.Property(f => f.Sha256).HasMaxLength(Sha256Hex.Length).HasColumnName("sha256");
        entity.Property(f => f.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<ProjectDraft>().WithMany().HasForeignKey(f => f.DraftId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class HtmlArtifactConfiguration : IEntityTypeConfiguration<HtmlArtifact>
{
    public void Configure(EntityTypeBuilder<HtmlArtifact> entity)
    {
        entity.ToTable("html_artifacts");
        entity.HasKey(a => a.Id);
        entity.Property(a => a.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(a => a.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(a => a.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(a => a.Html).HasMaxLength(8001).HasColumnName("html");
        entity.Property(a => a.Sha256).HasMaxLength(Sha256Hex.Length).HasColumnName("sha256");
        entity.Property(a => a.CreatedUtc).HasColumnName("created_utc");
        entity.HasIndex(a => new { a.ProjectId, a.CreatedUtc });
        entity.HasOne<Project>().WithMany().HasForeignKey(a => a.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
