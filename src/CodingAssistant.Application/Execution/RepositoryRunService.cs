using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

/// <summary>
/// Builds and tests of a project that was opened from GitHub. The owner starts each run of one exact version.
/// <see cref="IRepositoryRunner"/> decides whether that version may run at all.
/// </summary>
public sealed class RepositoryRunService(IRepositoryRunStore store, ProjectGuideService guides, IRepositoryRunner runner, IJobQueue jobs,
    TimeProvider clock)
{
    public const string RunJobKind = "repository.run";
    public const string CleanUpJobKind = "repository.clean-up";

    private const int ShownRuns = 5;

    public async Task<RepositoryRunPage> ReadAsync(ProjectId projectId, string importId, CancellationToken cancellation)
    {
        var guide = await guides.ReadAsync(projectId, importId, cancellation);
        var import = guide.Import;

        // A pinned local snapshot is not a repository the owner approved for running, and it has no
        // owner, repository or commit to look one up by. The allow-list would refuse it anyway, since
        // nothing matches an empty permission; refusing it here says so rather than relying on that.
        if (import.Origin != AtlasImportOrigin.GitHubCommit)
        {
            throw new DomainException(ErrorCode.ExecutionUnavailable);
        }

        return new RepositoryRunPage(import, runner.Allowed(import.Owner, import.Repo, import.CommitSha), runner.NotReady(),
            RepositoryTargets.Of(guide.Run), await store.ListAsync(projectId, importId, ShownRuns, cancellation));
    }

    /// <summary>Starts one approved run. The version is checked again when the job begins and once more by the runner.</summary>
    public async Task<RepositoryRunPage> StartAsync(ProjectId projectId, string importId, StartRepositoryRunRequest request,
        CancellationToken cancellation)
    {
        if (!request.AcceptContainerRun)
        {
            throw new DomainException(ErrorCode.SmokeIsolationAckRequired);
        }

        var page = await ReadAsync(projectId, importId, cancellation);
        var allowed = page.Allowed ?? throw new DomainException(ErrorCode.ExecutionUnavailable);
        if (request.SourceRevision != page.Import.SourceRevision || request.SourceSha256 != allowed.SourceSha256)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        if (page.NotReady is not null)
        {
            throw new DomainException(ErrorCode.DockerCheckRequired);
        }

        var run = RepositoryRun.Start(page.Import, allowed.SourceSha256, allowed.Permission, page.Targets, clock.GetUtcNow());
        if (!await store.TryAddAsync(run, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

        try
        {
            var job = await jobs.EnqueueAsync(RunJobKind, projectId, new RepositoryRunJob(projectId.Value, run.Id),
                Sha256Hex.Parse(run.SourceSha256), cancellation);
            await store.UpdateAsync(projectId, run.Id, r => r.AttachJob(job), CancellationToken.None);
        }
        catch
        {
            await store.UpdateAsync(projectId, run.Id, r => r.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }

        return await ReadAsync(projectId, importId, cancellation);
    }

    /// <summary>Stops a run. It stays "running" until its containers are gone.</summary>
    public async Task<RepositoryRunPage> CancelAsync(ProjectId projectId, string importId, string runId, CancellationToken cancellation)
    {
        var run = await store.FindAsync(projectId, HexId.Require(runId), cancellation);
        if (run is null || run.ImportId != importId)
        {
            throw new DomainException(ErrorCode.NotFound);
        }

        if (run is { State: RepositoryRunState.Running, JobId: { } job })
        {
            await jobs.CancelAsync(job, cancellation);
            if (await jobs.WaitAsync(job, cancellation) is { IsTerminal: true })
            {
                // A run that was still waiting for its turn has no handler that would end it.
                await store.UpdateAsync(projectId, runId, r => r.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            }
        }

        return await ReadAsync(projectId, importId, cancellation);
    }

    /// <summary>Ends runs a restart cut off. A container can outlive the app, so what they left is removed in the background.</summary>
    public async Task RecoverAsync(CancellationToken cancellation)
    {
        await store.InterruptRunningAsync(clock.GetUtcNow(), cancellation);
        if ((await store.LeftBehindAsync(cancellation)).Count > 0)
        {
            await jobs.EnqueueAsync(CleanUpJobKind, null, new RepositoryCleanUpJob(), null, cancellation);
        }
    }
}
