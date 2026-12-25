using CodingAssistant.Application.Atlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of <c>atlas_imports</c> and <c>atlas_import_files</c>. Every read is scoped to the project.</summary>
internal sealed class EfAtlasImportStore(IDbContextFactory<AppDbContext> contexts) : IAtlasImportStore
{
    /// <summary>The project's imports, newest first, without their graphs.</summary>
    public async Task<IReadOnlyList<AtlasImport>> ListAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await ListAsync(context, projectId, cancellation);
    }

    public async Task<AtlasImport?> FindAsync(ProjectId projectId, string importId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.AtlasImports.AsNoTracking()
            .SingleOrDefaultAsync(i => i.Id == importId && i.ProjectId == projectId, cancellation);
    }

    public async Task<AtlasImportFile?> FileAsync(ProjectId projectId, string importId, string path, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.AtlasImportFiles.AsNoTracking()
            .Where(f => f.ImportId == importId && f.Path == path &&
                context.AtlasImports.Any(i => i.Id == importId && i.ProjectId == projectId))
            .SingleOrDefaultAsync(cancellation);
    }

    public async Task<IReadOnlyList<GuideFile>> FilesAsync(ProjectId projectId, string importId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.AtlasImportFiles.AsNoTracking()
            .Where(f => f.ImportId == importId && context.AtlasImports.Any(i => i.Id == importId && i.ProjectId == projectId))
            .OrderBy(f => f.Path).Select(f => new GuideFile(f.Path, f.Content)).ToListAsync(cancellation);
    }

    public async Task<AtlasImport> AddAsync(AtlasImport import, IReadOnlyList<AtlasImportFile> files, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var existing = await ListAsync(context, import.ProjectId, cancellation);
        if (existing.FirstOrDefault(i => i.Origin == import.Origin && (import.Origin == AtlasImportOrigin.PinnedArtifact
            ? i.ArtifactSha256 == import.ArtifactSha256
            : i.Owner == import.Owner && i.Repo == import.Repo && i.CommitSha == import.CommitSha)) is { } same)
        {
            return same;
        }

        if (existing.Count >= AtlasImport.MaxPerProject)
        {
            throw new DomainException(ErrorCode.AtlasImportLimit);
        }

        context.AtlasImports.Add(import);
        context.AtlasImportFiles.AddRange(files);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(ErrorCode.IdempotencyConflict); // The same commit was imported concurrently.
        }

        await transaction.CommitAsync(cancellation);
        return import;
    }

    private static async Task<IReadOnlyList<AtlasImport>> ListAsync(AppDbContext context, ProjectId projectId,
        CancellationToken cancellation)
    {
        var rows = await context.AtlasImports.AsNoTracking().Where(i => i.ProjectId == projectId)
            .OrderByDescending(i => i.CreatedUtc).ThenByDescending(i => i.Id)
            .Select(i => new
            {
                i.Id,
                i.Owner,
                i.Repo,
                i.CommitSha,
                i.Origin,
                i.ArtifactSha256,
                i.SourceRevision,
                i.Coverage,
                i.FileCount,
                i.ExcludedFiles,
                i.CreatedUtc,
            })
            .ToListAsync(cancellation);
        return [.. rows.Select(r => r.Origin == AtlasImportOrigin.PinnedArtifact
            ? AtlasImport.CreatePinned(r.Id, projectId, r.Repo, r.ArtifactSha256 ?? "", r.SourceRevision, r.Coverage,
                r.FileCount, r.ExcludedFiles, "", r.CreatedUtc)
            : AtlasImport.Create(r.Id, projectId, new GitHubCommit(r.Owner, r.Repo, r.CommitSha), r.SourceRevision,
                r.Coverage, r.FileCount, r.ExcludedFiles, "", r.CreatedUtc))];
    }
}

internal sealed class AtlasImportConfiguration : IEntityTypeConfiguration<AtlasImport>
{
    public void Configure(EntityTypeBuilder<AtlasImport> entity)
    {
        entity.ToTable("atlas_imports");
        entity.HasKey(i => i.Id);
        entity.Property(i => i.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(i => i.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(i => i.Owner).HasMaxLength(100).HasColumnName("owner");
        entity.Property(i => i.Repo).HasMaxLength(100).HasColumnName("repo");
        entity.Property(i => i.CommitSha).HasMaxLength(40).HasColumnName("commit_sha");
        entity.Property(i => i.Origin).HasConversion<int>().HasColumnName("origin");
        entity.Property(i => i.ArtifactSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("artifact_sha256");
        entity.Property(i => i.SourceRevision).HasMaxLength(Sha256Hex.Length).HasColumnName("source_revision");
        entity.Property(i => i.Coverage).HasMaxLength(120).HasColumnName("coverage");
        entity.Property(i => i.FileCount).HasColumnName("file_count");
        entity.Property(i => i.ExcludedFiles).HasColumnName("excluded_files");
        entity.Property(i => i.GraphJson).HasMaxLength(AtlasImport.MaxGraphBytes).HasColumnName("graph_json");
        entity.Property(i => i.CreatedUtc).HasColumnName("created_utc");
        entity.Ignore(i => i.RepositoryUrl);
        entity.Ignore(i => i.Label);

        // The origin is part of what makes a snapshot the same one: a commit is identified by owner,
        // repository and hash, and a pinned artifact by its digest alone.
        entity.HasIndex(i => new { i.ProjectId, i.Owner, i.Repo, i.CommitSha }).IsUnique();
        entity.HasIndex(i => new { i.ProjectId, i.ArtifactSha256 }).IsUnique();
        entity.HasIndex(i => new { i.ProjectId, i.CreatedUtc });
        entity.HasOne<Project>().WithMany().HasForeignKey(i => i.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AtlasImportFileConfiguration : IEntityTypeConfiguration<AtlasImportFile>
{
    public void Configure(EntityTypeBuilder<AtlasImportFile> entity)
    {
        entity.ToTable("atlas_import_files");
        entity.HasKey(f => new { f.ImportId, f.Path });
        entity.Property(f => f.ImportId).HasMaxLength(HexId.Length).HasColumnName("import_id");
        entity.Property(f => f.Path).HasMaxLength(240).UseCollation("NOCASE").HasColumnName("path");
        entity.Property(f => f.Sha256).HasMaxLength(Sha256Hex.Length).HasColumnName("sha256");
        entity.Property(f => f.Content).HasColumnName("content");
        entity.HasOne<AtlasImport>().WithMany().HasForeignKey(f => f.ImportId).OnDelete(DeleteBehavior.Cascade);
    }
}
