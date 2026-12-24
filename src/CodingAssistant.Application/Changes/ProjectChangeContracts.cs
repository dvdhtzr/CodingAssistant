using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Changes;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Changes;

/// <summary>What the owner wants changed in the exact commit they were looking at.</summary>
public sealed record StartProjectChangeRequest(string? SourceRevision, string? Request);

/// <summary>Payload of the durable job.</summary>
public sealed record ProjectChangeJob(string ProjectId, string ChangeId);

/// <summary>What the model sees. The request is the owner's; every file is untrusted imported data.</summary>
public sealed record ProjectChangeCall(ProjectId ProjectId, string Model, string? ModelDigest, string ReferenceId, string SourceRevision,
    string Request, IReadOnlyDictionary<string, GuideFile> Files);

public sealed record ProposedChange(string Summary, IReadOnlyList<ChangeEdit> Edits);

/// <summary>Proposes a change with a local model (implemented in the Agents project). It has no tools and writes no file.</summary>
public interface IProjectChangeWriter
{
    /// <summary>The files the model wants to read, all of them from the candidates.</summary>
    Task<IReadOnlyList<GuideFile>> ChooseAsync(ProjectChangeCall call, IReadOnlyList<GuideFile> candidates, CancellationToken cancellation);

    /// <summary>Edits that fit the commit.</summary>
    Task<ProposedChange> ProposeAsync(ProjectChangeCall call, IReadOnlyList<GuideExcerpt> excerpts, CancellationToken cancellation);
}

/// <summary>Owner of <c>project_changes</c>.</summary>
public interface IProjectChangeStore
{
    Task<IReadOnlyList<ProjectChange>> ListAsync(ProjectId projectId, string importId, int limit, CancellationToken cancellation);

    Task<ProjectChange?> FindAsync(ProjectId projectId, string changeId, CancellationToken cancellation);

    /// <summary>False if the project already has a running one.</summary>
    Task<bool> TryAddAsync(ProjectChange change, CancellationToken cancellation);

    /// <summary>One update in its own transaction. A concurrent one is INVALID_STATE.</summary>
    Task<ProjectChange> UpdateAsync(ProjectId projectId, string changeId, Action<ProjectChange> update, CancellationToken cancellation);

    /// <summary>Ends everything a previous process left unfinished. Called once at startup.</summary>
    Task InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation);
}
