using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Atlas;

public sealed record AtlasImportRequest(string? RepositoryUrl, string? CommitSha);

/// <summary>Downloads the archive of one exact public GitHub commit (implemented in Infrastructure; fixed origin).</summary>
public interface IGitHubArchiveDownloader
{
    Task<byte[]> DownloadAsync(GitHubCommit commit, CancellationToken cancellation);
}

/// <summary>What the Code Atlas makes of a downloaded archive.</summary>
public sealed record AtlasImportBuild(IReadOnlyList<(string Path, string Sha256, string Content)> Files, string SourceRevision,
    string Coverage, int ExcludedFiles, string GraphJson);

/// <summary>Parses an archive and indexes its source (implemented in the CodeAtlas project). Nothing is extracted or run.</summary>
public interface IAtlasImportBuilder
{
    AtlasImportBuild Build(string importId, byte[] archive, string label);
}

/// <summary>Owner of <c>atlas_imports</c> and <c>atlas_import_files</c>.</summary>
public interface IAtlasImportStore
{
    Task<IReadOnlyList<AtlasImport>> ListAsync(ProjectId projectId, CancellationToken cancellation);

    Task<AtlasImport?> FindAsync(ProjectId projectId, string importId, CancellationToken cancellation);

    Task<AtlasImportFile?> FileAsync(ProjectId projectId, string importId, string path, CancellationToken cancellation);

    /// <summary>
    /// Saves an import with its files. Returns the existing import for the same commit if one was saved meanwhile;
    /// refuses with ATLAS_IMPORT_LIMIT when the project already has the maximum.
    /// </summary>
    Task<AtlasImport> AddAsync(AtlasImport import, IReadOnlyList<AtlasImportFile> files, CancellationToken cancellation);
}

/// <summary>
/// Imports of exact public GitHub commits into the Code Atlas (v1 <c>CodeAtlasRepositoryImportStore</c>). The URL
/// is checked before any network call; an already-imported commit is never downloaded again; at most four per project.
/// </summary>
public sealed class AtlasImportService(
    ProjectService projects,
    IAtlasImportStore store,
    IGitHubArchiveDownloader downloader,
    IAtlasImportBuilder builder,
    TimeProvider clock)
{
    public async Task<IReadOnlyList<AtlasImport>> ListAsync(ProjectId projectId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return await store.ListAsync(projectId, cancellation);
    }

    /// <summary>One import of this project; another project's import ID is NOT_FOUND.</summary>
    public async Task<AtlasImport> GetAsync(ProjectId projectId, string importId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return HexId.IsValid(importId)
            ? await store.FindAsync(projectId, importId, cancellation) ?? throw new DomainException(ErrorCode.NotFound)
            : throw new DomainException(ErrorCode.InvalidId);
    }

    /// <summary>One saved file of an import; only the exact saved paths are reachable.</summary>
    public async Task<AtlasImportFile> FileAsync(ProjectId projectId, string importId, string? path, CancellationToken cancellation)
    {
        if (!HexId.IsValid(importId) || string.IsNullOrWhiteSpace(path) || path.Length > 240)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = await projects.GetAsync(projectId, cancellation);
        return await store.FileAsync(projectId, importId, path, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
    }

    public async Task<AtlasImport> ImportAsync(ProjectId projectId, AtlasImportRequest request, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        var commit = GitHubCommit.Parse(request.RepositoryUrl, request.CommitSha);
        var existing = await store.ListAsync(projectId, cancellation);
        if (existing.FirstOrDefault(i => i.RepositoryUrl == commit.RepositoryUrl && i.CommitSha == commit.Commit) is { } same)
        {
            return same; // Idempotent: the same pinned commit is never downloaded twice.
        }

        if (existing.Count >= AtlasImport.MaxPerProject)
        {
            throw new DomainException(ErrorCode.AtlasImportLimit);
        }

        var archive = await downloader.DownloadAsync(commit, cancellation);
        var id = HexId.New();
        var build = builder.Build(id, archive, commit.Owner + "/" + commit.Repo);
        var import = AtlasImport.Create(id, projectId, commit, build.SourceRevision, build.Coverage, build.Files.Count,
            build.ExcludedFiles, build.GraphJson, clock.GetUtcNow());
        return await store.AddAsync(import, [.. build.Files.Select(f => AtlasImportFile.Create(id, f.Path, f.Sha256, f.Content))],
            cancellation);
    }
}
