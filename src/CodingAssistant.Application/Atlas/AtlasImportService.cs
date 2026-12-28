using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Application.Atlas;

public sealed record AtlasImportRequest(string? RepositoryUrl, string? CommitSha);

/// <summary>Opens one public GitHub commit as a new project. A retry with the same request ID opens the same project.</summary>
public sealed record OpenGitHubProjectRequest(string? RequestId, string? RepositoryUrl, string? CommitSha);

/// <summary>Downloads the archive of one exact public GitHub commit (implemented in Infrastructure; fixed origin).</summary>
public interface IGitHubArchiveDownloader
{
    Task<byte[]> DownloadAsync(GitHubCommit commit, CancellationToken cancellation);
}

/// <summary>Asks GitHub which commit is the newest on a public repository's default branch (Infrastructure; fixed origin).</summary>
public interface IGitHubNewestCommit
{
    Task<string> FindAsync(string owner, string repo, CancellationToken cancellation);
}

/// <summary>What the Code Atlas makes of a downloaded archive.</summary>
public sealed record AtlasImportBuild(IReadOnlyList<(string Path, string Sha256, string Content)> Files, string SourceRevision,
    string Coverage, int ExcludedFiles, string GraphJson);

/// <summary>Parses an archive and indexes its source (implemented in the CodeAtlas project). Nothing is extracted or run.</summary>
public interface IAtlasImportBuilder
{
    AtlasImportBuild Build(string importId, byte[] archive, string label);

    /// <summary>
    /// The same parse and index over files that are already in hand, such as a frozen local snapshot.
    /// It goes through the one archive parser rather than beside it, so a pinned snapshot is read under
    /// exactly the rules a downloaded one is: no symlinks, no traversal, the same limits.
    /// </summary>
    AtlasImportBuild BuildPinned(string importId, IReadOnlyList<(string Path, string Content)> files, string label);
}

/// <summary>Owner of <c>atlas_imports</c> and <c>atlas_import_files</c>.</summary>
public interface IAtlasImportStore
{
    Task<IReadOnlyList<AtlasImport>> ListAsync(ProjectId projectId, CancellationToken cancellation);

    Task<AtlasImport?> FindAsync(ProjectId projectId, string importId, CancellationToken cancellation);

    Task<AtlasImportFile?> FileAsync(ProjectId projectId, string importId, string path, CancellationToken cancellation);

