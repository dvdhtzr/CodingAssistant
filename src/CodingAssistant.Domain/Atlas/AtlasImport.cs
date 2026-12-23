using System.Text.RegularExpressions;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Atlas;

/// <summary>
/// An exact public GitHub commit (v1 <c>CodeAtlasRepositoryImportStore.ParseRequest</c>): an https://github.com URL
/// with exactly owner/repo (optional .git), no port, user info, query or fragment, and a full 40-hex commit.
/// Branches, tags and other hosts are never accepted.
/// </summary>
public sealed partial record GitHubCommit(string Owner, string Repo, string Commit)
{
    public string RepositoryUrl => "https://github.com/" + Owner + "/" + Repo;

    public static GitHubCommit Parse(string? repositoryUrl, string? commitSha)
    {
        var (owner, repo) = ParseRepository(repositoryUrl);
        return commitSha is not null && CommitHash().IsMatch(commitSha) ? new GitHubCommit(owner, repo, commitSha) : throw Invalid();
    }

    /// <summary>The owner and name of a public repository address, under the same rules, before a commit is known.</summary>
    public static (string Owner, string Repo) ParseRepository(string? repositoryUrl)
    {
        if (repositoryUrl is null || repositoryUrl.Length > 250 ||
            !Uri.TryCreate(repositoryUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.Host != "github.com" || !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Query.Length != 0 ||
            url.Fragment.Length != 0)
        {
            throw Invalid();
        }

        var segments = url.AbsolutePath.Trim('/').Split('/');
        if (segments.Length != 2)
        {
            throw Invalid();
        }

        var owner = segments[0];
        var repo = segments[1].EndsWith(".git", StringComparison.Ordinal) ? segments[1][..^4] : segments[1];
        return RepoSegment().IsMatch(owner) && RepoSegment().IsMatch(repo) && !owner.StartsWith('.') && !repo.StartsWith('.')
            ? (owner, repo)
            : throw Invalid();
    }

    private static DomainException Invalid() => new(ErrorCode.AtlasImportInputInvalid);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex RepoSegment();

    [GeneratedRegex("^[a-f0-9]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommitHash();
}

/// <summary>
/// One imported public commit and its source graph (v1 <c>atlas_repository_imports</c>). Read-only evidence for
/// the Code Atlas: nothing imported is built, run or trusted as instructions.
/// </summary>
public sealed class AtlasImport
{
    /// <summary>The most commits one project may import (v1).</summary>
    public const int MaxPerProject = 4;

    /// <summary>The largest archive downloaded or parsed (v1: 16 MiB).</summary>
    public const int MaxArchiveBytes = 16 * 1024 * 1024;

    /// <summary>The largest stored graph, in UTF-8 bytes (v1: 12 MiB).</summary>
    public const int MaxGraphBytes = 12 * 1024 * 1024;

    // For EF Core materialization only.
    private AtlasImport()
    {
        Id = Owner = Repo = CommitSha = SourceRevision = Coverage = GraphJson = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string Owner { get; private set; }

    public string Repo { get; private set; }

    public string CommitSha { get; private set; }

    public string SourceRevision { get; private set; }

    public string Coverage { get; private set; }

    public int FileCount { get; private set; }

    public int ExcludedFiles { get; private set; }

    public string GraphJson { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public string RepositoryUrl => "https://github.com/" + Owner + "/" + Repo;

    public static AtlasImport Create(string id, ProjectId projectId, GitHubCommit commit, string sourceRevision, string coverage,
        int fileCount, int excludedFiles, string graphJson, DateTimeOffset now) =>
        HexId.IsValid(id) && System.Text.Encoding.UTF8.GetByteCount(graphJson) <= MaxGraphBytes
            ? new()
            {
                Id = id,
                ProjectId = projectId,
                Owner = commit.Owner,
                Repo = commit.Repo,
                CommitSha = commit.Commit,
                SourceRevision = sourceRevision,
                Coverage = coverage,
                FileCount = fileCount,
                ExcludedFiles = excludedFiles,
                GraphJson = graphJson,
                CreatedUtc = now,
            }
            : throw new DomainException(ErrorCode.AtlasGraphSizeLimit);
}

/// <summary>One imported source file, kept so the owner can read what the graph points at.</summary>
public sealed class AtlasImportFile
{
    // For EF Core materialization only.
    private AtlasImportFile()
    {
        ImportId = Path = Sha256 = Content = "";
    }

    public string ImportId { get; private set; }

    public string Path { get; private set; }

    public string Sha256 { get; private set; }

    public string Content { get; private set; }

    public static AtlasImportFile Create(string importId, string path, string sha256, string content) =>
        new() { ImportId = importId, Path = path, Sha256 = sha256, Content = content };
}
