using CodingAssistant.Application.Agents;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Drafts;

public sealed record StartDraftRequest(int SpecificationVersion, string? SpecificationSha256, string? ArchitectureSha256 = null);

public sealed record CreateHtmlPreviewRequest(string? Model);

/// <summary>What the draft model sees for one call. All of it is untrusted data.</summary>
public sealed record DraftModelRequest(ProjectId ProjectId, string Model, string Objective, string SourceSpecification,
    string ReferenceId)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public OrdinaryArtifactObservation? ArtifactObservation { get; init; }
}

/// <summary>The legacy single-shot draft generator (implemented in the Agents project). Source text only.</summary>
public interface IProjectDrafter
{
    /// <summary>A file manifest; a malformed one is INVALID_PROJECT_PLAN or INVALID_PROJECT_PATH.</summary>
    Task<IReadOnlyList<PlannedProjectFile>> PlanAsync(DraftModelRequest request, CancellationToken cancellation);

    /// <summary>The complete validated text of one planned file.</summary>
    Task<string> WriteAsync(DraftModelRequest request, PlannedProjectFile file, IReadOnlyList<ProjectDraftFile> previous,
        CancellationToken cancellation);
}

/// <summary>Generates one static HTML preview page (implemented in the Agents project).</summary>
public interface IHtmlPreviewer
{
    Task<string> GenerateAsync(ProjectId projectId, string model, string objective, CancellationToken cancellation);

    Task<string> GenerateObservedAsync(ProjectId projectId, string model, string objective, OrdinaryArtifactObservation observation,
        CancellationToken cancellation) => GenerateAsync(projectId, model, objective, cancellation);
}

/// <summary>
/// Owner of <c>project_drafts</c>, their events and files. The planning state is read through the Planning
/// module's own query on the same transaction.
/// </summary>
public interface IDraftStore
{
    Task<ProjectDraftState> LoadAsync(ProjectId projectId, string draftId, CancellationToken cancellation);

    Task<ProjectDraftState?> LatestAsync(ProjectId projectId, CancellationToken cancellation);

    /// <summary>Saves a newly admitted draft. A second running draft for the project is BUILD_BUSY.</summary>
    Task<ProjectDraftState> AdmitAsync(ProjectId projectId, Func<PlanningState, ProjectDraftState> admit,
        CancellationToken cancellation);

    Task<T> UpdateAsync<T>(ProjectId projectId, string draftId, Func<ProjectDraftState, T> change, CancellationToken cancellation);

    Task<ProjectDraftState> UpdateObservedAsync(ProjectId projectId, string draftId, Func<ProjectDraftState, ProjectDraftState> change,
        Func<ProjectDraftState, ActivityEvent?> observation, CancellationToken cancellation) =>
        UpdateAsync(projectId, draftId, change, cancellation);

    /// <summary>Marks every running draft interrupted after a restart. Called once at startup.</summary>
    Task<int> InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation);
}

/// <summary>Owner of <c>html_artifacts</c>.</summary>
public interface IHtmlArtifactStore
{
    Task<HtmlArtifact?> LatestAsync(ProjectId projectId, CancellationToken cancellation);

    Task AddAsync(HtmlArtifact artifact, CancellationToken cancellation);

    Task AddObservedAsync(HtmlArtifact artifact, ActivityEvent? observation, CancellationToken cancellation) =>
        AddAsync(artifact, cancellation);
}

/// <summary>Payload of the durable draft job.</summary>
public sealed record DraftJob(string ProjectId, string DraftId);