    /// <summary>Every saved file of an import, for reading facts and choosing excerpts.</summary>
    Task<IReadOnlyList<GuideFile>> FilesAsync(ProjectId projectId, string importId, CancellationToken cancellation);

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
    IGitHubArchiveDownloader downloader, IGitHubNewestCommit newest,
    IAtlasImportBuilder builder,
    TimeProvider clock)
{
    /// <summary>
    /// This project's repository imports. A pinned local snapshot is deliberately not among them: the
    /// Code Atlas features here are about public commits, and a snapshot that has no repository would
    /// have to be described as one to appear in this list.
    /// </summary>
    public async Task<IReadOnlyList<AtlasImport>> ListAsync(ProjectId projectId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return [.. (await store.ListAsync(projectId, cancellation))
            .Where(import => import.Origin == AtlasImportOrigin.GitHubCommit)];
    }

    /// <summary>This project's pinned local snapshots, which carry no repository and no commit.</summary>
    public async Task<IReadOnlyList<AtlasImport>> PinnedAsync(ProjectId projectId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return [.. (await store.ListAsync(projectId, cancellation))
            .Where(import => import.Origin == AtlasImportOrigin.PinnedArtifact)];
    }

    /// <summary>
    /// Opens one frozen local snapshot, read-only, pinned by its own artifact digest. The caller says
    /// what the digest is and this refuses to save anything else under it, so a snapshot cannot be
    /// opened as an artifact it is not. Nothing is extracted, built or run, and nothing about it is a
    /// repository: it is source that came from outside and was not generated here.
    /// </summary>
    public async Task<AtlasImport> ImportPinnedAsync(ProjectId projectId, string label, string artifactSha256,
        IReadOnlyList<(string Path, string Content)> files, Func<IReadOnlyList<(string Path, string Content)>, string> digest,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(digest);
        _ = await projects.GetAsync(projectId, cancellation);
        if (label is not { Length: > 0 and <= 100 } || !Sha256Hex.IsValid(artifactSha256) || files.Count == 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        // The digest is checked against the files, not taken on trust. A snapshot saved under a digest
        // that is not its own would bind every later reading of it to the wrong artifact.
        if (!string.Equals(digest(files), artifactSha256, StringComparison.Ordinal))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var existing = await store.ListAsync(projectId, cancellation);
        if (existing.FirstOrDefault(import => import.ArtifactSha256 == artifactSha256) is { } same)
        {
            return same; // Idempotent: the same pinned artifact is never parsed twice.
        }

        if (existing.Count >= AtlasImport.MaxPerProject)
        {
            throw new DomainException(ErrorCode.AtlasImportLimit);
        }

        var id = HexId.New();
        var build = builder.BuildPinned(id, files, label);
        var import = AtlasImport.CreatePinned(id, projectId, label, artifactSha256, build.SourceRevision,
            build.Coverage, build.Files.Count, build.ExcludedFiles, build.GraphJson, clock.GetUtcNow());
        return await store.AddAsync(import,
            [.. build.Files.Select(file => AtlasImportFile.Create(id, file.Path, file.Sha256, file.Content))],
            cancellation);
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

    /// <summary>Every saved file of one project-scoped import, for bounded read-only profiles.</summary>
    public async Task<IReadOnlyList<GuideFile>> FilesAsync(ProjectId projectId, string importId,
        CancellationToken cancellation)
    {
        if (!HexId.IsValid(importId))
            throw new DomainException(ErrorCode.InvalidId);

        _ = await projects.GetAsync(projectId, cancellation);
        _ = await store.FindAsync(projectId, importId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        return await store.FilesAsync(projectId, importId, cancellation);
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

        return await SaveAsync(projectId, await DownloadAsync(commit, cancellation), cancellation);
    }

    /// <summary>The newest commit of a public repository, by its exact hash. Nothing is downloaded or saved.</summary>
    public async Task<GitHubCommit> NewestAsync(string? repositoryUrl, CancellationToken cancellation)
    {
        var (owner, repo) = GitHubCommit.ParseRepository(repositoryUrl);
        var address = "https://github.com/" + owner + "/" + repo;
        return GitHubCommit.Parse(address, await newest.FindAsync(owner, repo, cancellation));
    }

    /// <summary>
    /// Creates a project for one exact commit and imports it. The commit is downloaded and read first, so an address
    /// that cannot be opened leaves no empty project behind.
    /// </summary>
    public async Task<AtlasImport> OpenAsync(OpenGitHubProjectRequest request, CancellationToken cancellation)
    {
        var requestId = HexId.Require(request.RequestId);
        var commit = GitHubCommit.Parse(request.RepositoryUrl, request.CommitSha);
        var name = commit.Owner + "/" + commit.Repo;
        var create = new CreateProjectRequest(requestId, name[..Math.Min(name.Length, Project.MaxTitleLength)],
            "Understand the public GitHub project " + commit.RepositoryUrl + " at commit " + commit.Commit + ".");
        if (await projects.FindByRequestAsync(requestId, cancellation) is not null)
        {
            // A retry: the project may exist without its import when saving stopped in between.
            var saved = await projects.CreateAsync(create, cancellation);
            return await ImportAsync(saved.Id, new AtlasImportRequest(commit.RepositoryUrl, commit.Commit), cancellation);
        }

        var download = await DownloadAsync(commit, cancellation);
        var project = await projects.CreateAsync(create, cancellation);
        return await SaveAsync(project.Id, download, cancellation);
    }

    private sealed record Download(string Id, GitHubCommit Commit, AtlasImportBuild Build);

    private async Task<Download> DownloadAsync(GitHubCommit commit, CancellationToken cancellation)
    {
        var archive = await downloader.DownloadAsync(commit, cancellation);
        var id = HexId.New();
        return new Download(id, commit, builder.Build(id, archive, commit.Owner + "/" + commit.Repo));
    }

    private Task<AtlasImport> SaveAsync(ProjectId projectId, Download download, CancellationToken cancellation)
    {
        var (id, commit, build) = download;
        var import = AtlasImport.Create(id, projectId, commit, build.SourceRevision, build.Coverage, build.Files.Count,
            build.ExcludedFiles, build.GraphJson, clock.GetUtcNow());
        return store.AddAsync(import, [.. build.Files.Select(f => AtlasImportFile.Create(id, f.Path, f.Sha256, f.Content))],
            cancellation);
    }
}
