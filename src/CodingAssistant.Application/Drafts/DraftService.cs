using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Drafts;

/// <summary>
/// Owner-started project drafts (v1 <c>ProjectDraftCoordinator</c> and <c>draft-build</c> endpoints): source text
/// generated from the approved specification as a durable job. Nothing is compiled or run.
/// </summary>
public sealed class DraftService(ProjectService projects, IDraftStore store, IJobQueue jobs, TimeProvider clock)
{
    public const string JobKind = "draft.generate";

    public async Task<ProjectDraftState> StartAsync(ProjectId projectId, StartDraftRequest request, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        var admitted = await store.AdmitAsync(projectId, planning => ProjectDraftState.Admit(planning,
            request.SpecificationVersion, request.SpecificationSha256, request.ArchitectureSha256, clock.GetUtcNow()), cancellation);
        var draftId = admitted.Draft.Id;
        var job = await jobs.EnqueueAsync(JobKind, projectId, new DraftJob(projectId.Value, draftId),
            Sha256Hex.Parse(admitted.Draft.SpecificationSha256), cancellation);
        await store.UpdateAsync(projectId, draftId, s =>
        {
            s.AttachJob(job);
            return true;
        }, cancellation);
        return await store.LoadAsync(projectId, draftId, cancellation);
    }

    public async Task<ProjectDraftState?> LatestAsync(ProjectId projectId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return await store.LatestAsync(projectId, cancellation);
    }

    public async Task<ProjectDraftState> GetAsync(ProjectId projectId, string draftId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return HexId.IsValid(draftId)
            ? await store.LoadAsync(projectId, draftId, cancellation)
            : throw new DomainException(ErrorCode.InvalidId);
    }

    /// <summary>Records the stop before signalling the job, so a late model reply saves nothing.</summary>
    public async Task<ProjectDraftState> CancelAsync(ProjectId projectId, string draftId, CancellationToken cancellation)
    {
        var state = await GetAsync(projectId, draftId, cancellation);
        if (state.Draft.Status == ProjectDraftStatus.Running)
        {
            await store.UpdateAsync(projectId, draftId, s =>
            {
                s.Interrupt(clock.GetUtcNow());
                return true;
            }, cancellation);
            if (state.Draft.JobId is { } job)
            {
                await jobs.CancelAsync(job, cancellation);
            }
        }

        return await store.LoadAsync(projectId, draftId, cancellation);
    }

    public Task<int> RecoverAsync(CancellationToken cancellation) => store.InterruptRunningAsync(clock.GetUtcNow(), cancellation);
}

/// <summary>Static HTML previews (v1 <c>/html</c>): one validated page per request, from the two allowed small models.</summary>
public sealed class HtmlPreviewService(ProjectService projects, IHtmlArtifactStore store, IHtmlPreviewer previewer, TimeProvider clock)
{
    public async Task<HtmlArtifact?> LatestAsync(ProjectId projectId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return await store.LatestAsync(projectId, cancellation);
    }

    public async Task<HtmlArtifact> CreateAsync(ProjectId projectId, CreateHtmlPreviewRequest request, CancellationToken cancellation)
    {
        var project = await projects.GetAsync(projectId, cancellation);
        var model = request.Model ?? HtmlArtifact.Models[0];
        if (!HtmlArtifact.Models.Contains(model))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var observation = new OrdinaryArtifactObservation();
        var html = await previewer.GenerateObservedAsync(projectId, model, project.Objective, observation, cancellation);
        var artifact = HtmlArtifact.Create(projectId, model, html, clock.GetUtcNow());
        await store.AddObservedAsync(artifact, observation.Receipt("HtmlArtifact", artifact.Id, null,
            () => artifact.Sha256, clock.GetUtcNow()), cancellation);
        return artifact;
    }
}
