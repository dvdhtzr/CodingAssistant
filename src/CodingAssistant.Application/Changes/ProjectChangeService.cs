using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Changes;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Changes;

/// <summary>
/// Changes to an imported commit that the owner describes. The result is a patch to read and download. Nothing here runs
/// code, changes the import or reaches GitHub.
/// </summary>
public sealed class ProjectChangeService(AtlasImportService imports, IProjectChangeStore changes, RoleModelService models,
    IModelCatalog catalog, IJobQueue jobs, TimeProvider clock)
{
    public const string JobKind = "project-change.propose";

    private const int Shown = 10;

    public async Task<IReadOnlyList<ProjectChange>> ListAsync(ProjectId projectId, string importId, CancellationToken cancellation)
    {
        _ = await imports.GetAsync(projectId, importId, cancellation);
        return await changes.ListAsync(projectId, importId, Shown, cancellation);
    }

    public async Task<IReadOnlyList<ProjectChange>> StartAsync(ProjectId projectId, string importId, StartProjectChangeRequest request,
        CancellationToken cancellation)
    {
        var import = await imports.GetAsync(projectId, importId, cancellation);
        if (request.SourceRevision != import.SourceRevision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        var model = await models.InstalledAsync(projectId, AgentRole.SoftwareEngineer, cancellation);
        var change = ProjectChange.Start(import, request.Request ?? "", model, await catalog.DigestAsync(model, cancellation), clock.GetUtcNow());
        if (!await changes.TryAddAsync(change, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

        try
        {
            var job = await jobs.EnqueueAsync(JobKind, projectId, new ProjectChangeJob(projectId.Value, change.Id),
                Sha256Hex.Parse(import.SourceRevision), cancellation);
            await changes.UpdateAsync(projectId, change.Id, c => c.AttachJob(job), CancellationToken.None);
        }
        catch
        {
            await changes.UpdateAsync(projectId, change.Id, c => c.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }

        return await ListAsync(projectId, importId, cancellation);
    }

    /// <summary>Records the stop before signalling the job, so a late model reply saves nothing.</summary>
    public async Task<IReadOnlyList<ProjectChange>> CancelAsync(ProjectId projectId, string importId, string changeId, CancellationToken cancellation)
    {
        var change = await GetAsync(projectId, importId, changeId, cancellation);
        if (change.Status == ProjectChangeStatus.Running)
        {
            change = await changes.UpdateAsync(projectId, change.Id, c => c.Interrupt(clock.GetUtcNow()), cancellation);
            if (change.JobId is { } job)
            {
                await jobs.CancelAsync(job, cancellation);
            }
        }

        return await ListAsync(projectId, importId, cancellation);
    }

    public Task RecoverAsync(CancellationToken cancellation) => changes.InterruptRunningAsync(clock.GetUtcNow(), cancellation);

    private async Task<ProjectChange> GetAsync(ProjectId projectId, string importId, string changeId, CancellationToken cancellation)
    {
        _ = await imports.GetAsync(projectId, importId, cancellation);
        var change = await changes.FindAsync(projectId, HexId.Require(changeId), cancellation);
        return change is not null && change.ImportId == importId ? change : throw new DomainException(ErrorCode.NotFound);
    }
}
