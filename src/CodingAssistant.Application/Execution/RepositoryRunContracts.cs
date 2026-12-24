using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

/// <summary><c>Archive</c> is the complete download of one exact commit. <c>SourceSha256</c> is checked against it again.</summary>
public sealed record RepositoryRunRequest(string AttemptId, string SourceSha256, byte[] Archive, IReadOnlyList<RepositoryTarget> Targets);

/// <summary>Reads the fingerprint of every file in a downloaded archive, without writing anything to disk.</summary>
public interface IRepositoryArchiveReader
{
    string Fingerprint(byte[] archive);
}

/// <summary>
/// The only way to a container for code that was opened from GitHub. It refuses every version that is not on the built-in
/// list, whatever the caller says.
/// </summary>
public interface IRepositoryRunner
{
    /// <summary>Why no run can start on this computer now, or null when one can.</summary>
    string? NotReady();

    /// <summary>Why this exact version may run, or null when it may not.</summary>
    string? PermissionFor(string sourceSha256);

    Task<RepositoryRunReport> RunAsync(RepositoryRunRequest request, Func<RepositoryStepKind, string, Task> onStep, CancellationToken cancellation);

    /// <summary>The built-in entry for this commit, or null when its code may not run.</summary>
    AllowedRepository? Allowed(string owner, string repo, string commit);

    /// <summary>Removes everything one run may have left in Docker. False when that could not be confirmed.</summary>
    Task<bool> CleanUpAsync(string attemptId, CancellationToken cancellation);
}

public sealed record AllowedRepository(string SourceSha256, string Permission);

/// <summary>Owner of <c>repository_runs</c>. Each call is its own transaction.</summary>
public interface IRepositoryRunStore
{
    Task<IReadOnlyList<RepositoryRun>> ListAsync(ProjectId projectId, string importId, int limit, CancellationToken cancellation);

    Task<RepositoryRun?> FindAsync(ProjectId projectId, string runId, CancellationToken cancellation);

    /// <summary>False when a run of any project is still going. They run one at a time on this computer.</summary>
    Task<bool> TryAddAsync(RepositoryRun run, CancellationToken cancellation);

    Task<RepositoryRun> UpdateAsync(ProjectId projectId, string runId, Action<RepositoryRun> change, CancellationToken cancellation);

    /// <summary>Ended runs of every project whose containers may still exist.</summary>
    Task<IReadOnlyList<RepositoryRun>> LeftBehindAsync(CancellationToken cancellation);

    /// <summary>Ends everything a previous process left unfinished. Nothing is started again.</summary>
    Task InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation);
}

public sealed record RepositoryRunJob(string ProjectId, string RunId);

public sealed record RepositoryCleanUpJob;

/// <summary>The owner's approval of one run: this exact version, in containers only, with downloads from the package sites.</summary>
public sealed record StartRepositoryRunRequest(string SourceRevision, string SourceSha256, bool AcceptContainerRun);

/// <summary>What the owner sees. <c>Allowed</c> is null while this version may not run.</summary>
public sealed record RepositoryRunPage(AtlasImport Import, AllowedRepository? Allowed, string? NotReady,
    IReadOnlyList<RepositoryTarget> Targets, IReadOnlyList<RepositoryRun> Runs);
