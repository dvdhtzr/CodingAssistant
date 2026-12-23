using CodingAssistant.Domain.Execution;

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

    /// <summary>Removes everything an earlier process left behind. False when that could not be confirmed.</summary>
    Task<bool> CleanUpAsync(CancellationToken cancellation);
}
