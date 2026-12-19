using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Engineering;

/// <summary>
/// Source-only engineering runs (v1 <c>EngineeringRunCoordinator</c> and run endpoints). A run is admitted
/// against the exact approved plan and executed as a durable job (<see cref="EngineeringRunHandler"/>).
/// Nothing generated is ever executed.
/// </summary>
public sealed class EngineeringService(
    ProjectService projects,
    IEngineeringStore store,
    IJobQueue jobs,
    RoleModelService roleModels,
    IModelCatalog catalog,
    IActivityNotifier notifier,
    TimeProvider clock)
{
    public const string JobKind = "engineering.run";

    public async Task<EngineeringRunState> StartAsync(ProjectId projectId, StartEngineeringRunRequest request,
        CancellationToken cancellation, BoundedGenerationAdmission? boundedAdmission = null)
    {
        if (request.PlanRevision < 1 || !Sha256Hex.IsValid(request.PlanSha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = await projects.GetAsync(projectId, cancellation);
        var model = await roleModels.ResolveAsync(projectId, AgentRole.SoftwareEngineer, cancellation);
        if (!(await catalog.ListAsync(cancellation)).Contains(model, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.ModelNotInstalled);
        }

        if (request.ResumeRunId is not null && !HexId.IsValid(request.ResumeRunId))
        {
            throw new DomainException(ErrorCode.InvalidId);
        }

        var admitted = await store.AdmitAsync(projectId, async admission =>
        {
            var plan = admission.Planning.RequireCurrentApprovedPlan();
            if (plan.Revision != request.PlanRevision || plan.PlanSha256 != request.PlanSha256)
            {
                throw new DomainException(ErrorCode.StaleImplementationPlan);
            }

            return request.ResumeRunId is { } resume
                ? EngineeringRunState.Resume(await admission.LoadRunAsync(resume), admission.LatestRunId, model, clock.GetUtcNow())
                : EngineeringRunState.Admit(admission.Planning, model, clock.GetUtcNow());
        }, cancellation, boundedAdmission);
        var runId = admitted.Run.Id;
        var jobId = await jobs.EnqueueAsync(JobKind, projectId, new EngineeringRunJob(projectId.Value, runId, boundedAdmission?.Digest()),
            Sha256Hex.Parse(admitted.Run.PlanSha256), cancellation);
        await store.UpdateAsync(projectId, runId, (state, _) =>
        {
            state.AttachJob(jobId);
            return (true, (AtlasLedgerEntry?)null);
        }, cancellation);
        await notifier.NotifyAsync(projectId, CancellationToken.None);
        return await store.LoadAsync(projectId, runId, cancellation);
    }

    public async Task<EngineeringRunState?> LatestAsync(ProjectId projectId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return await store.LatestAsync(projectId, cancellation);
    }

    public async Task<EngineeringRunState> GetAsync(ProjectId projectId, string runId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return HexId.IsValid(runId)
            ? await store.LoadAsync(projectId, runId, cancellation)
            : throw new DomainException(ErrorCode.InvalidId);
    }

    /// <summary>Records the owner's stop before signalling the job, so a late model reply cannot save source.</summary>
    public async Task<EngineeringRunState> CancelAsync(ProjectId projectId, string runId, CancellationToken cancellation)
    {
        var state = await GetAsync(projectId, runId, cancellation);
        if (state.Run.Status == EngineeringRunStatus.Running)
        {
            await store.UpdateAsync(projectId, runId, (current, _) =>
            {
                current.Interrupt(restart: false, clock.GetUtcNow());
                return (true, (AtlasLedgerEntry?)null);
            }, cancellation);
            if (state.Run.JobId is { } job)
            {
                await jobs.CancelAsync(job, cancellation);
            }

            await notifier.NotifyAsync(projectId, CancellationToken.None);
        }

        return await store.LoadAsync(projectId, runId, cancellation);
    }

    public async Task<IReadOnlyList<EngineeringMessage>> MessagesAsync(ProjectId projectId, long after,
        CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return after >= 0
            ? await store.MessagesAsync(projectId, after, cancellation)
            : throw new DomainException(ErrorCode.InvalidInput);
    }

    /// <summary>The run's committed source changes after <paramref name="after"/>, 50 at a time (v1 page size).</summary>
    public async Task<(int Last, IReadOnlyList<AtlasLedgerEntry> Entries)> LedgerAsync(ProjectId projectId, string runId,
        int after, CancellationToken cancellation)
    {
        _ = await GetAsync(projectId, runId, cancellation);
        return after >= 0
            ? (await store.LastLedgerSequenceAsync(runId, cancellation), await store.LedgerAsync(runId, after, 50, cancellation))
            : throw new DomainException(ErrorCode.InvalidInput);
    }

    /// <summary>The retained graph checkpoints of a run (sequence, work item, revision, time), without the graphs.</summary>
    public async Task<IReadOnlyList<AtlasLedgerEntry>> ReplayManifestAsync(ProjectId projectId, string runId,
        CancellationToken cancellation)
    {
        _ = await GetAsync(projectId, runId, cancellation);
        return await store.RetainedGraphsAsync(runId, cancellation);
    }

    /// <summary>One retained graph checkpoint; NOT_FOUND once its graph is no longer retained.</summary>
    public async Task<AtlasLedgerEntry> ReplayEntryAsync(ProjectId projectId, string runId, int sequence,
        CancellationToken cancellation)
    {
        _ = await GetAsync(projectId, runId, cancellation);
        if (sequence < 1)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return await store.LedgerEntryAsync(runId, sequence, cancellation) is { GraphJson: not null } entry
            ? entry
            : throw new DomainException(ErrorCode.NotFound);
    }

    /// <summary>Marks runs left running by a previous process as interrupted. Called once at startup.</summary>
    public Task<int> RecoverAsync(CancellationToken cancellation) => store.InterruptRunningAsync(clock.GetUtcNow(), cancellation);
}
