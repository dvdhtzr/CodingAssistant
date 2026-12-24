using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Atlas;

/// <summary>The owner's order for a guide, naming the exact source revision they were looking at.</summary>
public sealed record StartProjectGuideRequest(string? SourceRevision);

/// <summary>Payload of the durable guide job.</summary>
public sealed record ProjectGuideJob(string ProjectId, string GuideId);

/// <summary>Everything the guide page shows about one import: the import, its facts, how it would run, what was left
/// out, and the latest guide.</summary>
public sealed record ProjectGuidePage(AtlasImport Import, ProjectFacts Facts, RunPlan Run, IReadOnlyList<string> Diagnostics,
    ProjectGuide? Guide);

/// <summary>What the model sees for one part of the guide. All of it except the kind is untrusted imported data.</summary>
public sealed record GuideSectionRequest(ProjectId ProjectId, string Model, string? ModelDigest, string ReferenceId,
    string SourceRevision, GuideSectionKind Kind, string Repository, ProjectFacts Facts,
    IReadOnlyDictionary<string, GuideFile> Files, IReadOnlyList<GuideExcerpt> Excerpts);

/// <summary>Writes one part of a guide with a local model (implemented in the Agents project). It has no tools.</summary>
public interface IProjectGuideWriter
{
    /// <summary>The part with only the statements whose file and lines checked out.</summary>
    Task<GuideSection> WriteAsync(GuideSectionRequest request, CancellationToken cancellation);
}

/// <summary>Owner of <c>project_guides</c>.</summary>
public interface IProjectGuideStore
{
    Task<ProjectGuide?> LatestAsync(ProjectId projectId, string importId, CancellationToken cancellation);

    Task<ProjectGuide?> FindAsync(ProjectId projectId, string guideId, CancellationToken cancellation);

    /// <summary>Adds a guide; false if the project already has a running one.</summary>
    Task<bool> TryAddAsync(ProjectGuide guide, CancellationToken cancellation);

    /// <summary>Applies one change to the saved guide in its own transaction. A concurrent change is INVALID_STATE.</summary>
    Task<ProjectGuide> UpdateAsync(ProjectId projectId, string guideId, Action<ProjectGuide> change, CancellationToken cancellation);

    /// <summary>Marks every running guide interrupted after a restart. Called once at startup.</summary>
    Task<int> InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation);
}

/// <summary>What building and running an import showed, for the guide. The module that runs projects provides it.</summary>
public interface IGuideRunResults
{
    /// <summary>The newest run that says something about the project, or null.</summary>
    Task<GuideRunResult?> NewestAsync(ProjectId projectId, string importId, CancellationToken cancellation);
}
